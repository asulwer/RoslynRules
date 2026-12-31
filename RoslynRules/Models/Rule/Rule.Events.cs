using System;
using System.Diagnostics;

namespace RoslynRules.Models
{
    public sealed partial class Rule
    {
        // ==================== EVENTS ====================

        /// <summary>
        /// Fired before a rule executes. Set Cancel = true to skip execution.
        /// </summary>
        public event EventHandler<RuleExecutingEventArgs>? OnRuleExecuting;

        /// <summary>
        /// Fired after a rule completes execution.
        /// </summary>
        public event EventHandler<RuleExecutedEventArgs>? OnRuleExecuted;

        internal RuleExecutingEventArgs? RaiseExecuting(Execution.RuleInput input)
        {
            if (OnRuleExecuting is not { } handler)
                return null;

            var args = new RuleExecutingEventArgs(this, input.ToArray());
            handler(this, args);
            return args;
        }

        internal void RaiseExecuted(RuleResult result, long start, Exception? exception = null)
            => OnRuleExecuted?.Invoke(this,
                new RuleExecutedEventArgs(this, result, Stopwatch.GetElapsedTime(start), exception));
    }
}
