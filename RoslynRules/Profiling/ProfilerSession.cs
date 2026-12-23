using RoslynRules.Models;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;

namespace RoslynRules.Profiling
{
    /// <summary>
    /// Records every rule a workflow runs, for as long as the session is active.
    /// <para>
    /// Every invocation is kept in memory until the session is released, so profile a limited number
    /// of runs rather than leaving a session active in production.
    /// </para>
    /// </summary>
    /// <example>
    /// <code>
    /// using var session = ProfilerSession.Start(workflow);
    /// workflow.Execute(parameter).ToList();
    /// session.Report().WriteSpeedscope("profile.speedscope.json");
    /// </code>
    /// </example>
    public sealed class ProfilerSession : IDisposable
    {
        private readonly Workflow _workflow;
        private readonly long _start = Stopwatch.GetTimestamp();
        private readonly ConcurrentQueue<RuleInvocation> _invocations = new();

        // The invocation the current code path is running inside. Flows into worker threads and across
        // awaits, so child rules find their parent in parallel, async and timed runs alike.
        private readonly AsyncLocal<RuleInvocation?> _current = new();
        private volatile bool _stopped;

        private ProfilerSession(Workflow workflow) => _workflow = workflow;

        /// <summary>
        /// Starts recording a workflow. Applies to every <c>Execute*</c> call that begins while the
        /// session is active. Rules run outside a workflow, directly or in a <c>RuleBatch</c>, are not recorded.
        /// </summary>
        /// <param name="workflow">The workflow to profile. For a <c>CompiledWorkflow</c>, pass its <c>Workflow</c>.</param>
        /// <exception cref="InvalidOperationException">Thrown when the workflow already has an active session.</exception>
        public static ProfilerSession Start(Workflow workflow)
        {
            ArgumentNullException.ThrowIfNull(workflow);

            var session = new ProfilerSession(workflow);
            if (!workflow.TryAttachProfiler(session))
                throw new InvalidOperationException("This workflow already has an active profiler session.");
            return session;
        }

        /// <summary>
        /// Builds a report of everything recorded so far. Can be called repeatedly, and after disposal.
        /// Rules that are still running are left out.
        /// </summary>
        public ProfileReport Report() => ProfileReport.Create(_workflow, _invocations.ToArray(), _start);

        /// <summary>
        /// Stops recording. The report remains available.
        /// </summary>
        public void Dispose()
        {
            _stopped = true;
            _workflow.DetachProfiler(this);
        }

        internal RuleInvocation Begin(Rule rule)
        {
            var invocation = new RuleInvocation(rule, _current.Value);
            _current.Value = invocation;
            return invocation;
        }

        internal void End(RuleInvocation invocation)
        {
            _current.Value = invocation.Parent;
            if (!_stopped)
                _invocations.Enqueue(invocation);
        }
    }
}
