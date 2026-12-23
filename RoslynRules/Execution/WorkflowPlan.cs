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
        RuleParameter? Parameter = null,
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
            (other.Parameter is null || Parameter is null ||
             Parameter.Name == other.Parameter.Name && Parameter.Type == other.Parameter.Type);
    }

    /// <summary>
    /// One version of a workflow, ready to run: the compiled rules and the order they run in.
    /// It never changes, so any number of threads can use it while the workflow is edited.
    /// </summary>
    internal sealed class WorkflowPlan
    {
        private readonly Dictionary<Guid, CompiledRule> _byId = new();

        /// <summary>The state of the workflow this version was made from. Never matches when a rule still has
        /// to be compiled, because the parameter was not known yet.</summary>
        public long Revision { get; private set; }
        public CompileSettings Settings { get; }

        /// <summary>The active top-level rules in the order they were added.</summary>
        public CompiledRule[] Rules { get; }

        /// <summary>The active top-level rules in the order they run.</summary>
        public CompiledRule[] Ordered { get; private set; } = Array.Empty<CompiledRule>();

        /// <summary>The same rules grouped into steps. The rules of one step can run at the same time.</summary>
        public CompiledRule[][] Steps { get; private set; } = Array.Empty<CompiledRule[]>();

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
            var plan = new WorkflowPlan(rules, revision, settings);
            plan.WorkOutOrder();

            foreach (var rule in plan.Rules)
                plan.Prepare(rule, previous, compiler);

            if (plan._byId.Values.Any(r => r is { IsActive: true, IsPrepared: false }))
                plan.Revision = -1;

            foreach (var rule in plan._byId.Values)
                rule.Source.UseCache(rule.Cache);
            return plan;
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
                rule.UsesDependencies = rule.DependsOnRuleId.HasValue || rule.Children.Any(c => c.UsesDependencies);
                if (rule.IsActive)
                    active.Add(rule);
            }
            return active.ToArray();
        }

        // ==================== ORDER ====================

        private void WorkOutOrder()
        {
            // Higher priority first, then the order the rules were added in.
            Ordered = GraphAlgorithms.TopologicalSort(Rules, r => r.Id, r => r.DependsOnRuleId,
                Comparer<CompiledRule>.Create((a, b) =>
                {
                    var byPriority = b.Priority.CompareTo(a.Priority);
                    return byPriority != 0 ? byPriority : a.Index.CompareTo(b.Index);
                })).ToArray();

            // A rule runs one step after the rule it depends on. A dependency that is missing or switched
            // off does not count; validation reports those.
            var stepOf = new Dictionary<Guid, int>(Ordered.Length);
            foreach (var rule in Ordered)
                stepOf[rule.Id] = rule.DependsOnRuleId is { } id && stepOf.TryGetValue(id, out var step) ? step + 1 : 0;
            Steps = Ordered.GroupBy(r => stepOf[r.Id]).OrderBy(g => g.Key).Select(g => g.ToArray()).ToArray();

            foreach (var rule in _byId.Values)
            {
                if (rule.IsActive && rule.DependsOnRuleId.HasValue)
                    rule.RunFirst = FindRulesToRunFirst(rule);
            }
        }

        private CompiledRule[] FindRulesToRunFirst(CompiledRule rule)
        {
            var found = new List<CompiledRule>();
            var current = rule;
            while (current.DependsOnRuleId is { } id && _byId.TryGetValue(id, out var dependency) && dependency.IsActive)
            {
                if (ReferenceEquals(dependency, rule) || found.Contains(dependency))
                    throw new CircularReferenceException(rule.Id, $"Dependency chain on rule '{rule.Source.Description}'");

                // A parent runs its own children, so running one of them for the other would run it twice.
                if (dependency.Contains(rule) || rule.Contains(dependency))
                    break;

                found.Add(dependency);
                current = dependency;
            }
            found.Reverse();
            return found.ToArray();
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
            else if (!TryBind(rule, previous, previousPlan) && !TryCompile(rule, compiler))
                return;
            rule.IsPrepared = true;

            foreach (var child in rule.Children)
                Prepare(child, previousPlan, compiler);

            // Cached results stay valid only while the rule and its children do the same as before.
            rule.IsUnchanged = reused && ReferenceEquals(rule.Source, previous!.Source) &&
                rule.Children.Length == previous.Children.Length &&
                rule.Children.Zip(previous.Children).All(c => c.First.IsUnchanged && c.First.Id == c.Second.Id);
            if (rule.CacheDuration.HasValue)
                rule.Cache = rule.IsUnchanged && previous!.Cache is { } cache ? cache : new RuleCache();
        }

        private bool TryBind(CompiledRule rule, CompiledRule? previous, WorkflowPlan? previousPlan)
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
                matches = previous is null || !ReferenceEquals(provider, previousPlan!.Settings.Provider) || rule.HasSameTextAs(previous);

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

            if (Settings.Parameter is not { } parameter)
                return false;

            rule.UseCode(
                Rule.CompileText(rule.Source, rule.ExpressionText, typeof(bool), compiler(), parameter, Settings.Namespaces, Settings.References),
                Rule.CompileText(rule.Source, rule.ActionText, typeof(void), compiler(), parameter, Settings.Namespaces, Settings.References),
                parameter);
            return true;
        }

        private static AotCompatibilityException NoCodeForRule(CompiledRule rule) => new(rule.Id, rule.Source.Description);
    }
}
