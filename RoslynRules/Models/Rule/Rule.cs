using Microsoft.Extensions.Logging;
using RoslynRules.Exceptions;
using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Text.Json.Serialization;
using System.Threading;

namespace RoslynRules.Models
{
    /// <summary>
    /// Represents an individual rule within a workflow.
    /// Each rule evaluates an optional boolean Expression, executes an optional Action,
    /// and can contain child rules that must all succeed for the parent to succeed.
    /// A rule only runs as part of a <see cref="Models.Workflow"/>, which compiles it when needed.
    /// It can be edited at any time; the next run of the workflow uses the change.
    /// Supports both synchronous and asynchronous expressions.
    /// </summary>
    public sealed partial class Rule
    {
        // The list this rule is in: the rules of a workflow or the child rules of another rule.
        private RuleList? _owner;
        private volatile Workflow? _workflow;
        private readonly RuleList _childRules;

        // Result cache of the version of this rule that runs now. Null when nothing is cached.
        private volatile Execution.RuleCache? _resultCache;

        /// <summary>
        /// Initializes a new rule with default values.
        /// </summary>
        public Rule()
        {
            _childRules = new RuleList(this);
        }

        /// <summary>
        /// Stores a value that affects how the rule runs, and tells the workflow about the change.
        /// </summary>
        private void Set<T>(ref T field, T value)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return;

            field = value;
            _workflow?.MarkChanged();
        }

        internal RuleList? Owner
        {
            get => _owner;
            set => _owner = value;
        }

        internal RuleList ChildList => _childRules;

        internal bool TryClaim(RuleList list) => Interlocked.CompareExchange(ref _owner, list, null) is null;

        internal void SetWorkflow(Workflow? workflow)
        {
            _workflow = workflow;
            foreach (var child in _childRules.Items)
                child.SetWorkflow(workflow);
        }

        /// <summary>
        /// Unique identifier for the rule.
        /// </summary>
        public Guid Id { get; init; } = Guid.NewGuid();

        /// <summary>
        /// Semantic version of this rule. Used for tracking changes and compatibility.
        /// Defaults to 1.0.0 for new rules.
        /// </summary>
        public RuleVersion Version
        {
            get => _version;
            set => _version = value;
        }
        private RuleVersion _version = new(1, 0, 0);

        /// <summary>
        /// When this rule was created. Automatically set on first compilation.
        /// </summary>
        public DateTime CreatedAt { get; init; } = DateTime.UtcNow;

        /// <summary>
        /// When this rule was last modified. Updated automatically when properties change.
        /// </summary>
        public DateTime ModifiedAt
        {
            get => _modifiedAt;
            set => _modifiedAt = value;
        }
        private DateTime _modifiedAt = DateTime.UtcNow;

        /// <summary>
        /// Optional identifier of the user/system that last modified this rule.
        /// </summary>
        public string? ModifiedBy
        {
            get => _modifiedBy;
            set => _modifiedBy = value;
        }
        private string? _modifiedBy;

        /// <summary>
        /// Public constructor for external factory methods.
        /// Preserves the specified ID without generating a new one.
        /// </summary>
        public Rule(Guid id) : this()
        {
            Id = id;
        }

        /// <summary>
        /// Creates a new rule with the specified version.
        /// </summary>
        public Rule(Guid id, RuleVersion version) : this()
        {
            Id = id;
            _version = version;
        }

        /// <summary>
        /// Bumps the major version (resetting minor and patch to 0).
        /// Use for breaking changes.
        /// </summary>
        public void BumpMajorVersion(string? modifiedBy = null)
        {
            _version = _version.IncrementMajor();
            _modifiedAt = DateTime.UtcNow;
            _modifiedBy = modifiedBy;
        }

        /// <summary>
        /// Bumps the minor version (resetting patch to 0).
        /// Use for new features (backward compatible).
        /// </summary>
        public void BumpMinorVersion(string? modifiedBy = null)
        {
            _version = _version.IncrementMinor();
            _modifiedAt = DateTime.UtcNow;
            _modifiedBy = modifiedBy;
        }

        /// <summary>
        /// Bumps the patch version.
        /// Use for bug fixes (backward compatible).
        /// </summary>
        public void BumpPatchVersion(string? modifiedBy = null)
        {
            _version = _version.IncrementPatch();
            _modifiedAt = DateTime.UtcNow;
            _modifiedBy = modifiedBy;
        }

        /// <summary>
        /// Human-readable description of the rule's purpose.
        /// </summary>
        public string Description 
        { 
            get => _description;
            set => _description = value;
        }
        private string _description = string.Empty;

        /// <summary>
        /// Localization key for the rule description. When set, <see cref="GetLocalizedDescription"/>
        /// uses <see cref="IRuleDescriptionProvider"/> to resolve the key to a localized string.
        /// Falls back to <see cref="Description"/> when null or when no provider is available.
        /// </summary>
        public string? DescriptionKey
        {
            get => _descriptionKey;
            set => _descriptionKey = value;
        }
        private string? _descriptionKey;

        /// <summary>
        /// Optional description provider for localization. Set this to enable
        /// <see cref="GetLocalizedDescription"/> to resolve <see cref="DescriptionKey"/>.
        /// </summary>
        [JsonIgnore, IgnoreDataMember]
        public IRuleDescriptionProvider? DescriptionProvider { get; set; }

        /// <summary>
        /// When false, the rule is skipped during execution.
        /// </summary>
        public bool IsActive 
        { 
            get => _isActive;
            set => Set(ref _isActive, value);
        }
        private bool _isActive = true;

        /// <summary>
        /// Execution priority. Higher values execute first.
        /// Default is 0. Negative values execute after default priority rules.
        /// </summary>
        public int Priority
        {
            get => _priority;
            set => Set(ref _priority, value);
        }
        private int _priority = 0;

        /// <summary>
        /// C# boolean expression evaluated during execution.
        /// Can contain async code (await) if the expression is marked async.
        /// If empty, the expression is treated as passing.
        /// </summary>
        public string Expression 
        { 
            get => _expression;
            set => Set(ref _expression, value);
        }
        private string _expression = string.Empty;

        /// <summary>
        /// C# expression executed as an action when the rule succeeds.
        /// Can contain async code (await) if the expression is marked async.
        /// If empty, no action is performed.
        /// </summary>
        public string Action 
        { 
            get => _action;
            set => Set(ref _action, value);
        }
        private string _action = string.Empty;

        /// <summary>
        /// Id of the workflow this rule belongs to. Follows <see cref="Workflow"/> once the rule is in a
        /// workflow; a value set by hand is only used until then.
        /// </summary>
        public Guid? WorkflowId
        {
            get => _workflow?.Id ?? _workflowId;
            set => _workflowId = value;
        }
        private Guid? _workflowId;

        /// <summary>
        /// The workflow this rule belongs to, directly or as a child rule. Set automatically when the rule
        /// is added to a workflow. A rule can only be in one workflow at a time.
        /// </summary>
        [JsonIgnore, IgnoreDataMember]
        public Workflow? Workflow => _workflow;

        /// <summary>
        /// Id of the parent rule. Follows <see cref="ParentRule"/> once this is a child rule; a value set by
        /// hand is only used until then.
        /// </summary>
        public Guid? ParentRuleId
        {
            get => ParentRule?.Id ?? _parentRuleId;
            set => _parentRuleId = value;
        }
        private Guid? _parentRuleId;

        /// <summary>
        /// Maximum time allowed for rule execution. Null and <see cref="System.Threading.Timeout.InfiniteTimeSpan"/>
        /// mean no timeout, and so does a time longer than 24 days.
        /// Applies to both Expression and Action execution.
        /// </summary>
        public TimeSpan? Timeout
        {
            get => _timeout;
            set
            {
                if (value < TimeSpan.Zero && value != System.Threading.Timeout.InfiniteTimeSpan)
                    throw new ArgumentOutOfRangeException(nameof(value), value, "A timeout cannot be negative.");
                Set(ref _timeout, value);
            }
        }
        private TimeSpan? _timeout;

        /// <summary>
        /// Duration to cache rule evaluation results. Null means no caching.
        /// When set, repeated executions with identical parameters return cached results.
        /// Child rules are evaluated independently; only this rule's final result is cached.
        /// </summary>
        public TimeSpan? CacheDuration
        {
            get => _cacheDuration;
            set => Set(ref _cacheDuration, value);
        }
        private TimeSpan? _cacheDuration;

        /// <summary>
        /// The rule this is a child of, or null. Set automatically when the rule is added to
        /// <see cref="ChildRules"/>.
        /// </summary>
        [JsonIgnore, IgnoreDataMember]
        public Rule? ParentRule => _owner?.Parent;

        /// <summary>
        /// Child rules that must all succeed for this parent rule to succeed.
        /// Evaluated bottom-up before the parent's Expression and Action.
        /// Assigning a list copies its rules; add later ones to this property, not to that list.
        /// </summary>
        public IList<Rule> ChildRules 
        { 
            get => _childRules;
            set
            {
                if (!ReferenceEquals(value, _childRules))
                    _childRules.ReplaceWith(value);
            }
        }

        /// <summary>
        /// Foreign key referencing another rule that this rule depends on.
        /// When set, the dependency rule's result is made available during execution.
        /// The dependent rule executes after its dependency, and is skipped (Success=false with
        /// <see cref="RuleResult.SkippedByRuleId"/> set) if the dependency does not succeed.
        /// </summary>
        public Guid? DependsOnRuleId
        {
            get => _dependsOnRuleId;
            set => Set(ref _dependsOnRuleId, value);
        }
        private Guid? _dependsOnRuleId;

        /// <summary>
        /// Navigation property to the rule this rule depends on.
        /// </summary>
        public Rule? DependsOnRule
        {
            get => _dependsOnRule;
            set => _dependsOnRule = value;
        }
        private Rule? _dependsOnRule;

        /// <summary>
        /// Optional logger for observing rule execution.
        /// Set this to any ILogger implementation (Serilog, NLog, etc.).
        /// </summary>
        [JsonIgnore, IgnoreDataMember]
        public ILogger? Logger { get; set; }

        /// <summary>
        /// Execution metrics for this rule: eval count, average time, failure rate, last execution.
        /// Updated atomically during execution. Access is thread-safe.
        /// </summary>
        [JsonIgnore, IgnoreDataMember]
        public RuleMetrics Metrics => new RuleMetrics(_metrics.EvalCount, _metrics.FailureCount, _metrics.TotalTicks, _metrics.LastExecuted?.Ticks ?? 0);

        /// <summary>
        /// Clears the cached result for this rule, forcing the next evaluation to re-execute.
        /// Also resets execution metrics.
        /// Thread-safe.
        /// </summary>
        public void ClearCache()
        {
            _resultCache?.Clear();
            _metrics.Reset();
        }
        private RuleMetrics _metrics;

        internal void RecordMetrics(long elapsedTicks, bool failed) => _metrics.Record(elapsedTicks, failed);

        internal void UseCache(Execution.RuleCache? cache) => _resultCache = cache;

        /// <summary>
        /// Returns a localized description of the rule.
        /// If <see cref="DescriptionKey"/> is set and <see cref="DescriptionProvider"/> is available,
        /// resolves the key through the provider. Otherwise falls back to <see cref="Description"/>.
        /// </summary>        /// <param name="culture">Optional culture code (e.g., "en-US", "fr-FR"). Null uses the default culture.</param>
        /// <returns>The localized or default rule description.</returns>
        public string GetLocalizedDescription(string? culture = null)
        {
            if (!string.IsNullOrEmpty(DescriptionKey) && DescriptionProvider != null)
            {
                var localized = DescriptionProvider.GetDescription(DescriptionKey, culture);
                if (!string.IsNullOrEmpty(localized))
                    return localized;
            }

            return Description;
        }

        /// <summary>
        /// Returns a string that represents the current object.
        /// </summary>
        public override string ToString() => $"Rule: {Description} (Id: {Id})";
    }
}
