using RoslynRules.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace RoslynRules.Profiling
{
    /// <summary>
    /// What happened to a rule invocation.
    /// </summary>
    public enum RuleOutcome
    {
        /// <summary>The rule was evaluated and succeeded.</summary>
        Passed,

        /// <summary>The rule was evaluated and did not succeed.</summary>
        Failed,

        /// <summary>The rule, or a rule inside it, threw an exception.</summary>
        Threw,

        /// <summary>The rule exceeded its timeout.</summary>
        TimedOut,

        /// <summary>A cached result was returned without evaluating the rule.</summary>
        Cached,

        /// <summary>An <c>OnRuleExecuting</c> handler cancelled the rule.</summary>
        Cancelled,

        /// <summary>The rule was skipped because the rule it depends on did not succeed.</summary>
        SkippedByDependency
    }

    /// <summary>
    /// One rule invocation. Only child rules nest, because only they run inside another rule; a rule
    /// that depends on another runs after it, and appears next to it.
    /// </summary>
    public sealed class ProfileNode
    {
        /// <summary>The rule that ran.</summary>
        public Guid RuleId { get; }

        /// <summary>The rule's description.</summary>
        public string Description { get; }

        /// <summary>The rule this one depends on, if any.</summary>
        public Guid? DependsOnRuleId { get; }

        /// <summary>When the rule started, in milliseconds since the session started.</summary>
        public double StartMs { get; }

        /// <summary>How long the rule took, including its child rules.</summary>
        public double DurationMs { get; }

        /// <summary>How long the rule took, excluding its child rules.</summary>
        public double SelfMs { get; }

        /// <summary>What happened to the rule.</summary>
        public RuleOutcome Outcome { get; }

        /// <summary>Whether the rule reported success. Tells passed and failed cached results apart.</summary>
        public bool Success { get; }

        /// <summary>Child rules that ran inside this one, in execution order.</summary>
        public IReadOnlyList<ProfileNode> Children { get; }

        internal long StartTicks { get; }
        internal long EndTicks { get; }

        internal ProfileNode(RuleInvocation invocation, long sessionStart, long endTicks, IReadOnlyList<ProfileNode> children)
        {
            RuleId = invocation.Rule.Id;
            Description = ProfileReport.NameOf(invocation.Rule);
            DependsOnRuleId = invocation.Rule.DependsOnRuleId;
            StartTicks = invocation.Start - sessionStart;
            EndTicks = endTicks - sessionStart;
            StartMs = ProfileReport.ToMs(StartTicks);
            DurationMs = ProfileReport.ToMs(EndTicks - StartTicks);
            SelfMs = ProfileReport.ToMs(EndTicks - StartTicks - children.Sum(c => c.EndTicks - c.StartTicks));
            Outcome = invocation.Outcome!.Value;
            Success = invocation.Success;
            Children = children;
        }
    }

    /// <summary>
    /// Totals for one rule across all recorded invocations.
    /// </summary>
    public sealed class RuleProfile
    {
        /// <summary>The rule.</summary>
        public Guid RuleId { get; }

        /// <summary>The rule's description.</summary>
        public string Description { get; }

        /// <summary>Number of recorded invocations, including cached, cancelled and skipped ones.</summary>
        public int Calls { get; }

        /// <summary>Total time in this rule, including its child rules.</summary>
        public double TotalMs { get; }

        /// <summary>Total time in this rule, excluding its child rules.</summary>
        public double SelfMs { get; }

        internal RuleProfile(IReadOnlyCollection<ProfileNode> nodes)
        {
            var first = nodes.First();
            RuleId = first.RuleId;
            Description = first.Description;
            Calls = nodes.Count;
            TotalMs = nodes.Sum(n => n.DurationMs);
            SelfMs = nodes.Sum(n => n.SelfMs);
        }
    }

    /// <summary>
    /// A snapshot of what a <see cref="ProfilerSession"/> recorded.
    /// </summary>
    public sealed class ProfileReport
    {
        private readonly Dictionary<Guid, string> _ruleNames;

        /// <summary>
        /// Top-level rule invocations in start order.
        /// </summary>
        public IReadOnlyList<ProfileNode> Roots { get; }

        /// <summary>
        /// Totals per rule, most time spent in the rule itself first.
        /// </summary>
        public IReadOnlyList<RuleProfile> Rules { get; }

        private ProfileReport(IReadOnlyList<ProfileNode> roots, Dictionary<Guid, string> ruleNames)
        {
            Roots = roots;
            _ruleNames = ruleNames;
            Rules = roots.SelectMany(Flatten)
                .GroupBy(n => n.RuleId)
                .Select(g => new RuleProfile(g.ToList()))
                .OrderByDescending(r => r.SelfMs)
                .ToList();
        }

        /// <summary>
        /// Writes the report as a speedscope file. Open it at https://www.speedscope.app.
        /// </summary>
        public void WriteSpeedscope(string path) => File.WriteAllText(path, ToSpeedscopeJson());

        /// <summary>
        /// Returns the report in the speedscope JSON format.
        /// <para>
        /// Rules that overlap, as in parallel and async runs, are spread over several lanes. Each lane is
        /// a separate profile in speedscope and does not correspond to a thread.
        /// </para>
        /// </summary>
        public string ToSpeedscopeJson() => SpeedscopeExporter.Export(this, _ruleNames);

        internal static ProfileReport Create(Workflow workflow, RuleInvocation[] invocations, long sessionStart)
        {
            var childrenOf = invocations.Where(i => i.Parent is not null).ToLookup(i => i.Parent!);

            ProfileNode? Build(RuleInvocation invocation, long latestEnd)
            {
                // After a timeout the abandoned rule may keep running its children. That time is not part
                // of the parent, so cut it off where the parent ended.
                if (invocation.Start > latestEnd)
                    return null;

                var end = Math.Min(invocation.End, latestEnd);
                var children = childrenOf[invocation]
                    .OrderBy(c => c.Start)
                    .Select(c => Build(c, end))
                    .OfType<ProfileNode>()
                    .ToList();
                return new ProfileNode(invocation, sessionStart, end, children);
            }

            var roots = invocations.Where(i => i.Parent is null)
                .OrderBy(i => i.Start)
                .Select(i => Build(i, long.MaxValue)!)
                .ToList();

            var names = new Dictionary<Guid, string>();
            foreach (var rule in workflow.Rules)
                names[rule.Id] = NameOf(rule);

            return new ProfileReport(roots, names);
        }

        internal static string NameOf(Rule rule) =>
            string.IsNullOrWhiteSpace(rule.Description) ? $"Rule {rule.Id}" : rule.Description;

        internal static double ToMs(long stopwatchTicks) => stopwatchTicks * 1000.0 / Stopwatch.Frequency;

        private static IEnumerable<ProfileNode> Flatten(ProfileNode node) =>
            node.Children.SelectMany(Flatten).Prepend(node);
    }
}
