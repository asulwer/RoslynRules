using System;

namespace RoslynRules.Exceptions
{
    /// <summary>
    /// Base exception for all Rules engine errors.
    /// Catch this to handle any rule-related failure.
    /// </summary>
    public abstract class RulesException : Exception
    {
        protected RulesException(string message) : base(message) { }
        protected RulesException(string message, Exception inner) : base(message, inner) { }
    }

    /// <summary>
    /// Thrown when rule structure or syntax validation fails.
    /// Call Validate() before Compile() to catch these early.
    /// </summary>
    public class RuleValidationException : RulesException
    {
        public RuleValidationException(string message) : base(message) { }
    }

    /// <summary>
    /// Thrown when a rule is added below itself, or when rules depend on each other in a circle.
    /// </summary>
    public class CircularReferenceException : RuleValidationException
    {
        public Guid RuleId { get; }
        public string RuleDescription { get; }

        public CircularReferenceException(Guid ruleId, string description)
            : base($"Circular child rule reference detected at rule '{description}' (Id: {ruleId}). A rule cannot contain itself or an ancestor as a child.")
        {
            RuleId = ruleId;
            RuleDescription = description;
        }

        private CircularReferenceException(string message, Guid ruleId, string description) : base(message)
        {
            RuleId = ruleId;
            RuleDescription = description;
        }

        internal static CircularReferenceException InDependencies(Guid ruleId, string description) => new(
            $"Circular dependency detected at rule '{description}' (Id: {ruleId}). It depends, directly or through other rules, on a rule that has to wait for it.",
            ruleId, description);
    }

    /// <summary>
    /// Thrown when a C# expression contains syntax errors.
    /// </summary>
    public class SyntaxErrorException : RuleValidationException
    {
        public string Expression { get; }
        public string[] Errors { get; }

        public SyntaxErrorException(string expression, string[] errors)
            : base($"Syntax error in expression: {string.Join("; ", errors)}")
        {
            Expression = expression;
            Errors = errors;
        }
    }

    /// <summary>
    /// Thrown when rule compilation fails (Roslyn compilation errors).
    /// </summary>
    public class RuleCompilationException : RulesException
    {
        public RuleCompilationException(string message) : base(message) { }
        public RuleCompilationException(string message, Exception inner) : base(message, inner) { }

        public RuleCompilationException(Guid ruleId, string message, Exception inner) : base(message, inner)
            => RuleId = ruleId;

        /// <summary>
        /// Id of the rule that does not compile, or an empty id when it is not known.
        /// </summary>
        public Guid RuleId { get; protected init; }
    }

    /// <summary>
    /// Thrown when a workflow has no rule with the requested id.
    /// </summary>
    public class RuleNotFoundException : RulesException
    {
        public Guid RuleId { get; }

        public RuleNotFoundException(Guid ruleId, Guid workflowId, string workflowDescription)
            : base($"Workflow '{workflowDescription}' (Id: {workflowId}) has no rule with Id {ruleId}.")
        {
            RuleId = ruleId;
        }
    }

    /// <summary>
    /// Thrown when attempting to execute a rule that has nothing to run.
    /// </summary>
    public class NotCompiledException : RuleCompilationException
    {
        public NotCompiledException(Guid ruleId)
            : base($"Rule (Id: {ruleId}) has no Expression, Action or ChildRules to run.")
        {
            RuleId = ruleId;
        }
    }

    /// <summary>
    /// Thrown when a rule exceeds its configured timeout during execution.
    /// </summary>
    public class RuleTimeoutException : RulesException
    {
        public Guid RuleId { get; }
        public TimeSpan Timeout { get; }

        public RuleTimeoutException(Guid ruleId, TimeSpan timeout)
            : base($"Rule (Id: {ruleId}) exceeded timeout of {timeout.TotalSeconds}s.")
        {
            RuleId = ruleId;
            Timeout = timeout;
        }
    }

    /// <summary>
    /// Thrown when a workflow is invalid (empty, duplicate IDs, etc.).
    /// </summary>
    public class WorkflowException : RulesException
    {
        public WorkflowException(string message) : base(message) { }
    }

    /// <summary>
    /// Thrown when a workflow contains duplicate rule IDs.
    /// </summary>
    public class DuplicateRuleIdException : WorkflowException
    {
        public Guid[] DuplicateIds { get; }

        public DuplicateRuleIdException(Guid[] duplicateIds)
            : base($"Workflow contains duplicate rule IDs: {string.Join(", ", duplicateIds)}")
        {
            DuplicateIds = duplicateIds;
        }
    }

    /// <summary>
    /// Thrown when a JIT-only API is called in an AOT/trimming environment.
    /// Under AOT, compile rules at build time with the RoslynRules.SourceGenerator package and call
    /// <see cref="Models.Workflow.BindCompiled"/> instead.
    /// </summary>
    public class AotCompatibilityException : RulesException
    {
        public string ApiName { get; }

        public AotCompatibilityException(string apiName)
            : base($"'{apiName}' is not available in AOT/trimming mode. " +
                   "Compile rules at build time with the RoslynRules.SourceGenerator package " +
                   "and call BindCompiled instead of Compile. See https://github.com/asulwer/RoslynRules/blob/master/docs/aot.md")
        {
            ApiName = apiName;
        }

        internal AotCompatibilityException(Guid ruleId, string ruleDescription)
            : base($"Rule '{ruleDescription}' (Id: {ruleId}) has no build-time code that matches its Expression and Action. " +
                   "Rules cannot be compiled in AOT/trimming mode, so a rule that is new or was edited needs a new build. " +
                   "See https://github.com/asulwer/RoslynRules/blob/master/docs/aot.md")
        {
            ApiName = nameof(Models.Workflow.Compile);
        }
    }
}
