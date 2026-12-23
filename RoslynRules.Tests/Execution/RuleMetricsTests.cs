using FluentAssertions;
using RoslynRules.Models;
using System;
using System.Threading.Tasks;
using Xunit;

namespace RoslynRules.Tests.Execution
{
    /// <summary>
    /// Tests for RuleMetrics — per-rule execution statistics.
    /// </summary>
    public class RuleMetricsTests
    {
        [Fact]
        public void Metrics_InitialState_AllZero()
        {
            var rule = new Rule
            {
                Description = "Test",
                Expression = "x > 0",
                IsActive = true
            };

            rule.Metrics.EvalCount.Should().Be(0);
            rule.Metrics.FailureCount.Should().Be(0);
            rule.Metrics.AverageExecutionTimeMs.Should().Be(0);
            rule.Metrics.FailureRatePercent.Should().Be(0);
            rule.Metrics.LastExecuted.Should().BeNull();
        }

        [Fact]
        public void Execute_SuccessfulRule_IncrementsEvalCount()
        {
            var rule = new Rule
            {
                Expression = "x > 0",
                IsActive = true
            };
            var parameters = new RuleParameter("x", typeof(int), 1);
            rule.CompileInWorkflow(new global::RoslynRules.Compiler.ExpressionCompiler(), parameters);

            rule.RunInWorkflow(parameters);

            rule.Metrics.EvalCount.Should().Be(1);
            rule.Metrics.FailureCount.Should().Be(0);
            rule.Metrics.FailureRatePercent.Should().Be(0);
        }

        [Fact]
        public void Execute_FailingRule_IncrementsFailureCount()
        {
            var rule = new Rule
            {
                Expression = "x > 0",
                IsActive = true
            };
            var parameters = new RuleParameter("x", typeof(int), -1);
            rule.CompileInWorkflow(new global::RoslynRules.Compiler.ExpressionCompiler(), parameters);

            rule.RunInWorkflow(parameters);

            rule.Metrics.EvalCount.Should().Be(1);
            rule.Metrics.FailureCount.Should().Be(1);
            rule.Metrics.FailureRatePercent.Should().Be(100);
        }

        [Fact]
        public void Execute_MultipleTimes_Accumulates()
        {
            var rule = new Rule
            {
                Expression = "x > 0",
                IsActive = true
            };
            var parameters = new RuleParameter("x", typeof(int), 1);
            rule.CompileInWorkflow(new global::RoslynRules.Compiler.ExpressionCompiler(), parameters);

            rule.RunInWorkflow(parameters); // success
            rule.RunInWorkflow(parameters); // success
            rule.RunInWorkflow(parameters); // success

            rule.Metrics.EvalCount.Should().Be(3);
            rule.Metrics.FailureCount.Should().Be(0);
        }

        [Fact]
        public void Execute_MixedResults_CorrectFailureRate()
        {
            var rule = new Rule
            {
                Expression = "x > 0",
                IsActive = true
            };
            var goodParams = new RuleParameter("x", typeof(int), 1);
            var badParams = new RuleParameter("x", typeof(int), -1);
            rule.CompileInWorkflow(new global::RoslynRules.Compiler.ExpressionCompiler(), goodParams);

            rule.RunInWorkflow(goodParams); // success
            rule.RunInWorkflow(goodParams); // success
            rule.RunInWorkflow(badParams);  // failure

            rule.Metrics.EvalCount.Should().Be(3);
            rule.Metrics.FailureCount.Should().Be(1);
            rule.Metrics.FailureRatePercent.Should().BeApproximately(33.33, 0.01);
        }

        [Fact]
        public void Execute_SetsLastExecuted()
        {
            var rule = new Rule
            {
                Expression = "x > 0",
                IsActive = true
            };
            var parameters = new RuleParameter("x", typeof(int), 1);
            rule.CompileInWorkflow(new global::RoslynRules.Compiler.ExpressionCompiler(), parameters);

            var before = DateTime.UtcNow.AddSeconds(-1);
            rule.RunInWorkflow(parameters);
            var after = DateTime.UtcNow.AddSeconds(1);

            rule.Metrics.LastExecuted.Should().NotBeNull();
            rule.Metrics.LastExecuted.Should().BeAfter(before);
            rule.Metrics.LastExecuted.Should().BeBefore(after);
        }

        [Fact]
        public void Execute_RecordsExecutionTime()
        {
            var rule = new Rule
            {
                Expression = "x > 0",
                IsActive = true
            };
            var parameters = new RuleParameter("x", typeof(int), 1);
            rule.CompileInWorkflow(new global::RoslynRules.Compiler.ExpressionCompiler(), parameters);

            rule.RunInWorkflow(parameters);

            rule.Metrics.AverageExecutionTimeMs.Should().BeGreaterThan(0);
        }

        [Fact]
        public void Execute_AverageExecutionTime_MatchesWallClock()
        {
            // Stopwatch and TimeSpan ticks only coincide where Stopwatch.Frequency is 10 MHz (Windows).
            // On Linux (1 GHz) mixing them up inflates the average 100x, which this bound catches.
            var rule = new Rule
            {
                Expression = "new System.Func<bool>(() => { System.Threading.Thread.Sleep(20); return x > 0; })()",
                IsActive = true
            };
            var parameters = new RuleParameter("x", typeof(int), 1);
            rule.CompileInWorkflow(new global::RoslynRules.Compiler.ExpressionCompiler(), parameters);

            var wallClock = System.Diagnostics.Stopwatch.StartNew();
            rule.RunInWorkflow(parameters);
            wallClock.Stop();

            rule.Metrics.AverageExecutionTimeMs.Should()
                .BeGreaterThan(10).And.BeLessThanOrEqualTo(wallClock.Elapsed.TotalMilliseconds);
        }

        [Fact]
        public void ClearCache_ResetsMetrics()
        {
            var rule = new Rule
            {
                Expression = "x > 0",
                IsActive = true
            };
            var parameters = new RuleParameter("x", typeof(int), 1);
            rule.CompileInWorkflow(new global::RoslynRules.Compiler.ExpressionCompiler(), parameters);

            rule.RunInWorkflow(parameters);
            rule.ClearCache();

            rule.Metrics.EvalCount.Should().Be(0);
            rule.Metrics.FailureCount.Should().Be(0);
            rule.Metrics.LastExecuted.Should().BeNull();
        }

        [Fact]
        public async Task ExecuteAsync_SuccessfulRule_IncrementsEvalCount()
        {
            var rule = new Rule
            {
                Expression = "x > 0",
                IsActive = true
            };
            var parameters = new RuleParameter("x", typeof(int), 1);
            rule.CompileInWorkflow(new global::RoslynRules.Compiler.ExpressionCompiler(), parameters);

            await rule.RunInWorkflowAsync(parameters);

            rule.Metrics.EvalCount.Should().Be(1);
        }

        [Fact]
        public async Task ExecuteAsync_FailingRule_IncrementsFailureCount()
        {
            var rule = new Rule
            {
                Expression = "x > 0",
                IsActive = true
            };
            var parameters = new RuleParameter("x", typeof(int), -1);
            rule.CompileInWorkflow(new global::RoslynRules.Compiler.ExpressionCompiler(), parameters);

            await rule.RunInWorkflowAsync(parameters);

            rule.Metrics.FailureCount.Should().Be(1);
        }

        [Fact]
        public void Metrics_ThreadSafety_ConcurrentExecutions()
        {
            var rule = new Rule
            {
                Expression = "x > 0",
                IsActive = true
            };
            var parameters = new RuleParameter("x", typeof(int), 1);
            rule.CompileInWorkflow(new global::RoslynRules.Compiler.ExpressionCompiler(), parameters);

            Parallel.For(0, 100, _ => rule.RunInWorkflow(parameters));

            rule.Metrics.EvalCount.Should().Be(100);
            rule.Metrics.FailureCount.Should().Be(0);
        }
    }
}
