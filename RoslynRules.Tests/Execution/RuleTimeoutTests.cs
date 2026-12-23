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

            rule.Compile(new global::RoslynRules.Compiler.ExpressionCompiler(), _compileParams);
            var result = rule.Execute(_executeParams);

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

            rule.Compile(new global::RoslynRules.Compiler.ExpressionCompiler(), _compileParams);
            var result = rule.Execute(_executeParams);

            Assert.True(result.Success);
        }

        [Fact]
        public void Rule_Timeout_IsImmutable_After_Compile()
        {
            var rule = new Rule
            {
                Expression = "true",
                Timeout = TimeSpan.FromSeconds(1)
            };

            rule.Compile(new global::RoslynRules.Compiler.ExpressionCompiler(), _compileParams);

            Assert.Throws<RuleCompilationException>(() => rule.Timeout = TimeSpan.FromSeconds(2));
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

            rule.Compile(new global::RoslynRules.Compiler.ExpressionCompiler(), _compileParams);
            var result = await rule.ExecuteAsync(_executeParams);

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
            rule.Compile(new global::RoslynRules.Compiler.ExpressionCompiler(), _compileParams);

            var executed = new System.Collections.Concurrent.ConcurrentQueue<RuleExecutedEventArgs>();
            rule.OnRuleExecuted += (_, args) => executed.Enqueue(args);

            Assert.Throws<RuleTimeoutException>(() => rule.Execute(_executeParams));

            // Let the abandoned worker finish: it must not raise a second event or cache its result.
            await Task.Delay(1000, TestContext.Current.CancellationToken);

            var args = Assert.Single(executed);
            Assert.IsType<RuleTimeoutException>(args.Exception);
            Assert.False(args.Result.Success);
            Assert.Throws<RuleTimeoutException>(() => rule.Execute(_executeParams));
        }

        [Fact]
        public void Rule_TimesOutPromptly_WhenThreadPoolIsBusy()
        {
            var rule = new Rule
            {
                Expression = "new System.Func<bool>(() => { System.Threading.Thread.Sleep(3000); return x == 1; })()",
                Timeout = TimeSpan.FromMilliseconds(50)
            };
            rule.Compile(new global::RoslynRules.Compiler.ExpressionCompiler(), _compileParams);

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
                exception = Record.Exception(() => rule.Execute(_executeParams));
                elapsed = watch.Elapsed;
            });
            thread.Start();
            thread.Join();
            release.Set();

            Assert.IsType<RuleTimeoutException>(exception);
            Assert.True(elapsed < TimeSpan.FromMilliseconds(1000), $"Took {elapsed.TotalMilliseconds} ms");
        }
    }
}
