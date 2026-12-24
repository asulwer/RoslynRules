using RoslynRules.Exceptions;
using RoslynRules.Models;
using RoslynRules.Profiling;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace RoslynRules.Execution
{
    internal sealed partial class CompiledRule
    {
        // ==================== EXECUTION ====================

        /// <summary>
        /// Executes the rule bottom-up: children first, then Expression, then Action.
        /// </summary>
        /// <param name="context">Results of the rules that already ran. Null when no rule looks at them.</param>
        /// <param name="parameter">Runtime parameter value. A rule takes exactly one parameter.</param>
        /// <param name="cancellationToken">Stops the rule before its next step.</param>
        public RuleResult Execute(RuleContext? context, RuleParameter parameter, CancellationToken cancellationToken = default)
        {
            if (context?.Profiler is not { } profiler)
                return ExecuteAndRecord(context, parameter, null, cancellationToken);

            var invocation = profiler.Begin(Source);
            try
            {
                var result = ExecuteAndRecord(context, parameter, invocation, cancellationToken);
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
        private RuleResult ExecuteAndRecord(RuleContext? context, RuleParameter parameter, RuleInvocation? invocation, CancellationToken cancellationToken)
        {
            if (TrySkipForFailedDependency(context, out var skipped))
                return skipped;

            var start = Stopwatch.GetTimestamp();
            RuleResult result;
            Exception? exception = null;

            try
            {
                result = ExecuteCore(context, parameter, invocation, cancellationToken);
            }
            catch (RuleTimeoutException ex)
            {
                Record(Result(false, exception: ex), ex, Stopwatch.GetElapsedTime(start));
                throw;
            }
            catch (RulesException)
            {
                throw; // Re-throw setup/compilation errors
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw; // The caller stopped the run; that says nothing about the rule
            }
            catch (Exception ex)
            {
                exception = ex;
                result = Result(false, exception: ex);
            }

            Record(result, exception, Stopwatch.GetElapsedTime(start));

            // Store result in context for dependent rules
            context?.StoreResult(Id, result);

            return result;
        }

        private void Record(RuleResult result, Exception? exception, TimeSpan elapsed)
        {
            Source.RecordMetrics(elapsed.Ticks, failed: exception is not null || !result.Success);
            Source.Logger?.LogRuleExecuted(new RuleExecutedEvent
            {
                RuleId = Id,
                RuleDescription = result.RuleDescription,
                IsActive = true,
                Success = result.Success,
                ElapsedMilliseconds = elapsed.TotalMilliseconds,
                Exception = exception
            });
        }

        /// <summary>
        /// The result of a rule that was asked for by its id but is switched off. Nothing runs, so it did
        /// not succeed either.
        /// </summary>
        public RuleResult SkipInactive() => SkipInactive(Source);

        public static RuleResult SkipInactive(Rule rule)
        {
            var result = new RuleResult(false, rule.Id, rule.GetLocalizedDescription(), IsActive: false);
            rule.Logger?.LogRuleExecuted(new RuleExecutedEvent
            {
                RuleId = rule.Id,
                RuleDescription = result.RuleDescription,
                IsActive = false
            });
            return result;
        }

        private RuleResult Result(bool success, object? value = null, Exception? exception = null,
            IReadOnlyList<RuleResult>? childResults = null, Guid? skippedBy = null)
            => new(success, Id, Source.GetLocalizedDescription(), true, value, exception, childResults, skippedBy);

        /// <summary>
        /// Skips this rule when the rule it depends on did not succeed. That includes a child rule that did
        /// not run, because a rule before it with the same parent failed.
        /// The rule is not evaluated, so no lifecycle events fire and no metrics are recorded. The
        /// skipped result is stored in the context, which skips this rule's own dependents in turn.
        /// </summary>
        private bool TrySkipForFailedDependency(RuleContext? context, out RuleResult skipped)
        {
            skipped = default;
            if (context is null || Dependency is null || context.GetResult(Dependency.Id) is { Success: true })
                return false;

            skipped = Result(false, skippedBy: Dependency.Id);
            Source.Logger?.LogRuleSkippedByDependency(skipped);
            context.StoreResult(Id, skipped);
            return true;
        }

        /// <summary>
        /// Core execution logic without logging overhead.
        /// Enforces per-rule timeout if configured.
        /// Fires OnRuleExecuting and OnRuleExecuted lifecycle events, including when evaluation throws.
        /// Exceptions propagate naturally — caught by ExecuteAndRecord for logging.
        /// </summary>
        /// <param name="context">Optional context for accessing dependency results.</param>
        /// <param name="parameter">Runtime parameter value. A rule takes exactly one parameter.</param>
        /// <param name="invocation">The invocation being profiled, or null.</param>
        private RuleResult ExecuteCore(RuleContext? context, RuleParameter parameter, RuleInvocation? invocation, CancellationToken cancellationToken)
        {
            CheckCanRun(parameter);

            if (TryGetCached(context, parameter, invocation, out var cacheKey, out var cached))
                return cached;

            var start = Stopwatch.GetTimestamp();

            if (Source.RaiseExecuting(parameter) is { Cancel: true } cancelled)
                return CompleteCancelled(cancelled, start, invocation);

            RuleResult result;
            try
            {
                result = Timeout.HasValue
                    ? ExecuteWithTimeout(context, parameter, Timeout.Value)
                    : ExecuteCoreInternal(context, parameter, cancellationToken);
            }
            catch (Exception ex)
            {
                RaiseExecutedWithException(ex, start);
                throw;
            }

            CompleteEvaluated(result, cacheKey, start);
            return result;
        }

        /// <summary>
        /// Runs the rule on a worker thread and abandons it if the timeout elapses first.
        /// NOTE: This blocks a thread-pool thread. For production use with timeouts,
        /// prefer the async methods, which use cooperative cancellation without blocking.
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
                IgnoreErrors(workTask);
                throw new RuleTimeoutException(Id, timeout);
            }

            return workTask.GetAwaiter().GetResult();
        }

        /// <summary>Nobody waits for a rule that timed out, so its later errors must not be reported as unhandled.</summary>
        private static void IgnoreErrors(Task abandoned) => abandoned.ContinueWith(static t => _ = t.Exception,
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        /// <summary>
        /// Completes a rule skipped via <see cref="RuleExecutingEventArgs.Cancel"/>. The result is
        /// deliberately not cached: nothing was evaluated, so a later run must evaluate the rule.
        /// </summary>
        private RuleResult CompleteCancelled(RuleExecutingEventArgs executingArgs, long start, RuleInvocation? invocation)
        {
            if (invocation is not null)
                invocation.Outcome = RuleOutcome.Cancelled;

            var result = Result(true, exception: executingArgs.CancelReason != null
                ? new OperationCanceledException(executingArgs.CancelReason)
                : null);

            Source.RaiseExecuted(result, start);
            return result;
        }

        /// <summary>
        /// Fires OnRuleExecuted for an evaluated rule and caches the result if caching is enabled.
        /// </summary>
        private void CompleteEvaluated(RuleResult result, string? cacheKey, long start)
        {
            Source.RaiseExecuted(result, start);

            if (cacheKey is not null)
                Cache!.Set(cacheKey, result, CacheDuration!.Value);
        }

        /// <summary>
        /// Looks for a cached result. The key is null when this rule or value is not cached. It is made before
        /// the rule runs, because the action may change the value.
        /// </summary>
        private bool TryGetCached(RuleContext? context, RuleParameter parameter, RuleInvocation? invocation, out string? key, out RuleResult result)
        {
            result = default;
            key = Cache is null ? null : CacheKeyBuilder.Build(parameter);
            if (key is null)
                return false;

            // The result can depend on whether a child rule was skipped.
            foreach (var dependency in OutsideDependencies)
                key += context?.GetResult(dependency.Id) is { Success: true } ? '1' : '0';

            if (!Cache!.TryGet(key, out result))
                return false;

            // Other rules can depend on the child rules, which do not run now.
            if (context is not null)
                StoreResults(context, result.ChildResults);

            if (invocation is not null)
                invocation.Outcome = RuleOutcome.Cached;
            return true;
        }

        private static void StoreResults(RuleContext context, IReadOnlyList<RuleResult> results)
        {
            foreach (var result in results)
            {
                context.StoreResult(result.RuleId, result);
                StoreResults(context, result.ChildResults);
            }
        }

        /// <summary>
        /// Fires OnRuleExecuted for a rule whose evaluation threw, so every OnRuleExecuting
        /// is paired with an OnRuleExecuted.
        /// </summary>
        private void RaiseExecutedWithException(Exception exception, long start)
        {
            var result = Result(false, exception: exception);
            Source.RaiseExecuted(result, start, exception);
        }

        /// <summary>
        /// Checks that there is something to run and that the parameter is the one the rule was compiled for.
        /// </summary>
        /// <param name="parameter">Runtime parameter passed to Execute.</param>
        /// <exception cref="NotCompiledException">Thrown when the rule has nothing to run.</exception>
        /// <exception cref="RuleValidationException">Thrown when the parameter name or type does not match.</exception>
        private void CheckCanRun(RuleParameter parameter)
        {
            if (Expression is null && Action is null && !HasAnyChildren)
                throw new NotCompiledException(Id);

            // Nothing to check for a rule that only groups child rules.
            if (Parameter is not { } compiled)
                return;

            // Validate name matches compile-time name.
            if (!string.Equals(parameter.Name, compiled.Name, StringComparison.Ordinal))
            {
                throw new RuleValidationException(
                    $"Parameter name mismatch for rule '{Source.Description}' (Id: {Id}). " +
                    $"Expected parameter name '{compiled.Name}' (compiled), but received '{parameter.Name}'. " +
                    "All runs of a workflow use the same parameter; call Compile() to change it.");
            }

            // Validate type is assignable to compile-time type.
            if (!parameter.Type.IsAssignableTo(compiled.Type))
            {
                var valueTypeName = parameter.Value?.GetType()?.Name ?? "null";
                throw new RuleValidationException(
                    $"Parameter type mismatch for rule '{Source.Description}' (Id: {Id}), parameter '{parameter.Name}'. " +
                    $"Expected type '{compiled.Type.Name}' (compiled), but received '{parameter.Type.Name}'. " +
                    $"Value type '{valueTypeName}' is not assignable to '{compiled.Type.Name}'. " +
                    "All runs of a workflow use the same parameter; call Compile() to change it.");
            }
        }

        /// <summary>
        /// Evaluates children, Expression and Action. Events, caching and timeout are handled by
        /// ExecuteCore, so a worker abandoned after a timeout cannot raise this rule's events or cache its result.
        /// </summary>
        private RuleResult ExecuteCoreInternal(RuleContext? context, RuleParameter parameter, CancellationToken cancellationToken)
        {
            // A rule takes exactly one parameter; pass its value straight to the delegate.
            // Only materialized when there is a delegate to invoke — a parent rule with only
            // child rules has no compiled delegate.
            object? paramValue = null;
            if (Expression != null || Action != null)
                paramValue = parameter.Value;

            // Bottom-up: evaluate all active children first
            var childResults = Children.Length > 0 ? new List<RuleResult>(Children.Length) : null;
            foreach (var child in Children)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var childResult = child.Execute(context, parameter, cancellationToken);
                childResults!.Add(childResult);
                if (!childResult.Success)
                    return Result(false, childResults: childResults);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Evaluate compiled Expression if present
            if (Expression != null)
            {
                var exprResult = Expression.Invoke(paramValue);
                if (!(bool)exprResult!)
                    return Result(false, childResults: childResults);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Execute compiled Action if present
            if (Action != null)
            {
                var actionResult = Action.Invoke(paramValue);
                return Result(true, actionResult, childResults: childResults);
            }

            return Result(true, childResults: childResults);
        }

        // ==================== ASYNC EXECUTION ====================

        /// <summary>
        /// Executes the rule asynchronously. Children are executed one after the other, and async code in
        /// them, the Expression and the Action is properly awaited.
        /// </summary>
        /// <param name="context">Results of the rules that already ran. Null when no rule looks at them.</param>
        /// <param name="parameter">Runtime parameter value. A rule takes exactly one parameter.</param>
        /// <param name="cancellationToken">Stops the rule before its next step.</param>
        public Task<RuleResult> ExecuteAsync(RuleContext? context, RuleParameter parameter, CancellationToken cancellationToken = default)
            => context?.Profiler is { } profiler
                ? ExecuteProfiledAsync(profiler, context, parameter, cancellationToken)
                : ExecuteAndRecordAsync(context, parameter, null, cancellationToken);

        private async Task<RuleResult> ExecuteProfiledAsync(ProfilerSession profiler, RuleContext context, RuleParameter parameter, CancellationToken cancellationToken)
        {
            var invocation = profiler.Begin(Source);
            try
            {
                var result = await ExecuteAndRecordAsync(context, parameter, invocation, cancellationToken).ConfigureAwait(false);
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
        private async Task<RuleResult> ExecuteAndRecordAsync(RuleContext? context, RuleParameter parameter, RuleInvocation? invocation, CancellationToken cancellationToken)
        {
            if (TrySkipForFailedDependency(context, out var skipped))
                return skipped;

            var start = Stopwatch.GetTimestamp();
            RuleResult result;
            Exception? exception = null;

            try
            {
                result = await ExecuteCoreAsync(context, parameter, invocation, cancellationToken).ConfigureAwait(false);
            }
            catch (RuleTimeoutException ex)
            {
                Record(Result(false, exception: ex), ex, Stopwatch.GetElapsedTime(start));
                throw;
            }
            catch (RulesException)
            {
                throw; // Re-throw setup/compilation errors
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw; // The caller stopped the run; that says nothing about the rule
            }
            catch (Exception ex)
            {
                exception = ex;
                result = Result(false, exception: ex);
            }

            Record(result, exception, Stopwatch.GetElapsedTime(start));

            // Store result in context for dependent rules
            context?.StoreResult(Id, result);

            return result;
        }

        /// <summary>
        /// Core async execution logic without logging overhead.
        /// Enforces per-rule timeout if configured.
        /// Fires OnRuleExecuting and OnRuleExecuted lifecycle events, including when evaluation throws.
        /// Exceptions propagate naturally — caught by ExecuteAndRecordAsync for logging.
        /// </summary>
        /// <param name="context">Optional context for accessing dependency results.</param>
        /// <param name="parameter">Runtime parameter value. A rule takes exactly one parameter.</param>
        /// <param name="invocation">The invocation being profiled, or null.</param>
        private async Task<RuleResult> ExecuteCoreAsync(RuleContext? context, RuleParameter parameter, RuleInvocation? invocation, CancellationToken cancellationToken)
        {
            CheckCanRun(parameter);

            if (TryGetCached(context, parameter, invocation, out var cacheKey, out var cached))
                return cached;

            var start = Stopwatch.GetTimestamp();

            if (Source.RaiseExecuting(parameter) is { Cancel: true } cancelled)
                return CompleteCancelled(cancelled, start, invocation);

            RuleResult result;
            try
            {
                result = Timeout.HasValue
                    ? await ExecuteWithTimeoutAsync(context, parameter, Timeout.Value, cancellationToken).ConfigureAwait(false)
                    : await ExecuteCoreAsyncInternal(context, parameter, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                RaiseExecutedWithException(ex, start);
                throw;
            }

            CompleteEvaluated(result, cacheKey, start);
            return result;
        }

        /// <summary>
        /// Runs the rule on a worker thread and abandons it if the timeout elapses first. Code without await
        /// would otherwise keep the caller busy until it is done, however long that takes.
        /// </summary>
        private async Task<RuleResult> ExecuteWithTimeoutAsync(RuleContext? context, RuleParameter parameter, TimeSpan timeout, CancellationToken cancellationToken)
        {
            using var stopRule = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using var stopTimer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            // The rule starts the timer itself, so that waiting for a free thread does not count.
            var started = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
            var workTask = Task.Run(async () =>
            {
                var start = Stopwatch.GetTimestamp();
                started.SetResult(Task.Delay(timeout, stopTimer.Token));
                var result = await ExecuteCoreAsyncInternal(context, parameter, stopRule.Token).ConfigureAwait(false);
                return (Result: result, Elapsed: Stopwatch.GetElapsedTime(start));
            }, CancellationToken.None);

            var timer = await started.Task.ConfigureAwait(false);
            if (await Task.WhenAny(workTask, timer).ConfigureAwait(false) != workTask)
            {
                stopRule.Cancel(); // before its next child rule, expression or action
                IgnoreErrors(workTask);
                cancellationToken.ThrowIfCancellationRequested(); // this stops the timer too
                throw new RuleTimeoutException(Id, timeout);
            }

            stopTimer.Cancel();
            var (result, elapsed) = await workTask.ConfigureAwait(false);

            // The timer needs a free thread. When all are busy, the rule can finish before the timer is noticed.
            return elapsed > timeout ? throw new RuleTimeoutException(Id, timeout) : result;
        }

        /// <summary>
        /// Core async execution logic without timeout or logging.
        /// </summary>
        private async Task<RuleResult> ExecuteCoreAsyncInternal(RuleContext? context, RuleParameter parameter, CancellationToken cancellationToken)
        {
            // A rule takes exactly one parameter; pass its value straight to the delegate.
            // Only materialized when there is a delegate to invoke — a parent rule with only
            // child rules has no compiled delegate.
            object? paramValue = null;
            if (Expression != null || Action != null)
                paramValue = parameter.Value;

            // Bottom-up: evaluate all active children first (async)
            var childResults = Children.Length > 0 ? new List<RuleResult>(Children.Length) : null;
            foreach (var child in Children)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var childResult = await child.ExecuteAsync(context, parameter, cancellationToken).ConfigureAwait(false);
                childResults!.Add(childResult);
                if (!childResult.Success)
                    return Result(false, childResults: childResults);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Evaluate compiled Expression if present
            if (Expression != null)
            {
                var exprResult = Expression is CompiledAsyncDelegate asyncExpression
                    ? await asyncExpression.InvokeAsync(paramValue).ConfigureAwait(false)
                    : Expression.Invoke(paramValue);

                if (!(bool)exprResult!)
                    return Result(false, childResults: childResults);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Execute compiled Action if present
            if (Action != null)
            {
                var actionResult = Action is CompiledAsyncDelegate asyncAction
                    ? await asyncAction.InvokeAsync(paramValue).ConfigureAwait(false)
                    : Action.Invoke(paramValue);
                return Result(true, actionResult, childResults: childResults);
            }

            return Result(true, childResults: childResults);
        }
    }
}
