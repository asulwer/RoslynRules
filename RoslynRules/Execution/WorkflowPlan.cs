using RoslynRules.Aot;
using RoslynRules.Compiler;
using RoslynRules.Exceptions;
using RoslynRules.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace RoslynRules.Execution
{
    /// <summary>How a workflow compiles its rules. Kept for rules that are edited later.</summary>
    internal sealed record CompileSettings(
        RuleParameter[]? Parameters = null,
        string[]? Namespaces = null,
        AssemblyReferenceProvider? References = null,
        ICompiledRuleProvider? Provider = null,
        ExpressionCompiler? Compiler = null)
    {
        /// <summary>Whether code compiled with the other settings can be used with these as well.</summary>
        public bool CanReuseCodeFrom(CompileSettings other) =>
            ReferenceEquals(Provider, other.Provider) &&
            ReferenceEquals(References, other.References) &&
            (Namespaces ?? Array.Empty<string>()).SequenceEqual(other.Namespaces ?? Array.Empty<string>()) &&
            (other.Parameters is null || Parameters is null ||
             Parameters.Select(p => (p.Name, p.Type)).SequenceEqual(other.Parameters.Select(p => (p.Name, p.Type))));
    }

    /// <summary>
    /// One version of a workflow, ready to run: the compiled rules and the order they run in.
    /// It never changes, so any number of threads can use it while the workflow is edited.
    /// </summary>
    internal sealed class WorkflowPlan
    {
        private readonly Dictionary<Guid, CompiledRule> _byId = new();

        // The text each rule had when the provider was first used for it. Kept from version to version, also for
        // rules that are switched off or removed in between.
        private readonly Dictionary<Guid, (string Expression, string Action)> _textWhenFirstBound = new();

        /// <summary>The state of the workflow this version was made from. Never matches when a rule still has
        /// to be compiled, because the parameters were not known yet.</summary>
        public long Revision { get; private set; }
        public CompileSettings Settings { get; }

        /// <summary>The active top-level rules in the order they were added.</summary>
        public CompiledRule[] Rules { get; }

        /// <summary>The active top-level rules in the order they run.</summary>
        public CompiledRule[] Ordered { get; private set; } = Array.Empty<CompiledRule>();

        /// <summary>The same rules grouped into steps. The rules of one step can run at the same time.</summary>
        public CompiledRule[][] Steps { get; private set; } = Array.Empty<CompiledRule[]>();

        /// <summary>Whether any rule looks at the result of another one.</summary>
        public bool UsesDependencies => Array.Exists(Rules, r => r.UsesDependencies);

        private WorkflowPlan(Rule[] rules, long revision, CompileSettings settings)
        {
            Revision = revision;
            Settings = settings;
            Rules = AddAll(rules, null);
        }

        public bool TryGetRule(Guid id, out CompiledRule rule) => _byId.TryGetValue(id, out rule!);

        /// <summary>
        /// Prepares all rules. Code of rules that did not change is taken from the previous version.
        /// </summary>
        /// <exception cref="RuleCompilationException">Thrown when a rule does not compile.</exception>
        public static WorkflowPlan Create(Rule[] rules, long revision, CompileSettings settings, WorkflowPlan? previous,
            Func<ExpressionCompiler> compiler)
        {
            var plan = CreateDetached(rules, revision, settings, previous, compiler);
            foreach (var rule in plan._byId.Values)
                rule.Source.UseCache(rule.Cache);
            return plan;
        }

        /// <summary>
        /// Prepares rules without any effect on them or on the workflow they are in.
        /// </summary>
        /// <exception cref="RuleCompilationException">Thrown when a rule does not compile.</exception>
        public static WorkflowPlan CreateDetached(Rule[] rules, long revision, CompileSettings settings, WorkflowPlan? previous,
            Func<ExpressionCompiler> compiler)
        {
            var plan = new WorkflowPlan(rules, revision, settings);
            plan.WorkOutOrder();
            plan.RememberFirstTexts(previous);

            foreach (var rule in plan.Rules)
                plan.Prepare(rule, previous, compiler);

            if (plan._byId.Values.Any(r => r is { IsActive: true, IsPrepared: false }))
                plan.Revision = -1;
            return plan;
        }

        private void RememberFirstTexts(WorkflowPlan? previous)
        {
            if (Settings.Provider is null)
                return;

            if (previous is not null && ReferenceEquals(previous.Settings.Provider, Settings.Provider))
            {
                foreach (var (id, text) in previous._textWhenFirstBound)
                    _textWhenFirstBound.Add(id, text);
            }
            foreach (var rule in _byId.Values)
                _textWhenFirstBound.TryAdd(rule.Id, (rule.ExpressionText, rule.ActionText));
        }

        private CompiledRule[] AddAll(Rule[] rules, CompiledRule? parent)
        {
            var active = new List<CompiledRule>(rules.Length);
            for (var i = 0; i < rules.Length; i++)
            {
                var rule = new CompiledRule(rules[i], parent, i);
                if (!_byId.TryAdd(rule.Id, rule))
                    throw new DuplicateRuleIdException(new[] { rule.Id });

                var children = rules[i].ChildList.Items;
                rule.HasAnyChildren = children.Length > 0;
                rule.Children = AddAll(children, rule);
                if (rule.IsActive)
                    active.Add(rule);
            }
            return active.ToArray();
        }

        // ==================== ORDER ====================

        /// <summary>
        /// Checks that there is an order in which every rule runs after the rule it depends on.
        /// </summary>
        /// <exception cref="CircularReferenceException">Thrown when there is not.</exception>
        public static void CheckOrder(Rule[] rules)
        {
            var plan = new WorkflowPlan(rules, 0, new CompileSettings());
            plan.WorkOutOrder();

            foreach (var rule in plan._byId.Values)
            {
                // Has no effect, because a rule only succeeds after the rules inside it.
                if (rule.IsActive && rule.DependsOnRuleId is { } id && plan._byId.TryGetValue(id, out var dependency) && dependency.Contains(rule))
                    throw CircularReferenceException.InDependencies(rule.Id, rule.Source.Description);
            }
        }

        private void WorkOutOrder()
        {
            foreach (var rule in _byId.Values)
            {
                if (rule.IsActive && rule.DependsOnRuleId is { } id && _byId.TryGetValue(id, out var dependency) && dependency.IsActive)
                    Connect(rule, dependency);
            }

            // Higher priority first, then the order the rules were added in. Child rules have no priority.
            Ordered = Sort(Rules, Comparer<CompiledRule>.Create((a, b) =>
            {
                var byPriority = b.Priority.CompareTo(a.Priority);
                return byPriority != 0 ? byPriority : a.Index.CompareTo(b.Index);
            }));

            var position = 0;
            foreach (var rule in Ordered)
                OrderChildren(rule, ref position);

            // A rule runs one step after the last of those it has to wait for.
            var steps = new Dictionary<CompiledRule, int>(Ordered.Length);
            foreach (var rule in Ordered)
                steps[rule] = rule.RunAfter.Count == 0 ? 0 : rule.RunAfter.Max(r => steps[r]) + 1;
            Steps = Ordered.GroupBy(r => steps[r]).OrderBy(g => g.Key).Select(g => g.ToArray()).ToArray();
        }

        /// <summary>
        /// Makes a rule wait for another one. They can be inside different parents, so what gets ordered are
        /// the two rules with the same parent that they are in.
        /// </summary>
        private static void Connect(CompiledRule rule, CompiledRule dependency)
        {
            if (ReferenceEquals(rule, dependency))
                throw CircularReferenceException.InDependencies(rule.Id, rule.Source.Description);

            // One of them is inside the other, which decides the order already.
            if (rule.Contains(dependency) || dependency.Contains(rule))
                return;

            rule.Dependency = dependency;
            var last = rule;
            for (var outer = rule; outer is not null; outer = outer.Parent)
            {
                outer.UsesDependencies = true;
                if (outer.Contains(dependency))
                    continue;

                last = outer;
                if (!outer.OutsideDependencies.Contains(dependency))
                    outer.OutsideDependencies.Add(dependency);
            }

            var first = dependency;
            while (!ReferenceEquals(first.Parent, last.Parent))
                first = first.Parent!;
            if (!last.RunAfter.Contains(first))
                last.RunAfter.Add(first);
        }

        private static void OrderChildren(CompiledRule rule, ref int position)
        {
            rule.Position = position++;
            if (rule.Children.Any(c => c.RunAfter.Count > 0))
                rule.Children = Sort(rule.Children, Comparer<CompiledRule>.Create((a, b) => a.Index.CompareTo(b.Index)));
            foreach (var child in rule.Children)
                OrderChildren(child, ref position);
        }

        private static CompiledRule[] Sort(CompiledRule[] rules, IComparer<CompiledRule> comparer)
        {
            try
            {
                return GraphAlgorithms.TopologicalSort(rules, r => r.Id, r => r.RunAfter.ConvertAll(d => d.Id), comparer).ToArray();
            }
            catch (CircularReferenceException ex)
            {
                throw CircularReferenceException.InDependencies(ex.RuleId, rules.First(r => r.Id == ex.RuleId).Source.Description);
            }
        }

        // ==================== CODE ====================

        private void Prepare(CompiledRule rule, WorkflowPlan? previousPlan, Func<ExpressionCompiler> compiler)
        {
            CompiledRule? previous = null;
            previousPlan?._byId.TryGetValue(rule.Id, out previous);

            var reused = previous is { IsPrepared: true } && rule.HasSameTextAs(previous) &&
                Settings.CanReuseCodeFrom(previousPlan!.Settings);
            if (reused)
                rule.UseCode(previous!);
            else if (!TryBind(rule, previous) && !TryCompile(rule, compiler))
                return;
            rule.IsPrepared = true;

            foreach (var child in rule.Children)
                Prepare(child, previousPlan, compiler);

            // Cached results stay valid only while the rule and its children do the same as before.
            rule.IsUnchanged = reused && ReferenceEquals(rule.Source, previous!.Source) &&
                rule.DependsOnRuleId == previous.DependsOnRuleId &&
                rule.Children.Length == previous.Children.Length &&
                rule.Children.Zip(previous.Children).All(c => c.First.IsUnchanged && c.First.Id == c.Second.Id);
            if (rule.CacheDuration.HasValue)
                rule.Cache = rule.IsUnchanged && rule.CacheDuration == previous!.CacheDuration && previous.Cache is { } cache ? cache : new RuleCache();
        }

        private bool TryBind(CompiledRule rule, CompiledRule? previous)
        {
            if (Settings.Provider is not { } provider || !provider.TryGetBinding(rule.Id, out var binding))
                return false;

            // Never run code that was built from another text than the rule has now. A binding that does
            // not say what it was built from is trusted, but no longer once the rule has been edited.
            bool matches;
            if (binding.ExpressionText is not null || binding.ActionText is not null)
                matches = rule.HasSameTextAs(binding.ExpressionText, binding.ActionText) ||
                    !rule.HasText && previous is not { HasText: true };
            else
                matches = _textWhenFirstBound[rule.Id] is var (expression, action) && rule.HasSameTextAs(expression, action);

            // Code for only a part of the rule would skip the other part without anyone noticing.
            var isComplete =
                (rule.ExpressionText.Length == 0 || binding.Expression is not null || binding.ExpressionAsync is not null) &&
                (string.IsNullOrWhiteSpace(rule.ActionText) || binding.Action is not null || binding.ActionAsync is not null);

            if (!matches || !isComplete)
                return false;

            rule.UseCode(binding);
            return true;
        }

        private bool TryCompile(CompiledRule rule, Func<ExpressionCompiler> compiler)
        {
            if (!rule.HasText)
                return true;

            // Checked directly, so that a Native AOT build can leave out the compiler.
            if (!RuntimeFeature.IsDynamicCodeSupported)
                throw NoCodeForRule(rule);

            if (AotCompatibility.IsAot)
                throw NoCodeForRule(rule);

            if (Settings.Parameters is not { } parameters)
                return false;

            rule.UseCode(
                Rule.CompileText(rule.Source, rule.ExpressionText, typeof(bool), compiler(), parameters, Settings.Namespaces, Settings.References),
                Rule.CompileText(rule.Source, rule.ActionText, typeof(void), compiler(), parameters, Settings.Namespaces, Settings.References),
                parameters, takesList: parameters.Length > 1);
            return true;
        }

        private static AotCompatibilityException NoCodeForRule(CompiledRule rule) => new(rule.Id, rule.Source.Description);
    }
}
