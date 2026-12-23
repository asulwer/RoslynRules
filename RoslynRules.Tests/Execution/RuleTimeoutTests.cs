using RoslynRules.Exceptions;
using RoslynRules.Models;
using System;
using System.Threading.Tasks;
using Xunit;
using ExpressionCompiler = global::RoslynRules.Compiler.ExpressionCompiler;

namespace RoslynRules.Tests.Execution
{
    /// <summary>
    /// Tests for per-rule timeout functionality.
    /// </summary>
    public class RuleTimeoutTests
    {
        private readonly RuleParameter _compileParams = new RuleParameter("x", typeof(int));

        private readonly RuleParameter _executeParams = new RuleParameter("x", typeof(int), 1);

        [Fact]
        public void Rule_WithoutTimeout_Completes_Successfully()
        {
            var rule = new Rule
            {
                Expression = "x == 1",
                Description = "Fast rule"
                // No timeout set
            };

            rule.CompileInWorkflow(new global::RoslynRules.Compiler.ExpressionCompiler(), _compileParams);
            var result = rule.RunInWorkflow(_executeParams);

            Assert.True(result.Success);
        }

        [Fact]
        public void Rule_WithTimeout_FastRule_Completes_Successfully()
        {
            var rule = new Rule
            {
                Expression = "x == 1",
                Description = "Fast rule with timeout",
                Timeout = TimeSpan.FromSeconds(5)
            };

            rule.CompileInWorkflow(new global::RoslynRules.Compiler.ExpressionCompiler(), _compileParams);
            var result = rule.RunInWorkflow(_executeParams);

            Assert.True(result.Success);
        }

        [Fact]
        public void Rule_Timeout_CanBeNull()
        {
            var rule = new Rule
            {
                Expression = "true"
                // Timeout is null by default
            };

            Assert.Null(rule.Timeout);
        }

        [Fact]
        public void Rule_Timeout_Property_SetAndGet()
        {
            var rule = new Rule();
            var timeout = TimeSpan.FromSeconds(3.5);

            rule.Timeout = timeout;

            Assert.Equal(timeout, rule.Timeout);
        }

        [Fact]
        public void RuleTimeoutException_HasCorrectProperties()
        {
            var ruleId = Guid.NewGuid();
            var timeout = TimeSpan.FromSeconds(2);

            var ex = new RuleTimeoutException(ruleId, timeout);

            Assert.Equal(ruleId, ex.RuleId);
            Assert.Equal(timeout, ex.Timeout);
            Assert.Contains("2s", ex.Message);
        }

        [Fact]
        public void RuleTimeoutException_InheritsFromRulesException()
        {
            var ex = new RuleTimeoutException(Guid.NewGuid(), TimeSpan.FromSeconds(1));

            Assert.IsAssignableFrom<RulesException>(ex);
        }

        [Fact]
        public async Task Rule_WithTimeout_Async_Completes_WhenFast()
        {
            var rule = new Rule
            {
                Expression = "x == 1",
                Description = "Fast async rule with timeout",
                Timeout = TimeSpan.FromSeconds(5)
            };

            rule.CompileInWorkflow(new global::RoslynRules.Compiler.ExpressionCompiler(), _compileParams);
            var result = await rule.RunInWorkflowAsync(_executeParams);

            Assert.True(result.Success);
        }

        private const string SlowExpression =
            "new System.Func<bool>(() => { System.Threading.Thread.Sleep(400); return x == 1; })()";

        [Fact]
        public async Task Rule_TimesOut_FiresExecutedOnce_AndDoesNotCacheLateResult()
        {
            var rule = new Rule
            {
                Expression = SlowExpression,
                Description = "Slow rule",
                Timeout = TimeSpan.FromMilliseconds(50),
                CacheDuration = TimeSpan.FromMinutes(5)
            };
            rule.CompileInWorkflow(new global::RoslynRules.Compiler.ExpressionCompiler(), _compileParams);

            var executed = new System.Collections.Concurrent.ConcurrentQueue<RuleExecutedEventArgs>();
            rule.OnRuleExecuted += (_, args) => executed.Enqueue(args);

            Assert.Throws<RuleTimeoutException>(() => rule.RunInWorkflow(_executeParams));

            // Let the abandoned worker finish: it must not raise a second event or cache its result.
            await Task.Delay(1000, TestContext.Current.CancellationToken);

            var args = Assert.Single(executed);
            Assert.IsType<RuleTimeoutException>(args.Exception);
            Assert.False(args.Result.Success);
            Assert.Throws<RuleTimeoutException>(() => rule.RunInWorkflow(_executeParams));
        }

        [Fact]
        public void Rule_TimesOutPromptly_WhenThreadPoolIsBusy()
        {
            var rule = new Rule
            {
                Expression = "new System.Func<bool>(() => { System.Threading.Thread.Sleep(3000); return x == 1; })()",
                Timeout = TimeSpan.FromMilliseconds(50)
            };
            rule.CompileInWorkflow(new global::RoslynRules.Compiler.ExpressionCompiler(), _compileParams);

            // Not disposed: queued work items may still use it after the test has finished.
            var release = new System.Threading.ManualResetEventSlim();
            for (var i = 0; i < Environment.ProcessorCount * 4; i++)
                System.Threading.ThreadPool.UnsafeQueueUserWorkItem(_ => release.Wait(2000), null);

            // Run on a dedicated thread: test threads may themselves belong to the pool.
            var elapsed = TimeSpan.MaxValue;
            Exception? exception = null;
            var thread = new System.Threading.Thread(() =>
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                exception = Record.Exception(() => rule.RunInWorkflow(_executeParams));
                elapsed = watch.Elapsed;
            });
            thread.Start();
            thread.Join();
            release.Set();

            Assert.IsType<RuleTimeoutException>(exception);
            Assert.True(elapsed < TimeSpan.FromMilliseconds(1000), $"Took {elapsed.TotalMilliseconds} ms");
        }

        /// <summary>Blocks a rule until the test is done with it.</summary>
        public static class Gate
        {
            private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, System.Threading.ManualResetEventSlim> Gates = new();
            private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, int> Passed = new();
            private static int _last;

            public static int Create() { var id = System.Threading.Interlocked.Increment(ref _last); Gates[id] = new(); return id; }
            public static void Open(int id) => Gates[id].Set();
            public static bool Wait(int id) { Gates[id].Wait(); Passed[id] = 1; return true; }
            public static bool Act(int id) { Passed[id] = 2; return true; }
            public static int StateOf(int id) => Passed.GetValueOrDefault(id);
        }

        [Theory(Timeout = 60_000)] // without the timeout, the calling thread would wait forever
        [InlineData("ExecuteAsync")]
        [InlineData("ExecuteParallelAsync")]
        [InlineData("ExecuteBufferedAsync")]
        [InlineData("ById")]
        public async Task AsyncMethods_StopWaitingForCodeWithoutAwait(string method)
        {
            var token = TestContext.Current.CancellationToken;
            const string gate = "RoslynRules.Tests.Execution.RuleTimeoutTests.Gate";
            var x = new RuleParameter("x", typeof(int), Gate.Create());
            var rule = new Rule { Expression = $"{gate}.Wait(x)", Action = $"{gate}.Act(x)", Timeout = TimeSpan.FromMilliseconds(50) };
            var workflow = new global::RoslynRules.Models.Workflow { Rules = { rule } };
            workflow.Compile(x);
            Exception? reported = null;
            rule.OnRuleExecuted += (_, e) => reported = e.Exception;

            async Task Run()
            {
                switch (method)
                {
                    case "ExecuteAsync": await foreach (var _ in workflow.ExecuteAsync(x, token)) { } break;
                    case "ExecuteBufferedAsync": await foreach (var _ in workflow.ExecuteBufferedAsync(x, cancellationToken: token)) { } break;
                    case "ExecuteParallelAsync": await workflow.ExecuteParallelAsync(x, token); break;
                    default: await workflow.ExecuteAsync(rule.Id, x, token); break;
                }
            }

            try
            {
                Assert.Equal(rule.Id, (await Assert.ThrowsAsync<RuleTimeoutException>(Run)).RuleId);
                Assert.IsType<RuleTimeoutException>(reported);
            }
            finally
            {
                Gate.Open((int)x.Value!);
            }

            // The abandoned rule gets past its expression now, but must not go on to its action.
            while (Gate.StateOf((int)x.Value!) == 0)
                await Task.Delay(10, token);
            await Task.Delay(100, token);
            Assert.Equal(1, Gate.StateOf((int)x.Value!));
        }

        [Fact]
        public async Task AsyncRule_WithinItsTimeout_ReturnsItsResult()
        {
            var rule = new Rule
            {
                Expression = "await System.Threading.Tasks.Task.Run(() => x == 1)",
                Timeout = TimeSpan.FromMinutes(1),
                ChildRules = { new Rule { Expression = "x == 1" } }
            };

            var result = await rule.RunInWorkflowAsync(_executeParams);

            Assert.True(result.Success);
            Assert.Single(result.ChildResults);
        }

        [Fact]
        public async Task ManyRulesAtOnce_WaitingForAThreadDoesNotCount()
        {
            // Together these take several times as long as the timeout, on any number of cores.
            var count = Environment.ProcessorCount * 12;
            var workflow = new global::RoslynRules.Models.Workflow();
            for (var i = 0; i < count; i++)
                workflow.Rules.Add(new Rule { Expression = $"System.Threading.Thread.CurrentThread.Join(150) == false && x + {i % 5} > 0", Timeout = TimeSpan.FromSeconds(1) });
            workflow.Compile(_executeParams, compiler: TestCompiler.Instance);

            var results = await workflow.ExecuteParallelAsync(_executeParams, TestContext.Current.CancellationToken);

            Assert.All(results, r => Assert.True(r.Success));
        }
    }
}
