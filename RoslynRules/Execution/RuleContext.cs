using RoslynRules.Models;
using System;
using System.Collections.Concurrent;

namespace RoslynRules.Execution
{
    /// <summary>
    /// The results of the rules that already ran in one run of a workflow. Decides whether the rules that
    /// depend on them run or are skipped. Several rules can use it at the same time.
    /// </summary>
    internal sealed class RuleContext
    {
        private readonly ConcurrentDictionary<Guid, RuleResult> _results = new();

        /// <summary>The profiler session that records this run, or null when not profiling.</summary>
        public Profiling.ProfilerSession? Profiler { get; init; }

        public void StoreResult(Guid ruleId, RuleResult result) => _results[ruleId] = result;

        /// <summary>Returns the result of a rule, or null when it did not run.</summary>
        public RuleResult? GetResult(Guid ruleId)
        {
            // RuleResult is a struct, so a miss must be turned into null explicitly;
            // returning the out value would look like a failed result.
            return _results.TryGetValue(ruleId, out var result) ? result : null;
        }
    }
}
