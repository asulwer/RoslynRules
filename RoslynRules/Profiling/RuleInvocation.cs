using RoslynRules.Exceptions;
using RoslynRules.Models;
using System;
using System.Diagnostics;

namespace RoslynRules.Profiling
{
    /// <summary>
    /// One recorded rule invocation. Written by the thread running the rule and handed to the
    /// session once it has ended.
    /// </summary>
    internal sealed class RuleInvocation
    {
        public Rule Rule { get; }
        public RuleInvocation? Parent { get; }
        public long Start { get; }
        public long End { get; private set; }
        public bool Success { get; private set; }

        /// <summary>
        /// Set while the rule runs when the result alone does not show what happened (cached or cancelled).
        /// </summary>
        public RuleOutcome? Outcome { get; set; }

        public RuleInvocation(Rule rule, RuleInvocation? parent)
        {
            Rule = rule;
            Parent = parent;
            Start = Stopwatch.GetTimestamp();
        }

        public void Complete(RuleResult result)
        {
            End = Stopwatch.GetTimestamp();
            Success = result.Success;
            Outcome ??= result.SkippedByRuleId.HasValue ? RuleOutcome.SkippedByDependency
                : result.Exception is not null ? RuleOutcome.Threw
                : result.Success ? RuleOutcome.Passed
                : RuleOutcome.Failed;
        }

        public void Complete(Exception exception)
        {
            End = Stopwatch.GetTimestamp();
            Outcome = exception is RuleTimeoutException timeout && timeout.RuleId == Rule.Id
                ? RuleOutcome.TimedOut
                : RuleOutcome.Threw;
        }
    }
}
