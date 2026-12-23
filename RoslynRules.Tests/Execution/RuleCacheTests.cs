using FluentAssertions;
using RoslynRules.Models;
using System;
using System.Threading.Tasks;
using Xunit;
using ExpressionCompiler = global::RoslynRules.Compiler.ExpressionCompiler;

namespace RoslynRules.Tests.Execution
{
    /// <summary>
    /// Tests for Rule result caching (memoization).
    /// </summary>
    public class RuleCacheTests
    {
        private readonly RuleParameter _parameters;
        private readonly ExpressionCompiler _compiler;

        public RuleCacheTests()
        {
            _parameters = new RuleParameter("customer", typeof(TestCustomer), new TestCustomer { Age = 30, Name = "Alice" });
            _compiler = new global::RoslynRules.Compiler.ExpressionCompiler();
        }

        // Rules raise this event when they are evaluated, but not when the result comes from the cache.
        private static Func<int> CountEvaluations(Rule rule)
        {
            var count = 0;
            rule.OnRuleExecuting += (_, _) => count++;
            return () => count;
        }

        [Fact]
        public void Execute_CacheEnabled_SecondCallReturnsCachedResult()
        {
            var rule = new Rule
            {
                Description = "Age check",
                Expression = "customer.Age >= 18",
                IsActive = true,
                CacheDuration = TimeSpan.FromMinutes(5)
            };
            var evaluations = CountEvaluations(rule);

            rule.CompileInWorkflow(_compiler, _parameters, new[] { "RoslynRules.Tests" });

            var result1 = rule.RunInWorkflow(_parameters);
            var result2 = rule.RunInWorkflow(_parameters);

            result1.Success.Should().BeTrue();
            result2.Success.Should().BeTrue();
            evaluations().Should().Be(1);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Execute_CancelledRule_SkipIsNotCached(bool useAsync)
        {
            var rule = new Rule
            {
                Description = "Always fails for Alice",
                Expression = "customer.Age >= 100",
                IsActive = true,
                CacheDuration = TimeSpan.FromMinutes(5)
            };
            rule.CompileInWorkflow(_compiler, _parameters, new[] { "RoslynRules.Tests" });

            Task<RuleResult> Run() => useAsync ? rule.RunInWorkflowAsync(_parameters) : Task.FromResult(rule.RunInWorkflow(_parameters));

            EventHandler<RuleExecutingEventArgs> skip = (_, args) => args.Cancel = true;
            rule.OnRuleExecuting += skip;
            (await Run()).Success.Should().BeTrue("a skipped rule reports success");
            rule.OnRuleExecuting -= skip;

            (await Run()).Success.Should().BeFalse("the skip must not be served as a cached evaluation");
        }

        [Fact]
        public void Execute_CacheDisabled_EvaluatesEveryTime()
        {
            var rule = new Rule
            {
                Description = "Age check",
                Expression = "customer.Age >= 18",
                IsActive = true,
                CacheDuration = null // disabled
            };
            var evaluations = CountEvaluations(rule);

            rule.CompileInWorkflow(_compiler, _parameters, new[] { "RoslynRules.Tests" });

            var result1 = rule.RunInWorkflow(_parameters);
            var result2 = rule.RunInWorkflow(_parameters);

            result1.Success.Should().BeTrue();
            result2.Success.Should().BeTrue();
            evaluations().Should().Be(2);
        }

        [Fact]
        public void Execute_CacheExpired_ReEvaluates()
        {
            var rule = new Rule
            {
                Description = "Age check",
                Expression = "customer.Age >= 18",
                IsActive = true,
                CacheDuration = TimeSpan.FromMilliseconds(50)
            };
            var evaluations = CountEvaluations(rule);

            rule.CompileInWorkflow(_compiler, _parameters, new[] { "RoslynRules.Tests" });

            var result1 = rule.RunInWorkflow(_parameters);
            System.Threading.Thread.Sleep(100); // Let cache expire
            var result2 = rule.RunInWorkflow(_parameters);

            result1.Success.Should().BeTrue();
            result2.Success.Should().BeTrue();
            // After expiration, should be a fresh evaluation
            evaluations().Should().Be(2);
        }

        [Fact]
        public void Execute_ClearCache_ForcesReEvaluation()
        {
            var rule = new Rule
            {
                Description = "Age check",
                Expression = "customer.Age >= 18",
                IsActive = true,
                CacheDuration = TimeSpan.FromMinutes(5)
            };
            var evaluations = CountEvaluations(rule);

            rule.CompileInWorkflow(_compiler, _parameters, new[] { "RoslynRules.Tests" });

            var result1 = rule.RunInWorkflow(_parameters);
            rule.ClearCache();
            var result2 = rule.RunInWorkflow(_parameters);

            result1.Success.Should().BeTrue();
            result2.Success.Should().BeTrue();
            // After clear, should be a fresh evaluation
            evaluations().Should().Be(2);
        }

        [Fact]
        public void Execute_Cache_DifferentParameters_DifferentResults()
        {
            var rule = new Rule
            {
                Description = "Age check",
                Expression = "age >= 18",
                IsActive = true,
                CacheDuration = TimeSpan.FromMinutes(5)
            };

            var params1 = new RuleParameter("age", typeof(int), 30);
            var params2 = new RuleParameter("age", typeof(int), 15);

            rule.CompileInWorkflow(_compiler, params1, new[] { "RoslynRules.Tests" });

            var result1 = rule.RunInWorkflow(params1);
            var result2 = rule.RunInWorkflow(params2);

            result1.Success.Should().BeTrue();
            result2.Success.Should().BeFalse();
        }

        [Fact]
        public void Execute_Cache_Hit_CountIncreases()
        {
            var rule = new Rule
            {
                Description = "Age check",
                Expression = "customer.Age >= 18",
                IsActive = true,
                CacheDuration = TimeSpan.FromMinutes(5)
            };
            var evaluations = CountEvaluations(rule);

            rule.CompileInWorkflow(_compiler, _parameters, new[] { "RoslynRules.Tests" });

            rule.RunInWorkflow(_parameters);
            rule.RunInWorkflow(_parameters);
            rule.RunInWorkflow(_parameters);

            var result = rule.RunInWorkflow(_parameters);
            result.Success.Should().BeTrue();
            evaluations().Should().Be(1);
        }

        [Fact]
        public async Task ExecuteAsync_CacheEnabled_SecondCallReturnsCachedResult()
        {
            var rule = new Rule
            {
                Description = "Age check",
                Expression = "await Task.FromResult(customer.Age >= 18)",
                IsActive = true,
                CacheDuration = TimeSpan.FromMinutes(5)
            };
            var evaluations = CountEvaluations(rule);

            rule.CompileInWorkflow(_compiler, _parameters, new[] { "RoslynRules.Tests" });

            var result1 = await rule.RunInWorkflowAsync(_parameters);
            var result2 = await rule.RunInWorkflowAsync(_parameters);

            result1.Success.Should().BeTrue();
            result2.Success.Should().BeTrue();
            evaluations().Should().Be(1);
        }

        [Fact]
        public void Execute_Cache_ChildRules_StillEvaluated()
        {
            var parent = new Rule
            {
                Description = "Parent",
                Expression = "customer.Age >= 18",
                IsActive = true,
                CacheDuration = TimeSpan.FromMinutes(5)
            };

            var child = new Rule
            {
                Description = "Child",
                Expression = "customer.Age >= 21",
                IsActive = true,
                CacheDuration = TimeSpan.FromMinutes(5)
            };

            parent.ChildRules.Add(child);
            parent.CompileInWorkflow(_compiler, _parameters, new[] { "RoslynRules.Tests" });

            var result1 = parent.RunInWorkflow(_parameters);
            var result2 = parent.RunInWorkflow(_parameters);

            result1.Success.Should().BeTrue();
            result2.Success.Should().BeTrue();
            // Parent result cached, but child should still be evaluated independently
        }

        [Fact]
        public void Execute_Cache_DifferentListContents_DifferentCacheKeys()
        {
            var rule = new Rule
            {
                Description = "List check",
                Expression = "items.Count > 0",
                IsActive = true,
                CacheDuration = TimeSpan.FromMinutes(5)
            };
            var evaluations = CountEvaluations(rule);

            var params1 = new RuleParameter("items", typeof(List<string>), new List<string> { "A", "B" });
            var params2 = new RuleParameter("items", typeof(List<string>), new List<string> { "C", "D" });

            rule.CompileInWorkflow(_compiler, params1, new[] { "RoslynRules.Tests" });

            var result1 = rule.RunInWorkflow(params1); // should succeed and cache
            var result2 = rule.RunInWorkflow(params2); // different contents = different key = re-evaluate

            result1.Success.Should().BeTrue();
            result2.Success.Should().BeTrue();
            // Different cache keys means independent evaluations
            evaluations().Should().Be(2);
        }

        [Fact]
        public void Execute_Cache_SameListContents_SameCacheKey()
        {
            var rule = new Rule
            {
                Description = "List check",
                Expression = "items.Count > 0",
                IsActive = true,
                CacheDuration = TimeSpan.FromMinutes(5)
            };
            var evaluations = CountEvaluations(rule);

            var list1 = new List<string> { "A", "B" };
            var list2 = new List<string> { "A", "B" }; // same contents, different instance

            var params1 = new RuleParameter("items", typeof(List<string>), list1);
            var params2 = new RuleParameter("items", typeof(List<string>), list2);

            rule.CompileInWorkflow(_compiler, params1, new[] { "RoslynRules.Tests" });

            var result1 = rule.RunInWorkflow(params1);
            var result2 = rule.RunInWorkflow(params2);

            result1.Success.Should().BeTrue();
            result2.Success.Should().BeTrue();
            // Same contents should produce same cache key = cache hit
            evaluations().Should().Be(1);
        }

        [Fact]
        public void Execute_Cache_MutatedReferenceParameter_ReEvaluates()
        {
            var customer = new TestCustomer { Age = 30, Name = "Alice" };
            var parameters = new RuleParameter("customer", typeof(TestCustomer), customer);

            var rule = new Rule
            {
                Description = "Adult check",
                Expression = "customer.Age >= 18",
                IsActive = true,
                CacheDuration = TimeSpan.FromMinutes(5)
            };

            rule.CompileInWorkflow(_compiler, parameters, new[] { "RoslynRules.Tests" });

            var result1 = rule.RunInWorkflow(parameters);
            result1.Success.Should().BeTrue();

            // Mutate the same instance so the result should flip. Value-based cache keys must
            // produce a different key and re-evaluate rather than return the stale cached result.
            customer.Age = 10;
            var result2 = rule.RunInWorkflow(parameters);

            result2.Success.Should().BeFalse("mutating the parameter must invalidate the cached result");
        }

        [Fact]
        public void Execute_Cache_ArrayDifferentContents_DifferentResults()
        {
            var rule = new Rule
            {
                Description = "Array length check",
                Expression = "items.Length >= 2",
                IsActive = true,
                CacheDuration = TimeSpan.FromMinutes(5)
            };

            var params1 = new RuleParameter("items", typeof(string[]), new[] { "x", "y" });
            var params2 = new RuleParameter("items", typeof(string[]), new[] { "a" });

            rule.CompileInWorkflow(_compiler, params1, new[] { "RoslynRules.Tests" });

            var result1 = rule.RunInWorkflow(params1);
            var result2 = rule.RunInWorkflow(params2);

            result1.Success.Should().BeTrue();
            result2.Success.Should().BeFalse();
        }

        [Fact]
        public async Task ActionChangesTheParameter_ResultBelongsToTheStateBefore()
        {
            var rule = new Rule { Expression = "customer.Age < 18", Action = "customer.Age = 20", CacheDuration = TimeSpan.FromMinutes(5) };
            var evaluations = CountEvaluations(rule);
            var customer = new RuleParameter("customer", typeof(TestCustomer), new TestCustomer { Age = 10 });

            rule.RunInWorkflow(customer).Success.Should().BeTrue();
            rule.RunInWorkflow(customer).Success.Should().BeFalse("the age is 20 now");
            (await rule.RunInWorkflowAsync(customer)).Success.Should().BeFalse();

            evaluations().Should().Be(2);
        }

        [Fact]
        public void ValueWithoutAKey_IsEvaluatedEveryTime()
        {
            var rule = new Rule { Expression = "x.Length > 0", CacheDuration = TimeSpan.FromMinutes(5) };
            var evaluations = CountEvaluations(rule);
            var stream = new System.IO.MemoryStream();
            var parameter = new RuleParameter("x", typeof(System.IO.Stream), stream);

            rule.RunInWorkflow(parameter).Success.Should().BeFalse();
            stream.WriteByte(1);
            rule.RunInWorkflow(parameter).Success.Should().BeTrue();
            rule.RunInWorkflow(parameter);

            evaluations().Should().Be(3);
        }
    }
}
