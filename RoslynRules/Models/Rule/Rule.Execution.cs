using RoslynRules.Exceptions;
using RoslynRules.Execution;
using RoslynRules.Profiling;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace RoslynRules.Models
{
    public sealed partial class Rule
    {
        // ==================== EXECUTION ====================

        /// <summary>
        /// Executes the rule bottom-up: children first, then Expression, then Action.
        /// Returns a RuleResult indicating success or failure.
        /// For async expressions, use ExecuteAsync.
        /// Fires logging events if Logger is set.
        /// </summary>
        /// <param name="parameter">Runtime parameter value. A rule takes exactly one parameter.</param>
        /// <returns>Result of the rule evaluation.</returns>
        public RuleResult Execute(RuleParameter parameter)
            => ExecuteWithContext(null, parameter);

        /// <summary>
        /// Executes the rule with access to dependency results via a RuleContext.
        /// The context provides access to the outputs of rules this rule depends on.
        /// </summary>
        /// <param name="context">Context containing results of previously executed rules.</param>
        /// <param name="parameter">Runtime parameter value. A rule takes exactly one parameter.</param>
        /// <returns>Result of the rule evaluation.</returns>
        public RuleResult ExecuteWithContext(RuleContext? context, RuleParameter parameter)
        {
            if (context?.Profiler is not { } profiler)
                return ExecuteAndRecord(context, parameter, null);

            var invocation = profiler.Begin(this);
            try
            {
                var result = ExecuteAndRecord(context, parameter, invocation);
                invocation.Complete(result);
                return result;
            }
            catch (Exception ex)
            {
                invocation.Complete(ex);
                throw;
            }
            finally
            {
                profiler.End(invocation);
            }
        }

        /// <summary>
        /// Executes the rule, records metrics, logs, and stores the result in the context.
        /// </summary>
        private RuleResult ExecuteAndRecord(RuleContext? context, RuleParameter parameter, RuleInvocation? invocation)
        {
            if (TrySkipForFailedDependency(context, out var skipped))
                return skipped;

            var sw = Stopwatch.StartNew();
            RuleResult result;
            Exception? exception = null;

            try
            {
                result = ExecuteCore(context, parameter, invocation);
            }
            catch (RulesException)
            {
                throw; // Re-throw setup/compilation errors
            }
            catch (Exception ex)
            {
                exception = ex;
                result = new RuleResult(false, Id, GetLocalizedDescription(), IsActive, Exception: ex);
            }

            sw.Stop();

            // Record metrics
            var failed = exception != null || !result.Success;
            _metrics.Record(sw.Elapsed.Ticks, failed);

            LogExecuted(new RuleExecutedEvent
            {
                RuleId = Id,
                RuleDescription = GetLocalizedDescription(),
                IsActive = IsActive,
                Success = result.Success,
                ElapsedMilliseconds = sw.Elapsed.TotalMilliseconds,
                Exception = exception
            });

            // Store result in context for dependent rules
            context?.StoreResult(Id, result);

            return result;
        }

        /// <summary>
        /// Skips this rule when the rule it depends on ran in the same context and did not succeed.
        /// The rule is not evaluated, so no lifecycle events fire and no metrics are recorded. The
        /// skipped result is stored in the context, which skips this rule's own dependents in turn.
        /// </summary>
        private bool TrySkipForFailedDependency(RuleContext? context, out RuleResult skipped)
        {
            skipped = default;
            if (!IsActive || context is null || DependsOnRuleId is not { } dependencyId ||
                context.GetResult(dependencyId) is not { Success: false })
                return false;

            skipped = new RuleResult(false, Id, GetLocalizedDescription(), IsActive, SkippedByRuleId: dependencyId);
            Logger?.LogRuleSkippedByDependency(skipped);
            context.StoreResult(Id, skipped);
            return true;
        }

        /// <summary>
        /// Core execution logic without logging overhead.
        /// Enforces per-rule timeout if configured.
        /// Fires OnRuleExecuting and OnRuleExecuted lifecycle events, including when evaluation throws.
        /// Exceptions propagate naturally — caught by ExecuteWithContext for logging.
        /// </summary>
        /// <param name="context">Optional context for accessing dependency results.</param>
        /// <param name="parameter">Runtime parameter value. A rule takes exactly one parameter.</param>
        /// <param name="invocation">The invocation being profiled, or null.</param>
        private RuleResult ExecuteCore(RuleContext? context, RuleParameter parameter, RuleInvocation? invocation)
        {
            if (!IsActive)
                return new RuleResult(true, Id, GetLocalizedDescription(), IsActive);

            if (_compiledExpression == null && _compiledAction == null && !ChildRules.Any())
                throw new NotCompiledException(Id);

            // Validate execute-time parameter matches compile-time schema.
            ValidateExecutionParameters(parameter);

            // Check cache first
            if (CacheDuration.HasValue)
            {
                var cacheKey = Execution.CacheKeyBuilder.Build(Id, parameter);
                if (_resultCache.TryGet(cacheKey, out var cachedResult))
                {
                    if (invocation is not null)
                        invocation.Outcome = RuleOutcome.Cached;
                    return cachedResult;
                }
            }

            var sw = Stopwatch.StartNew();

            // Fire OnRuleExecuting event
            var executingArgs = new RuleExecutingEventArgs(this, parameter);
            OnRuleExecuting?.Invoke(this, executingArgs);
            if (executingArgs.Cancel)
                return CompleteCancelled(executingArgs, sw, invocation);

            RuleResult result;
            try
            {
                result = Timeout.HasValue
                    ? ExecuteWithTimeout(context, parameter, Timeout.Value)
                    : ExecuteCoreInternal(context, parameter);
            }
            catch (Exception ex)
            {
                RaiseExecutedWithException(ex, sw);
                throw;
            }

            CompleteEvaluated(result, parameter, sw);
            return result;
        }

        /// <summary>
        /// Runs the rule on a worker thread and abandons it if the timeout elapses first.
        /// NOTE: This blocks a thread-pool thread. For production use with timeouts,
        /// prefer ExecuteAsync() which uses cooperative cancellation without blocking.
        /// </summary>
        private RuleResult ExecuteWithTimeout(RuleContext? context, RuleParameter parameter, TimeSpan timeout)
        {
            using var cts = new CancellationTokenSource();
            var workTask = Task.Run(() => ExecuteCoreInternal(context, parameter, cts.Token), cts.Token);

            // Wait on this thread. A timer would need a free thread-pool thread to report the timeout,
            // so with a busy pool it would fire late, or after the rule had already finished.
            if (Task.WaitAny(new Task[] { workTask }, timeout) < 0)
            {
                cts.Cancel(); // Signal cancellation to the work task
                throw new RuleTimeoutException(Id, timeout);
            }

            return workTask.GetAwaiter().GetResult();
        }

        /// <summary>
        /// Completes a rule skipped via <see cref="RuleExecutingEventArgs.Cancel"/>. The result is
        /// deliberately not cached: nothing was evaluated, so a later run must evaluate the rule.
        /// </summary>
        private RuleResult CompleteCancelled(RuleExecutingEventArgs executingArgs, Stopwatch sw, RuleInvocation? invocation)
        {
            if (invocation is not null)
                invocation.Outcome = RuleOutcome.Cancelled;

            var result = new RuleResult(true, Id, GetLocalizedDescription(), IsActive, Value: null,
                ChildResults: new List<RuleResult>(),
                Exception: executingArgs.CancelReason != null
                    ? new OperationCanceledException(executingArgs.CancelReason)
                    : null);

            sw.Stop();
            OnRuleExecuted?.Invoke(this, new RuleExecutedEventArgs(this, result, sw.Elapsed));
            return result;
        }

        /// <summary>
        /// Fires OnRuleExecuted for an evaluated rule and caches the result if caching is enabled.
        /// </summary>
        private void CompleteEvaluated(RuleResult result, RuleParameter parameter, Stopwatch sw)
        {
            sw.Stop();
            OnRuleExecuted?.Invoke(this, new RuleExecutedEventArgs(this, result, sw.Elapsed));

            if (CacheDuration.HasValue)
            {
                var cacheKey = Execution.CacheKeyBuilder.Build(Id, parameter);
                _resultCache.Set(cacheKey, result, CacheDuration.Value);
            }
        }

        /// <summary>
        /// Fires OnRuleExecuted for a rule whose evaluation threw, so every OnRuleExecuting
        /// is paired with an OnRuleExecuted.
        /// </summary>
        private void RaiseExecutedWithException(Exception exception, Stopwatch sw)
        {
            sw.Stop();
            var result = new RuleResult(false, Id, GetLocalizedDescription(), IsActive, Exception: exception);
            OnRuleExecuted?.Invoke(this, new RuleExecutedEventArgs(this, result, sw.Elapsed, exception));
        }

        /// <summary>
        /// Validates that execution-time parameters match the compile-time schema.
        /// Checks parameter count, name match, and type compatibility.
        /// </summary>
        /// <param name="parameter">Runtime parameter passed to Execute.</param>
        /// <exception cref="RuleValidationException">Thrown when the parameter name or type does not match the compile-time schema.</exception>
        private void ValidateExecutionParameters(RuleParameter parameter)
        {
            // Skip validation if this rule has no compiled delegate (e.g., only child rules).
            if (_compiledParameter is null)
                return;

            var compiled = _compiledParameter;

            // Validate name matches compile-time name.
            if (!string.Equals(parameter.Name, compiled.Name, StringComparison.Ordinal))
            {
                throw new RuleValidationException(
                    $"Parameter name mismatch for rule '{Description}' (Id: {Id}). " +
                    $"Expected parameter name '{compiled.Name}' (compiled), but received '{parameter.Name}'. " +
                    "Ensure Execute() uses the same parameter name as Compile().");
            }

            // Validate type is assignable to compile-time type.
            if (!parameter.Type.IsAssignableTo(compiled.Type))
            {
                var valueTypeName = parameter.Value?.GetType()?.Name ?? "null";
                throw new RuleValidationException(
                    $"Parameter type mismatch for rule '{Description}' (Id: {Id}), parameter '{parameter.Name}'. " +
                    $"Expected type '{compiled.Type.Name}' (compiled), but received '{parameter.Type.Name}'. " +
                    $"Value type '{valueTypeName}' is not assignable to '{compiled.Type.Name}'.");
            }
        }

        /// <summary>
        /// Evaluates children, Expression and Action. Events, caching and timeout are handled by
        /// ExecuteCore, so a worker abandoned after a timeout cannot raise this rule's events or cache its result.
        /// </summary>
        private RuleResult ExecuteCoreInternal(RuleContext? context, RuleParameter parameter, CancellationToken cancellationToken = default)
        {
            // A rule takes exactly one parameter; pass its value straight to the delegate.
            // Only materialized when there is a delegate to invoke — a parent rule with only
            // child rules has no compiled delegate.
            object? paramValue = null;
            if (_compiledExpression != null || _compiledAction != null)
                paramValue = parameter.Value;

            // Bottom-up: evaluate all active children first
            var childResults = new List<RuleResult>();
            foreach (var child in ChildRules.Where(r => r.IsActive))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var childResult = child.ExecuteWithContext(context, parameter);
                childResults.Add(childResult);
                if (!childResult.Success)
                    return new RuleResult(false, Id, GetLocalizedDescription(), IsActive, ChildResults: childResults);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Evaluate compiled Expression if present
            if (_compiledExpression != null)
            {
                var exprResult = _compiledExpression.Invoke(paramValue);
                if (!(bool)exprResult!)
                    return new RuleResult(false, Id, GetLocalizedDescription(), IsActive, ChildResults: childResults);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Execute compiled Action if present
            if (_compiledAction != null)
            {
                var actionResult = _compiledAction.Invoke(paramValue);
                return new RuleResult(true, Id, GetLocalizedDescription(), IsActive, actionResult, ChildResults: childResults);
            }

            return new RuleResult(true, Id, GetLocalizedDescription(), IsActive, ChildResults: childResults);
        }

        // ==================== ASYNC EXECUTION ====================

        /// <summary>
        /// Executes the rule asynchronously. Supports async expressions containing await.
        /// Children are executed sequentially (bottom-up dependency), but their internal
        /// async operations are properly awaited.
        /// Fires logging events if Logger is set.
        /// </summary>
        /// <param name="parameter">Runtime parameter value. A rule takes exactly one parameter.</param>
        /// <returns>Task containing the rule evaluation result.</returns>
        public Task<RuleResult> ExecuteAsync(RuleParameter parameter)
            => ExecuteWithContextAsync(null, parameter);

        /// <summary>
        /// Executes the rule asynchronously with access to dependency results via a RuleContext.
        /// The context provides access to the outputs of rules this rule depends on.
        /// </summary>
        /// <param name="context">Context containing results of previously executed rules.</param>
        /// <param name="parameter">Runtime parameter value. A rule takes exactly one parameter.</param>
        /// <returns>Task containing the rule evaluation result.</returns>
        public Task<RuleResult> ExecuteWithContextAsync(RuleContext? context, RuleParameter parameter)
            => context?.Profiler is { } profiler
                ? ExecuteProfiledAsync(profiler, context, parameter)
                : ExecuteAndRecordAsync(context, parameter, null);

        private async Task<RuleResult> ExecuteProfiledAsync(ProfilerSession profiler, RuleContext context, RuleParameter parameter)
        {
            var invocation = profiler.Begin(this);
            try
            {
                var result = await ExecuteAndRecordAsync(context, parameter, invocation);
                invocation.Complete(result);
                return result;
            }
            catch (Exception ex)
            {
                invocation.Complete(ex);
                throw;
            }
            finally
            {
                profiler.End(invocation);
            }
        }

        /// <summary>
        /// Executes the rule asynchronously, records metrics, logs, and stores the result in the context.
        /// </summary>
        private async Task<RuleResult> ExecuteAndRecordAsync(RuleContext? context, RuleParameter parameter, RuleInvocation? invocation)
        {
            if (TrySkipForFailedDependency(context, out var skipped))
                return skipped;

            var sw = Stopwatch.StartNew();
            RuleResult result;
            Exception? exception = null;

            try
            {
                result = await ExecuteCoreAsync(context, parameter, invocation);
            }
            catch (RulesException)
            {
                throw; // Re-throw setup/compilation errors
            }
            catch (Exception ex)
            {
                exception = ex;
                result = new RuleResult(false, Id, GetLocalizedDescription(), IsActive, Exception: ex);
            }

            sw.Stop();

            // Record metrics
            var failed = exception != null || !result.Success;
            _metrics.Record(sw.Elapsed.Ticks, failed);

            LogExecuted(new RuleExecutedEvent
            {
                RuleId = Id,
                RuleDescription = GetLocalizedDescription(),
                IsActive = IsActive,
                Success = result.Success,
                ElapsedMilliseconds = sw.Elapsed.TotalMilliseconds,
                Exception = exception
            });

            // Store result in context for dependent rules
            context?.StoreResult(Id, result);

            return result;
        }

        /// <summary>
        /// Core async execution logic without logging overhead.
        /// Enforces per-rule timeout if configured.
        /// Fires OnRuleExecuting and OnRuleExecuted lifecycle events, including when evaluation throws.
        /// Exceptions propagate naturally — caught by ExecuteWithContextAsync for logging.
        /// </summary>
        /// <param name="context">Optional context for accessing dependency results.</param>
        /// <param name="parameter">Runtime parameter value. A rule takes exactly one parameter.</param>
        /// <param name="invocation">The invocation being profiled, or null.</param>
        private async Task<RuleResult> ExecuteCoreAsync(RuleContext? context, RuleParameter parameter, RuleInvocation? invocation)
        {
            if (!IsActive)
                return new RuleResult(true, Id, GetLocalizedDescription(), IsActive);

            if (_compiledExpression == null && _compiledAction == null && !ChildRules.Any())
                throw new NotCompiledException(Id);

            // Check cache first
            if (CacheDuration.HasValue)
            {
                var cacheKey = Execution.CacheKeyBuilder.Build(Id, parameter);
                if (_resultCache.TryGet(cacheKey, out var cachedResult))
                {
                    if (invocation is not null)
                        invocation.Outcome = RuleOutcome.Cached;
                    return cachedResult;
                }
            }

            var sw = Stopwatch.StartNew();

            // Fire OnRuleExecuting event
            var executingArgs = new RuleExecutingEventArgs(this, parameter);
            OnRuleExecuting?.Invoke(this, executingArgs);
            if (executingArgs.Cancel)
                return CompleteCancelled(executingArgs, sw, invocation);

            RuleResult result;
            try
            {
                if (Timeout.HasValue)
                {
                    // If timeout is configured, wrap execution in a timed task
                    using var cts = new CancellationTokenSource((int)Timeout.Value.TotalMilliseconds);
                    var task = ExecuteCoreAsyncInternal(context, parameter, cts.Token);
                    var completed = await Task.WhenAny(task, Task.Delay(Timeout.Value, cts.Token));
                    if (completed != task)
                        throw new RuleTimeoutException(Id, Timeout.Value);
                    result = await task;
                }
                else
                {
                    result = await ExecuteCoreAsyncInternal(context, parameter, CancellationToken.None);
                }
            }
            catch (Exception ex)
            {
                RaiseExecutedWithException(ex, sw);
                throw;
            }

            CompleteEvaluated(result, parameter, sw);
            return result;
        }

        /// <summary>
        /// Core async execution logic without timeout or logging.
        /// </summary>
        private async Task<RuleResult> ExecuteCoreAsyncInternal(RuleContext? context, RuleParameter parameter, CancellationToken cancellationToken)
        {
            if (!IsActive)
                return new RuleResult(true, Id, GetLocalizedDescription(), IsActive);

            if (_compiledExpression == null && _compiledAction == null && !ChildRules.Any())
                throw new NotCompiledException(Id);

            // Validate execute-time parameter matches compile-time schema.
            ValidateExecutionParameters(parameter);

            // A rule takes exactly one parameter; pass its value straight to the delegate.
            // Only materialized when there is a delegate to invoke — a parent rule with only
            // child rules has no compiled delegate.
            object? paramValue = null;
            if (_compiledExpression != null || _compiledAction != null)
                paramValue = parameter.Value;

            // Bottom-up: evaluate all active children first (async)
            var childResults = new List<RuleResult>();
            foreach (var child in ChildRules.Where(r => r.IsActive))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var childResult = await child.ExecuteWithContextAsync(context, parameter);
                childResults.Add(childResult);
                if (!childResult.Success)
                return new RuleResult(false, Id, GetLocalizedDescription(), IsActive, ChildResults: childResults);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Evaluate compiled Expression if present
            if (_compiledExpression != null)
            {
                var exprResult = _compiledExpression is CompiledAsyncDelegate asyncExpression
                    ? await asyncExpression.InvokeAsync(paramValue)
                    : _compiledExpression.Invoke(paramValue);

                if (!(bool)exprResult!)
                return new RuleResult(false, Id, GetLocalizedDescription(), IsActive, ChildResults: childResults);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Execute compiled Action if present
            if (_compiledAction != null)
            {
                var actionResult = _compiledAction is CompiledAsyncDelegate asyncAction
                    ? await asyncAction.InvokeAsync(paramValue)
                    : _compiledAction.Invoke(paramValue);
                return new RuleResult(true, Id, GetLocalizedDescription(), IsActive, actionResult, ChildResults: childResults);
            }

                return new RuleResult(true, Id, GetLocalizedDescription(), IsActive, ChildResults: childResults);
        }
    }
}
