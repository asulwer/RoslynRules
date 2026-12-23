using RoslynRules.Abstractions;
using RoslynRules.Aot;
using RoslynRules.Compiler;
using RoslynRules.Exceptions;
using RoslynRules.Execution;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace RoslynRules.Models
{
    /// <summary>
    /// A workflow is a container for a collection of rules that are evaluated together.
    /// Rules only run inside a workflow, which compiles them when needed. The workflow and its rules can be
    /// edited at any time, also while it is running: the next run compiles what is new or changed, and runs
    /// in progress finish with the rules they started with.
    /// Supports both sequential and parallel execution of independent rules, or running one rule by its id.
    /// Supports both synchronous and asynchronous expressions.
    /// Supports rule action chaining via DependsOnRuleId for data-flow dependencies.
    /// </summary>
    public class Workflow : IRuleEngine
    {
        private readonly RuleList _rules;

        // Goes up with every change to a rule that affects how it runs.
        private long _revision;

        // The version that runs. Out of date when its revision is not the current one.
        private volatile WorkflowPlan? _plan;

        // Guards compiling, so that threads that need the same new version compile it only once.
        private readonly object _planLock = new();
        private CompileSettings _settings = new();
        private ExpressionCompiler? _compiler;

        private volatile Profiling.ProfilerSession? _profiler;

        /// <summary>
        /// Initializes a new workflow with default values.
        /// </summary>
        public Workflow()
        {
            _rules = new RuleList(this);
        }

        /// <summary>
        /// Unique identifier for the workflow.
        /// </summary>
        public Guid Id { get; init; } = Guid.NewGuid();

        /// <summary>
        /// Human-readable description of the workflow.
        /// </summary>
        public string Description { get; set; } = string.Empty;

        /// <summary>
        /// Semantic version of this workflow. Used for tracking changes and compatibility.
        /// Defaults to 1.0.0 for new workflows.
        /// </summary>
        public RuleVersion Version
        {
            get => _version;
            set => _version = value;
        }
        private RuleVersion _version = new(1, 0, 0);

        /// <summary>
        /// When this workflow was created.
        /// </summary>
        public DateTime CreatedAt { get; init; } = DateTime.UtcNow;

        /// <summary>
        /// When this workflow was last modified.
        /// </summary>
        public DateTime ModifiedAt
        {
            get => _modifiedAt;
            set => _modifiedAt = value;
        }
        private DateTime _modifiedAt = DateTime.UtcNow;

        /// <summary>
        /// Optional identifier of the user/system that last modified this workflow.
        /// </summary>
        public string? ModifiedBy { get; set; }

        /// <summary>
        /// When false, the entire workflow and its rules are skipped.
        /// </summary>
        public bool IsActive { get; set; } = true;

        /// <summary>
        /// Top-level rules in this workflow. Child rules are nested inside their parents.
        /// Adding a rule sets its <see cref="Rule.Workflow"/>. A rule can only be in one workflow.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when adding a rule that is already in a workflow or is a child of another rule.</exception>
        public IList<Rule> Rules
        {
            get => _rules;
            set
            {
                if (!ReferenceEquals(value, _rules))
                    _rules.ReplaceWith(value);
            }
        }

        /// <summary>
        /// Checks if all rules in this workflow have compatible versions with the target workflow.
        /// Rules with the same major version and equal or greater minor/patch are compatible.
        /// </summary>
        /// <param name="target">The workflow to compare against.</param>
        /// <returns>True if this workflow's version is compatible with the target.</returns>
        public bool IsVersionCompatibleWith(Workflow target)
        {
            return Version.IsCompatibleWith(target.Version);
        }

        /// <summary>
        /// Gets a dictionary of all rules by their version status.
        /// Useful for migration planning and compatibility analysis.
        /// </summary>
        /// <returns>Dictionary of rule IDs to their versions.</returns>
        public Dictionary<Guid, RuleVersion> GetRuleVersions()
        {
            var result = new Dictionary<Guid, RuleVersion>();
            foreach (var rule in Rules)
            {
                CollectRuleVersions(rule, result);
            }
            return result;
        }

        private static void CollectRuleVersions(Rule rule, Dictionary<Guid, RuleVersion> versions)
        {
            versions[rule.Id] = rule.Version;
            foreach (var child in rule.ChildRules)
            {
                CollectRuleVersions(child, versions);
            }
        }

        /// <summary>
        /// Bumps the major version (resetting minor and patch to 0).
        /// Use for breaking changes.
        /// </summary>
        public void BumpMajorVersion(string? modifiedBy = null)
        {
            _version = _version.IncrementMajor();
            _modifiedAt = DateTime.UtcNow;
            ModifiedBy = modifiedBy;
        }

        /// <summary>
        /// Bumps the minor version (resetting patch to 0).
        /// Use for new features (backward compatible).
        /// </summary>
        public void BumpMinorVersion(string? modifiedBy = null)
        {
            _version = _version.IncrementMinor();
            _modifiedAt = DateTime.UtcNow;
            ModifiedBy = modifiedBy;
        }

        /// <summary>
        /// Bumps the patch version.
        /// Use for bug fixes (backward compatible).
        /// </summary>
        public void BumpPatchVersion(string? modifiedBy = null)
        {
            _version = _version.IncrementPatch();
            _modifiedAt = DateTime.UtcNow;
            ModifiedBy = modifiedBy;
        }

        /// <summary>
        /// Validates the entire workflow and all contained rules.
        /// Checks workflow consistency and delegates to each rule's Validate method.
        /// Also validates that dependency chains (DependsOnRuleId) contain no cycles.
        /// Call before Compile to catch errors early.
        /// </summary>
        /// <exception cref="WorkflowException">Thrown when workflow has no active rules.</exception>
        /// <exception cref="RuleValidationException">Thrown when a rule is invalid.</exception>
        /// <exception cref="DuplicateRuleIdException">Thrown when duplicate rule IDs exist.</exception>
        /// <exception cref="CircularReferenceException">Thrown when a dependency cycle is detected.</exception>
        public void Validate()
        {
            var errors = ValidateAll();
            if (errors.Any())
            {
                // Throw the most specific exception type based on the first error
                var first = errors[0];
                switch (first.ErrorType)
                {
                    case ValidationErrorType.CircularReference:
                        throw new CircularReferenceException(first.EntityId!.Value, first.EntityDescription ?? "");
                    case ValidationErrorType.DuplicateRuleId:
                        throw new DuplicateRuleIdException(errors.Where(e => e.ErrorType == ValidationErrorType.DuplicateRuleId).Select(e => e.EntityId!.Value).ToArray());
                    case ValidationErrorType.MissingDependency:
                        throw new RuleValidationException(first.Message);
                    case ValidationErrorType.SyntaxError:
                        throw new SyntaxErrorException("", new[] { first.Message });
                    default:
                        throw new WorkflowException(first.Message);
                }
            }
        }

        /// <summary>
        /// Validates the entire workflow and all contained rules, returning all errors found.
        /// Does not throw — returns an empty array if validation succeeds.
        /// Checks workflow consistency, rule syntax, duplicate IDs, and dependency cycles.
        /// </summary>
        /// <returns>Array of validation errors. Empty if valid.</returns>
        public ValidationError[] ValidateAll()
        {
            var errors = new List<ValidationError>();

            // 1. Workflow must have at least one active rule.
            var activeRules = Rules.Where(r => r.IsActive).ToList();
            if (activeRules.Count == 0)
            {
                errors.Add(new ValidationError(
                    $"Workflow '{Description}' (Id: {Id}) has no active rules.",
                    ValidationErrorType.NoActiveRules, Id, Description));
                return errors.ToArray();
            }

            // 2. Validate each top-level rule, passing available IDs for dependency checks.
            var availableIds = activeRules.Select(r => r.Id).ToList();
            foreach (var rule in activeRules)
            {
                errors.AddRange(rule.ValidateAll(availableIds));
            }

            // 3. Detect duplicate rule IDs. Rules are run by id, so child and inactive rules count too.
            var ids = AllRules(_rules.Items).Select(r => r.Id);
            var duplicates = ids.GroupBy(id => id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            if (duplicates.Any())
            {
                foreach (var dupId in duplicates)
                {
                    errors.Add(new ValidationError(
                        $"Duplicate rule ID: {dupId}",
                        ValidationErrorType.DuplicateRuleId, dupId));
                }
            }

            // 4. Validate dependency chains: no cycles, all referenced rules exist.
            ValidateDependencies(errors);

            return errors.ToArray();
        }

        /// <summary>
        /// Validates that all DependsOnRuleId references are valid and form no cycles.
        /// Errors are collected into the provided list instead of thrown.
        /// </summary>
        private void ValidateDependencies(List<ValidationError> errors)
        {
            var activeRules = Rules.Where(r => r.IsActive).ToList();
            var ruleLookup = new Dictionary<Guid, Rule>();
            foreach (var rule in activeRules)
            {
                if (!ruleLookup.ContainsKey(rule.Id))
                {
                    ruleLookup[rule.Id] = rule;
                }
                // Duplicate IDs are reported separately by ValidateAll
            }
            var visited = new HashSet<Guid>();
            var recursionStack = new HashSet<Guid>();

            foreach (var rule in activeRules)
            {
                if (!visited.Contains(rule.Id))
                {
                    try
                    {
                        ValidateDependencyChain(rule, ruleLookup, visited, recursionStack);
                    }
                    catch (CircularReferenceException ex)
                    {
                        errors.Add(new ValidationError(
                            ex.Message, ValidationErrorType.CircularReference, ex.RuleId, ex.RuleDescription));
                    }
                    catch (RuleValidationException ex)
                    {
                        errors.Add(new ValidationError(
                            ex.Message, ValidationErrorType.MissingDependency, rule.Id, rule.Description));
                    }
                }
            }
        }

        /// <summary>
        /// DFS-based cycle detection for dependency chains.
        /// </summary>
        private static void ValidateDependencyChain(Rule rule, Dictionary<Guid, Rule> lookup, HashSet<Guid> visited, HashSet<Guid> recursionStack)
        {
            // Check for cycle first
            if (recursionStack.Contains(rule.Id))
            {
                throw new CircularReferenceException(rule.Id, $"Dependency chain on rule '{rule.Description}'");
            }

            // Already fully processed
            if (!visited.Add(rule.Id))
                return;

            recursionStack.Add(rule.Id);

            if (rule.DependsOnRuleId.HasValue)
            {
                var depId = rule.DependsOnRuleId.Value;
                if (!lookup.ContainsKey(depId))
                {
                    throw new RuleValidationException(
                        $"Rule '{rule.Description}' (Id: {rule.Id}) depends on rule {depId} which does not exist or is inactive.");
                }

                var depRule = lookup[depId];
                ValidateDependencyChain(depRule, lookup, visited, recursionStack);
            }

            recursionStack.Remove(rule.Id);
        }

        private static IEnumerable<Rule> AllRules(Rule[] rules) =>
            rules.SelectMany(r => AllRules(r.ChildList.Items).Prepend(r));

        // ==================== COMPILATION ====================

        /// <summary>
        /// Prepares all active rules, so that the next run can start right away. Calling this is optional:
        /// a run compiles what is new or changed. Call it to find mistakes early, or when rules need more
        /// than the defaults. The settings are kept for rules that are edited later, until the next call.
        /// </summary>
        /// <param name="parameter">Name and type of the parameter that every rule in this workflow uses.</param>
        /// <param name="additionalNamespaces">Extra namespaces for expression compilation.</param>
        /// <param name="referenceProvider">The assemblies rules can use. Rules are only recognized by a shared
        /// <paramref name="compiler"/> when this is the same instance.</param>
        /// <param name="ruleProvider">Build-time code to use instead of compiling. Rules it has no code for, or
        /// whose text has changed since the build, are compiled.</param>
        /// <param name="compiler">Compiler to use instead of the workflow's own. Share one between workflows, so
        /// that a rule they have in common is compiled once. The workflow never clears or unloads it.</param>
        /// <exception cref="RuleCompilationException">Thrown when an active rule does not compile. No rule runs
        /// until that is fixed. Rules that are switched off are not compiled.</exception>
        /// <exception cref="DuplicateRuleIdException">Thrown when two rules have the same id.</exception>
        /// <exception cref="CircularReferenceException">Thrown when rules depend on each other in a circle.</exception>
        public void Compile(
            RuleParameter parameter,
            string[]? additionalNamespaces = null,
            AssemblyReferenceProvider? referenceProvider = null,
            ICompiledRuleProvider? ruleProvider = null,
            ExpressionCompiler? compiler = null)
        {
            ArgumentNullException.ThrowIfNull(parameter);
            if (ruleProvider is null)
                AotCompatibility.ThrowIfAot(nameof(Compile));

            lock (_planLock)
            {
                _settings = new CompileSettings(Schema(parameter), additionalNamespaces, referenceProvider, ruleProvider, compiler);
                MarkChanged();
                _plan = CreatePlan(_settings);
            }
        }

        /// <summary>
        /// Uses pre-compiled delegates from a build-time, source-generated <see cref="ICompiledRuleProvider"/>.
        /// This is the Native AOT way to prepare a workflow: no reflection, no assembly loading.
        /// Where compiling is possible, rules without matching build-time code are compiled on the next run.
        /// </summary>
        /// <param name="provider">Supplies compiled bindings keyed by rule id.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="provider"/> is null.</exception>
        /// <exception cref="AotCompatibilityException">Thrown under Native AOT when an active rule has no
        /// build-time code, or its text has changed since the build.</exception>
        public void BindCompiled(ICompiledRuleProvider provider)
        {
            ArgumentNullException.ThrowIfNull(provider);

            lock (_planLock)
            {
                _settings = _settings with { Provider = provider };
                MarkChanged();
                _plan = CreatePlan(_settings);
            }
        }

        /// <summary>Called when something changed that affects how the rules run.</summary>
        internal void MarkChanged() => Interlocked.Increment(ref _revision);

        /// <summary>
        /// Returns the version to run, after compiling what is new or changed.
        /// </summary>
        private WorkflowPlan GetPlan(RuleParameter parameter)
        {
            if (_plan is { } plan && plan.Revision == Volatile.Read(ref _revision))
                return plan;

            ArgumentNullException.ThrowIfNull(parameter);
            lock (_planLock)
            {
                if (_plan is { } current && current.Revision == Volatile.Read(ref _revision))
                    return current;

                // Without a call to Compile, the first run that succeeds decides the parameter.
                var settings = _settings.Parameter is null ? _settings with { Parameter = Schema(parameter) } : _settings;
                _plan = CreatePlan(settings);
                _settings = settings;
                return _plan;
            }
        }

        // The previous version stays in place when this throws, but it no longer runs: it is out of date.
        private WorkflowPlan CreatePlan(CompileSettings settings)
        {
            // Read before the rules, so that a change made in the meantime leads to another new version.
            var revision = Volatile.Read(ref _revision);
            return WorkflowPlan.Create(_rules.Items, revision, settings, _plan,
                () => settings.Compiler ?? (_compiler ??= new ExpressionCompiler()));
        }

        // Does not hold on to the value of a run.
        private static RuleParameter Schema(RuleParameter parameter) => new(parameter.Name, parameter.Type);

        // ==================== PROFILING ====================

        internal bool TryAttachProfiler(Profiling.ProfilerSession session)
            => Interlocked.CompareExchange(ref _profiler, session, null) is null;

        internal void DetachProfiler(Profiling.ProfilerSession session)
            => Interlocked.CompareExchange(ref _profiler, null, session);

        // ==================== RUNNING ONE RULE ====================

        /// <summary>
        /// Runs one rule and its child rules. No other rules run, except the rule it depends on, which runs
        /// first; if that does not succeed, the requested rule is skipped as in a full run.
        /// Child rules can be run too, without checking their parent.
        /// </summary>
        /// <param name="ruleId">Id of a rule in this workflow, at any level.</param>
        /// <param name="parameter">Runtime parameter value passed to the rule.</param>
        /// <returns>The result of the requested rule. When the rule, a parent of it or the whole workflow is
        /// switched off, nothing runs and both Success and IsActive are false.</returns>
        /// <exception cref="RuleNotFoundException">Thrown when this workflow has no rule with that id.</exception>
        /// <exception cref="RuleCompilationException">Thrown when an active rule does not compile.</exception>
        public RuleResult Execute(Guid ruleId, RuleParameter parameter)
        {
            if (!IsActive)
                return CompiledRule.SkipInactive(FindRule(ruleId));

            var rule = FindRule(ruleId, parameter);
            if (!rule.IsActive)
                return rule.SkipInactive();

            var context = CreateContext(rule);
            foreach (var dependency in rule.RunFirst)
                dependency.Execute(context, parameter);
            return rule.Execute(context, parameter);
        }

        /// <summary>
        /// Runs one rule and its child rules asynchronously, properly awaiting async code.
        /// Otherwise the same as <see cref="Execute(Guid, RuleParameter)"/>.
        /// </summary>
        /// <param name="ruleId">Id of a rule in this workflow, at any level.</param>
        /// <param name="parameter">Runtime parameter value passed to the rule.</param>
        /// <param name="cancellationToken">Checked before each rule starts.</param>
        /// <returns>The result of the requested rule. When the rule, a parent of it or the whole workflow is
        /// switched off, nothing runs and both Success and IsActive are false.</returns>
        /// <exception cref="RuleNotFoundException">Thrown when this workflow has no rule with that id.</exception>
        /// <exception cref="RuleCompilationException">Thrown when an active rule does not compile.</exception>
        public async Task<RuleResult> ExecuteAsync(Guid ruleId, RuleParameter parameter, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsActive)
                return CompiledRule.SkipInactive(FindRule(ruleId));

            var rule = FindRule(ruleId, parameter);
            if (!rule.IsActive)
                return rule.SkipInactive();

            var context = CreateContext(rule);
            foreach (var dependency in rule.RunFirst)
            {
                await dependency.ExecuteAsync(context, parameter);
                cancellationToken.ThrowIfCancellationRequested();
            }
            return await rule.ExecuteAsync(context, parameter);
        }

        private CompiledRule FindRule(Guid ruleId, RuleParameter parameter)
            => GetPlan(parameter).TryGetRule(ruleId, out var rule) ? rule : throw new RuleNotFoundException(ruleId, Id, Description);

        // Looks without compiling, because nothing is going to run.
        private Rule FindRule(Guid ruleId)
            => AllRules(_rules.Items).FirstOrDefault(r => r.Id == ruleId) ?? throw new RuleNotFoundException(ruleId, Id, Description);

        /// <summary>A context is only needed to look at the result of another rule, or for profiling.</summary>
        private RuleContext? CreateContext(CompiledRule rule)
            => _profiler is { } profiler ? new RuleContext { Profiler = profiler }
                : rule.UsesDependencies ? new RuleContext()
                : null;

        // ==================== SYNCHRONOUS EXECUTION ====================

        /// <summary>
        /// Executes all active rules sequentially in dependency order, yielding a RuleResult for each.
        /// Does not short-circuit; every active rule yields a result, but a rule whose dependency
        /// did not succeed is skipped rather than evaluated.
        /// Rules with DependsOnRuleId execute after their dependencies.
        /// Use this when rules are simple and overhead of parallelism isn't worth it.
        /// </summary>
        /// <param name="parameters">Runtime parameter values passed to each rule.</param>
        /// <returns>Enumerable of results, one per evaluated rule.</returns>
        public IEnumerable<RuleResult> Execute(RuleParameter parameter)
        {
            if (!IsActive)
                yield break;

            var context = new RuleContext { Profiler = _profiler };
            foreach (var rule in GetPlan(parameter).Ordered)
            {
                yield return rule.Execute(context, parameter);
            }
        }

        /// <summary>
        /// Executes all active rules in parallel for maximum throughput.
        /// Rules with dependencies are executed in dependency order; independent rules run concurrently.
        /// Results are returned in rule order (sorted by priority, with dependencies before dependents).
        /// Child rules within a parent still execute sequentially (bottom-up dependency).
        /// Use this when rules are complex, numerous, or CPU-intensive.
        /// </summary>
        /// <param name="parameters">Runtime parameter values passed to each rule.</param>
        /// <returns>Array of results in rule order.</returns>
        public RuleResult[] ExecuteParallel(RuleParameter parameter)
        {
            if (!IsActive)
                return Array.Empty<RuleResult>();

            var plan = GetPlan(parameter);
            var context = new RuleContext { Profiler = _profiler };
            var results = new Dictionary<Guid, RuleResult>(plan.Ordered.Length);

            // Each step runs every rule whose dependency ran in an earlier step.
            foreach (var step in plan.Steps)
            {
                var stepResults = new RuleResult[step.Length];
                Parallel.For(0, step.Length, i =>
                {
                    stepResults[i] = step[i].Execute(context, parameter);
                });

                for (var i = 0; i < step.Length; i++)
                    results[step[i].Id] = stepResults[i];
            }

            // Return in execution order (topological + priority).
            return Array.ConvertAll(plan.Ordered, r => results[r.Id]);
        }

        // ==================== ASYNCHRONOUS EXECUTION ====================

        /// <summary>
        /// Executes all active rules asynchronously in dependency order, yielding a RuleResult for each.
        /// Supports cancellation to stop mid-stream.
        /// Rules with DependsOnRuleId execute after their dependencies.
        /// Properly awaits async expressions in rules.
        /// Use this when rules contain async I/O (database lookups, HTTP calls)
        /// or when consuming results via await foreach.
        /// </summary>
        /// <param name="parameters">Runtime parameter values passed to each rule.</param>
        /// <param name="cancellationToken">Token to cancel execution mid-stream.</param>
        /// <returns>Enumerable of async results, one per evaluated rule.</returns>
        public async IAsyncEnumerable<RuleResult> ExecuteAsync(
            RuleParameter parameter,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (!IsActive)
                yield break;

            var context = new RuleContext { Profiler = _profiler };
            foreach (var rule in GetPlan(parameter).Ordered)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return await rule.ExecuteAsync(context, parameter);
            }
        }

        /// <summary>
        /// Executes all active rules in parallel asynchronously for maximum throughput.
        /// Independent rules run concurrently; dependent rules execute after their dependencies.
        /// Results are returned in the order the rules were added.
        /// Supports cancellation to abort before all rules complete.
        /// Properly awaits async expressions in rules.
        /// Use this for maximum performance with async I/O-bound rules.
        /// </summary>
        /// <param name="parameters">Runtime parameter values.</param>
        /// <param name="cancellationToken">Token to cancel the parallel execution.</param>
        /// <returns>Array of results in rule order.</returns>
        public async Task<RuleResult[]> ExecuteParallelAsync(
            RuleParameter parameter,
            CancellationToken cancellationToken = default)
        {
            if (!IsActive)
                return Array.Empty<RuleResult>();

            var plan = GetPlan(parameter);
            var context = new RuleContext { Profiler = _profiler };
            var results = new Dictionary<Guid, RuleResult>(plan.Ordered.Length);

            // Each step runs every rule whose dependency ran in an earlier step.
            foreach (var step in plan.Steps)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var stepResults = await Task.WhenAll(step.Select(rule => rule.ExecuteAsync(context, parameter)));
                for (var i = 0; i < step.Length; i++)
                    results[step[i].Id] = stepResults[i];
            }

            // Return in the order the rules were added.
            return Array.ConvertAll(plan.Rules, r => results[r.Id]);
        }

        /// <summary>
        /// Executes rules in buffered chunks, yielding arrays of results.
        /// Rules with dependencies are executed in dependency order within each batch.
        /// Useful for processing large rule sets in batches rather than one at a time.
        /// Supports cancellation and respects priority ordering within each batch.
        /// </summary>
        /// <param name="parameters">Runtime parameter values.</param>
        /// <param name="bufferSize">Number of rules to evaluate per batch.</param>
        /// <param name="cancellationToken">Token to cancel the stream.</param>
        /// <returns>IAsyncEnumerable of result arrays, one chunk per yield.</returns>
        public async IAsyncEnumerable<RuleResult[]> ExecuteBufferedAsync(
            RuleParameter parameter,
            int bufferSize = 10,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (bufferSize < 1)
                throw new ArgumentOutOfRangeException(nameof(bufferSize), bufferSize, "Buffer size must be at least 1.");

            if (!IsActive)
                yield break;

            var context = new RuleContext { Profiler = _profiler };

            // Only rules whose dependency has already run are placed in a chunk, so a dependent rule never
            // runs at the same time as its dependency. What does not fit goes into a later chunk.
            var remaining = new List<CompiledRule>(GetPlan(parameter).Ordered);
            while (remaining.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var waiting = remaining.Select(r => r.Id).ToHashSet();
                var chunk = remaining
                    .Where(r => r.DependsOnRuleId is not { } id || !waiting.Contains(id))
                    .Take(bufferSize)
                    .ToArray();

                yield return await Task.WhenAll(chunk.Select(rule => rule.ExecuteAsync(context, parameter)));

                remaining.RemoveAll(r => Array.IndexOf(chunk, r) >= 0);
            }
        }
    }
}
