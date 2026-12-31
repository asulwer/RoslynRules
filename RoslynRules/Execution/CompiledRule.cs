using RoslynRules.Aot;
using RoslynRules.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace RoslynRules.Execution
{
    /// <summary>
    /// One version of a rule, ready to run. It never changes: editing the <see cref="Rule"/> leads to a new
    /// version on the next run, while runs in progress finish with the version they started with.
    /// </summary>
    internal sealed partial class CompiledRule
    {
        public CompiledRule(Rule source, CompiledRule? parent, int index)
        {
            Source = source;
            Parent = parent;
            Index = index;
            Id = source.Id;
            ExpressionText = source.Expression ?? string.Empty;
            ActionText = source.Action ?? string.Empty;
            Priority = source.Priority;

            // Infinite, or longer than the system can wait for (24 days).
            Timeout = source.Timeout is { } limit && limit != System.Threading.Timeout.InfiniteTimeSpan && limit.TotalMilliseconds <= int.MaxValue ? limit : null;
            CacheDuration = source.CacheDuration;
            DependsOnRuleId = source.DependsOnRuleId;

            // The children of a rule that is switched off are switched off too.
            IsActive = source.IsActive && parent is not { IsActive: false };
        }

        /// <summary>The rule as the app sees it: description, events, logger and metrics.</summary>
        public Rule Source { get; }
        public CompiledRule? Parent { get; }

        /// <summary>Position among the rules of the same parent.</summary>
        public int Index { get; }
        public Guid Id { get; }
        public string ExpressionText { get; }
        public string ActionText { get; }
        public int Priority { get; }
        public TimeSpan? Timeout { get; }
        public TimeSpan? CacheDuration { get; }
        public Guid? DependsOnRuleId { get; }
        public bool IsActive { get; }

        // Everything below is filled in while the plan is built, before any run can see it.

        /// <summary>The active child rules, in order.</summary>
        public CompiledRule[] Children { get; set; } = Array.Empty<CompiledRule>();
        public bool HasAnyChildren { get; set; }

        /// <summary>The rule that has to succeed before this one runs, at any level. Null when there is none, or
        /// when it is missing or switched off.</summary>
        public CompiledRule? Dependency { get; set; }

        /// <summary>The rules with the same parent that run before this one, because this rule or one inside it
        /// depends on them or on a rule inside them.</summary>
        public List<CompiledRule> RunAfter { get; } = new();

        /// <summary>The rules outside this one that it, or a rule inside it, depends on.</summary>
        public List<CompiledRule> OutsideDependencies { get; } = new();

        /// <summary>Whether this rule or one inside it looks at the result of another rule.</summary>
        public bool UsesDependencies { get; set; }

        /// <summary>When this rule starts in a full run, compared to the others.</summary>
        public int Position { get; set; }

        private CompiledRule[]? _runFirst;

        /// <summary>The rules to run first when this rule is run by its id, in order.</summary>
        public CompiledRule[] RunFirst => _runFirst ??= FindRulesToRunFirst();

        private CompiledRule[] FindRulesToRunFirst()
        {
            if (OutsideDependencies.Count == 0)
                return Array.Empty<CompiledRule>();

            var needed = new HashSet<CompiledRule>();
            var open = new Stack<CompiledRule>();
            open.Push(this);
            while (open.TryPop(out var rule))
            {
                foreach (var dependency in rule.OutsideDependencies)
                {
                    if (Contains(dependency))
                        continue;

                    // Whether a rule inside another one runs is up to that one, so run it as a whole.
                    var outermost = dependency;
                    while (outermost.Parent is { } parent && !parent.Contains(this))
                        outermost = parent;
                    if (needed.Add(outermost))
                        open.Push(outermost);
                }
            }

            return needed.OrderBy(rule => rule.Position).ToArray();
        }

        public CompiledDelegate? Expression { get; private set; }
        public CompiledDelegate? Action { get; private set; }

        /// <summary>The parameters the delegates expect. Null when there is nothing to check.</summary>
        public RuleParameter[]? Parameters { get; private set; }

        /// <summary>Whether the delegates expect an array with all values, instead of one value.</summary>
        public bool TakesList { get; private set; }

        /// <summary>Whether the code is ready. Rules that are switched off are not prepared.</summary>
        public bool IsPrepared { get; set; }

        /// <summary>Whether this version does the same as the one before, including its children.</summary>
        public bool IsUnchanged { get; set; }
        public RuleCache? Cache { get; set; }

        public bool HasText => ExpressionText.Length > 0 || ActionText.Length > 0;

        public bool HasSameTextAs(CompiledRule other) => HasSameTextAs(other.ExpressionText, other.ActionText);

        /// <summary>A missing, empty and blank action all mean that there is no action.</summary>
        public bool HasSameTextAs(string? expression, string? action) =>
            string.Equals(ExpressionText, expression ?? string.Empty, StringComparison.Ordinal) &&
            (string.Equals(ActionText, action ?? string.Empty, StringComparison.Ordinal) ||
             string.IsNullOrWhiteSpace(ActionText) && string.IsNullOrWhiteSpace(action));

        public void UseCode(CompiledRule other) => UseCode(other.Expression, other.Action, other.Parameters, other.TakesList);

        public void UseCode(CompiledDelegate? expression, CompiledDelegate? action, RuleParameter[]? parameters, bool takesList)
        {
            Expression = expression;
            Action = action;
            Parameters = parameters;
            TakesList = takesList;
        }

        public void UseCode(CompiledRuleBinding binding) => UseCode(
            binding.ExpressionAsync is not null ? new CompiledAsyncInvoker(binding.ExpressionAsync)
                : binding.Expression is not null ? new CompiledInvoker(binding.Expression) : null,
            binding.ActionAsync is not null ? new CompiledAsyncInvoker(binding.ActionAsync)
                : binding.Action is not null ? new CompiledInvoker(binding.Action) : null,
            binding.Parameters?.ToArray() ?? (binding.Parameter is null ? null : new[] { binding.Parameter }),
            takesList: binding.Parameters is not null);

        public bool Contains(CompiledRule other)
        {
            for (var rule = other; rule is not null; rule = rule.Parent)
            {
                if (ReferenceEquals(rule, this))
                    return true;
            }
            return false;
        }

        public override string ToString() => Source.ToString();
    }
}
