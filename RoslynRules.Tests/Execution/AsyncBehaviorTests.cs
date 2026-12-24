using FluentAssertions;
using Microsoft.Extensions.Logging;
using RoslynRules.Compiler;
using RoslynRules.Exceptions;
using RoslynRules.Models;
using RoslynRules.Testing;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Workflow = global::RoslynRules.Models.Workflow;

namespace RoslynRules.Tests.Execution
{
    /// <summary>Async code in rules, cancellation, timeouts and the calling thread.</summary>
    public class AsyncBehaviorTests
    {
        private static readonly RuleParameter X = new("x", typeof(int), 5);

        private static Workflow Create(params Rule[] rules) => new() { Rules = rules.ToList() };

        // ==================== WHERE AWAIT IS ====================

        [Theory]
        [InlineData("await Task.FromResult(x) > 3")]
        [InlineData("(await Task.FromResult(x)) > 3")]
        [InlineData("x > 0 && await Task.FromResult(true)")]
        [InlineData("await Task.FromResult(x > 0) && !await Task.FromResult(x < 0)")]
        [InlineData("new[] { await Task.FromResult(x) }.Any(n => n == 5)")]
        [InlineData("await\nTask.FromResult(true)")]
        [InlineData("Task.Run(async () => { await Task.Yield(); return x > 3; })")] // awaited as a whole
        [InlineData("await Task.Run(async () => { await Task.Yield(); return x > 3; })")]
        public async Task Await_CanBeAnywhereInAnExpression(string expression)
        {
            var rule = new Rule { Expression = expression };
            var workflow = Create(rule);
            workflow.Compile(X, ["System.Threading.Tasks"]);
            rule.ValidateSemantics(TestCompiler.Instance, X, ["System.Threading.Tasks"]);

            (await workflow.ExecuteAsync(rule.Id, X, TestContext.Current.CancellationToken)).Should().Match<RuleResult>(r => r.Success && r.Exception == null);
            workflow.Execute(rule.Id, X).Success.Should().BeTrue();
        }

        public sealed class Box { public int Value { get; set; } }

        [Theory]
        [InlineData("await System.Threading.Tasks.Task.Yield(); box.Value = 7")]
        [InlineData("box.Value = await System.Threading.Tasks.Task.FromResult(7)")]
        public async Task ValidateSemantics_AcceptsActionsWithAwait(string action)
        {
            var box = new Box();
            var parameter = new RuleParameter("box", typeof(Box), box);
            var rule = new Rule { Action = action };

            rule.ValidateSemantics(TestCompiler.Instance, parameter);
            (await rule.RunInWorkflowAsync(parameter)).Success.Should().BeTrue();

            box.Value.Should().Be(7);
            new Rule { Action = "await box.Nope()" }.Invoking(r => r.ValidateSemantics(TestCompiler.Instance, parameter))
                .Should().Throw<RuleCompilationException>();
        }

        // ==================== TIMEOUTS IN METRICS AND LOGS ====================

        private sealed class ListLogger : ILogger
        {
            public ConcurrentQueue<(LogLevel Level, Exception? Exception)> Entries { get; } = new();
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => Entries.Enqueue((logLevel, exception));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Timeout_IsCountedAndLogged(bool isAsync)
        {
            var logger = new ListLogger();
            var rule = new Rule { Expression = "true", Action = "System.Threading.Thread.Sleep(300)", Timeout = TimeSpan.FromMilliseconds(20), Logger = logger };

            var run = () => isAsync ? rule.RunInWorkflowAsync(X) : Task.FromResult(rule.RunInWorkflow(X));
            await run.Should().ThrowAsync<RuleTimeoutException>();

            rule.Metrics.EvalCount.Should().Be(1);
            rule.Metrics.FailureCount.Should().Be(1);
            logger.Entries.Should().ContainSingle().Which.Should().Match<(LogLevel Level, Exception? Exception)>(
                e => e.Level == LogLevel.Error && e.Exception is RuleTimeoutException);
        }

        // ==================== PARALLEL METHODS ====================

        [Fact]
        public async Task AllMethods_ReturnTheSameOrder()
        {
            var last = new Rule { Description = "Last", Expression = "true", Priority = 1 };
            var first = new Rule { Description = "First", Expression = "true", Priority = 9 };
            var dependent = new Rule { Description = "Dependent", Expression = "true", Priority = 99, DependsOnRuleId = first.Id };
            var workflow = Create(last, dependent, first);
            var expected = new[] { "First", "Dependent", "Last" };

            workflow.Execute(X).Select(r => r.RuleDescription).Should().Equal(expected);
            workflow.ExecuteParallel(X).Select(r => r.RuleDescription).Should().Equal(expected);
            (await workflow.ExecuteParallelAsync(X, TestContext.Current.CancellationToken)).Select(r => r.RuleDescription).Should().Equal(expected);
        }

        [Fact]
        public async Task AllMethods_ThrowTheSameError()
        {
            var workflow = Create(new Rule { Expression = "true" }, new Rule { Action = "System.Threading.Thread.Sleep(300)", Timeout = TimeSpan.FromMilliseconds(20) });

            workflow.Invoking(w => w.Execute(X).ToList()).Should().Throw<RuleTimeoutException>();
            workflow.Invoking(w => w.ExecuteParallel(X)).Should().Throw<RuleTimeoutException>("not an AggregateException around it");
            await workflow.Awaiting(w => w.ExecuteParallelAsync(X)).Should().ThrowAsync<RuleTimeoutException>();
        }

        public static bool IsPositive(int x) => x > 0;
        public static Task<bool> IsPositiveAsync(int x) => Task.FromResult(x > 0);

        [Theory]
        [InlineData("RoslynRules.Tests.Execution.AsyncBehaviorTests.IsPositiveAsync(await Task.FromResult(x))")] // still a task
        [InlineData("RoslynRules.Tests.Execution.AsyncBehaviorTests.IsPositive(await Task.FromResult(x))")]
        [InlineData("x < await Task.FromResult(9)")] // not the start of a generic type
        [InlineData("x.CompareTo(1) < await Task.FromResult(9) && x > await Task.FromResult(1)")]
        [InlineData("new List<Func<Task<int>>> { async () => await Task.FromResult(1) }.Count == 1")] // only in a lambda, not a task
        public async Task Await_WorksWhateverTheTypeOfTheExpression(string expression)
        {
            var workflow = Create(new Rule { Expression = expression });

            workflow.Execute(X).Single().Success.Should().BeTrue();
            (await workflow.ExecuteParallelAsync(X, TestContext.Current.CancellationToken)).Single().Success.Should().BeTrue();
        }

        [Fact]
        public async Task Action_WithOnlyAwaitForeachOrUsing_IsAsync()
        {
            foreach (var action in new[]
            {
                "await foreach (var i in RoslynRules.Tests.Execution.AsyncBehaviorTests.Numbers()) { }",
                "await using (new System.IO.MemoryStream()) { }"
            })
            {
                (await Create(new Rule { Action = action }).ExecuteParallelAsync(X, TestContext.Current.CancellationToken)).Single().Success.Should().BeTrue();
            }
        }

        public static async IAsyncEnumerable<int> Numbers() { await Task.Yield(); yield return 1; }

        [Theory]
        [InlineData(-1d)] // Timeout.InfiniteTimeSpan
        [InlineData(30d * 24 * 3600 * 1000)]
        [InlineData(60d * 24 * 3600 * 1000)]
        [InlineData(null)] // TimeSpan.MaxValue
        public async Task Timeout_LongerThanTheSystemCanWait_MeansNoTimeout(double? milliseconds)
        {
            var workflow = Create(new Rule { Expression = "x > 1", Timeout = milliseconds is { } ms ? TimeSpan.FromMilliseconds(ms) : TimeSpan.MaxValue });

            workflow.Execute(X).Single().Success.Should().BeTrue();
            (await workflow.ExecuteParallelAsync(X, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken)).Single().Success.Should().BeTrue();
        }

        [Fact]
        public void Timeout_Negative_IsRefused()
            => new Rule().Invoking(r => r.Timeout = TimeSpan.FromSeconds(-1)).Should().Throw<ArgumentOutOfRangeException>();

        // Runs alone, because it keeps every thread busy.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Stress_Timeout_CountsEvenIfNoThreadIsFreeToNoticeIt(bool isParallel)
        {
            var workflow = Create(new Rule
            {
                Timeout = TimeSpan.FromMilliseconds(50),
                Action = "for (var i = 0; i < 500; i++) System.Threading.ThreadPool.UnsafeQueueUserWorkItem(_ => System.Threading.Thread.Sleep(100), null); System.Threading.Thread.Sleep(300)"
            });

            Func<Task> run = isParallel ? () => workflow.ExecuteParallelAsync(X) : async () => { await foreach (var _ in workflow.ExecuteAsync(X)) { } };

            await run.Should().ThrowAsync<RuleTimeoutException>();
        }

        // ==================== CANCELLATION ====================

        [Theory]
        [InlineData(null)]
        [InlineData(60_000)]
        public async Task Cancel_StopsBeforeTheNextStepOfARule(int? timeout)
        {
            using var cancel = new CancellationTokenSource();
            var child = new Rule { Description = "Child", Expression = "true" };
            var rule = new Rule
            {
                Description = "Parent", Expression = "true", Action = "System.GC.KeepAlive(x)", ChildRules = { child, new Rule { Description = "Second", Expression = "true" } },
                Timeout = timeout is { } ms ? TimeSpan.FromMilliseconds(ms) : null
            };
            var workflow = Create(rule);
            var evaluated = new List<string>();
            child.OnRuleExecuted += (_, _) => cancel.Cancel();
            foreach (var each in rule.ChildRules)
                each.OnRuleExecuting += (_, e) => evaluated.Add(e.Rule.Description);

            foreach (var run in new Func<Task>[]
            {
                () => workflow.ExecuteAsync(rule.Id, X, cancel.Token),
                () => workflow.ExecuteParallelAsync(X, cancel.Token)
            })
            {
                await run.Should().ThrowAsync<OperationCanceledException>();
                if (evaluated.Count > 0)
                    evaluated.Should().Equal("Child");
            }
            rule.Metrics.EvalCount.Should().Be(0, "stopping a run says nothing about the rule");
        }

        [Fact]
        public async Task Cancel_DoesNotWaitForARuleWithATimeout()
        {
            using var cancel = new CancellationTokenSource(50);
            using var release = new ManualResetEventSlim();
            var workflow = Create(new Rule { Expression = "e.Wait(20000)", Timeout = TimeSpan.FromMinutes(1) });
            var parameter = new RuleParameter("e", typeof(ManualResetEventSlim), release);
            workflow.Compile(parameter);
            var start = System.Diagnostics.Stopwatch.GetTimestamp();

            await workflow.Awaiting(w => w.ExecuteParallelAsync(parameter, cancel.Token)).Should().ThrowAsync<OperationCanceledException>();

            System.Diagnostics.Stopwatch.GetElapsedTime(start).Should().BeLessThan(TimeSpan.FromSeconds(15));
            release.Set();
            await Task.Delay(100, TestContext.Current.CancellationToken); // the rule still uses the event
        }

        // ==================== CALLING THREAD ====================

        /// <summary>Runs everything on one thread, like the UI thread of a desktop app.</summary>
        private sealed class SingleThreadContext : SynchronizationContext
        {
            private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
            public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

            public static bool TryRun(Action action, TimeSpan timeout)
            {
                var thread = new Thread(() =>
                {
                    SetSynchronizationContext(new SingleThreadContext());
                    action();
                }) { IsBackground = true };
                thread.Start();
                return thread.Join(timeout);
            }
        }

        [Theory]
        [InlineData("ExecuteAsync")]
        [InlineData("ExecuteParallelAsync")]
        [InlineData("ExecuteBufferedAsync")]
        [InlineData("Execute")]
        [InlineData("RuleTest")]
        public void WaitingOnTheUiThread_DoesNotDeadlock(string method)
        {
            var first = new Rule { Expression = "await Task.Delay(20).ContinueWith(_ => true)", ChildRules = { new Rule { Expression = "await Task.Delay(20).ContinueWith(_ => true)" } } };
            var second = new Rule { Expression = "true", Action = "await Task.Delay(20)", DependsOnRuleId = first.Id };
            var workflow = Create(first, second);
            workflow.Compile(X, ["System.Threading.Tasks"]);
            var results = new List<RuleResult>();
            SynchronizationContext? after = null;

            async Task Buffered() { await foreach (var chunk in workflow.ExecuteBufferedAsync(X).ConfigureAwait(false)) results.AddRange(chunk); }

            var finished = SingleThreadContext.TryRun(() =>
            {
                switch (method)
                {
                    case "ExecuteAsync": results.Add(workflow.ExecuteAsync(second.Id, X).Result); break;
                    case "ExecuteParallelAsync": results.AddRange(workflow.ExecuteParallelAsync(X).Result); break;
                    case "ExecuteBufferedAsync": Buffered().Wait(); break;
                    case "RuleTest": results.Add(RuleTest.For(new Rule { Expression = "await System.Threading.Tasks.Task.Delay(20).ContinueWith(_ => true)" }).WithInput("x", 1).RunAsync().Result); break;
                    default: results.AddRange(workflow.Execute(X)); break;
                }
                after = SynchronizationContext.Current;
            }, TimeSpan.FromSeconds(30));

            finished.Should().BeTrue("the rules must not need the thread that waits for them");
            results.Should().NotBeEmpty().And.OnlyContain(r => r.Success);
            after.Should().BeOfType<SingleThreadContext>("the caller keeps its context");
        }

        // ==================== RULE TEST ====================

        [Fact]
        public void ExpectInactive_FailsForActiveRules()
        {
            var rule = new Rule { Expression = "true" };
            var test = RuleTest.For(rule).WithInput("x", 1).ExpectInactive();

            test.Invoking(t => t.Run()).Should().Throw<RuleAssertionException>().WithMessage("*inactive*");
            test.ExpectSuccess().Run().Success.Should().BeTrue("the last expectation counts");

            rule.IsActive = false;
            test.ExpectInactive().Run().IsActive.Should().BeFalse();

            var workflow = Create(new Rule { Expression = "true" });
            workflow.IsActive = false;
            RuleTest.For(workflow).WithInput("x", 1).ExpectInactive().Run();
        }
    }
}
