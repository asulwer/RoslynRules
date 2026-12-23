using RoslynRules.Aot;
using RoslynRules.Models;
using System;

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
            Timeout = source.Timeout;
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

        /// <summary>The rules to run first when this rule is run by its id, in order.</summary>
        public CompiledRule[] RunFirst { get; set; } = Array.Empty<CompiledRule>();

        /// <summary>Whether this rule or one of its children looks at the result of another rule.</summary>
        public bool UsesDependencies { get; set; }

        public CompiledDelegate? Expression { get; private set; }
        public CompiledDelegate? Action { get; private set; }

        /// <summary>The parameter the delegates expect. Null when there is nothing to check.</summary>
        public RuleParameter? Parameter { get; private set; }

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

        public void UseCode(CompiledRule other) => UseCode(other.Expression, other.Action, other.Parameter);

        public void UseCode(CompiledDelegate? expression, CompiledDelegate? action, RuleParameter? parameter)
        {
            Expression = expression;
            Action = action;
            Parameter = parameter;
        }

        public void UseCode(CompiledRuleBinding binding) => UseCode(
            binding.ExpressionAsync is not null ? new CompiledAsyncInvoker(binding.ExpressionAsync)
                : binding.Expression is not null ? new CompiledInvoker(binding.Expression) : null,
            binding.ActionAsync is not null ? new CompiledAsyncInvoker(binding.ActionAsync)
                : binding.Action is not null ? new CompiledInvoker(binding.Action) : null,
            binding.Parameter);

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
