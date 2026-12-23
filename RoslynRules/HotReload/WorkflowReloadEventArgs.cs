using System;

namespace RoslynRules.HotReload
{
    /// <summary>
    /// Event args fired after a changed rules file was compiled and is now being served.
    /// </summary>
    public sealed class WorkflowReloadedEventArgs : EventArgs
    {
        /// <summary>
        /// The workflow that is now current.
        /// </summary>
        public Models.Workflow Workflow { get; }

        /// <summary>
        /// The workflow that was replaced. Don't hold on to it: its compiled code stays in memory
        /// for as long as it is referenced.
        /// </summary>
        public Models.Workflow Previous { get; }

        /// <summary>
        /// When the swap happened (UTC).
        /// </summary>
        public DateTime TimestampUtc { get; } = DateTime.UtcNow;

        internal WorkflowReloadedEventArgs(Models.Workflow workflow, Models.Workflow previous)
        {
            Workflow = workflow;
            Previous = previous;
        }
    }

    /// <summary>
    /// Event args fired when a reload failed and the last good workflow is still being served.
    /// </summary>
    public sealed class WorkflowReloadFailedEventArgs : EventArgs
    {
        /// <summary>
        /// Why the reload failed: a read, load, validation or compilation error.
        /// </summary>
        public Exception Error { get; }

        /// <summary>
        /// When the reload failed (UTC).
        /// </summary>
        public DateTime TimestampUtc { get; } = DateTime.UtcNow;

        internal WorkflowReloadFailedEventArgs(Exception error) => Error = error;
    }
}
