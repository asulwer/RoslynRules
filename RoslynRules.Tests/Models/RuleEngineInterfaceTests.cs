using FluentAssertions;
using RoslynRules.Abstractions;
using RoslynRules.Models;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using Workflow = global::RoslynRules.Models.Workflow;

namespace RoslynRules.Tests.Models
{
    /// <summary>
    /// Verifies that Workflow correctly implements IRuleEngine
    /// when consumed through the interface (DI/mocking scenario).
    /// </summary>
    public class RuleEngineInterfaceTests
    {
        private readonly RuleParameter _compileParams = new RuleParameter("customer", typeof(TestCustomer));

        private readonly RuleParameter _executeParams = new RuleParameter("customer", typeof(TestCustomer), new TestCustomer { Age = 25 });

        // ==================== WORKFLOW ====================

        [Fact]
        public void Workflow_Implements_IRuleEngine()
        {
            IRuleEngine engine = new global::RoslynRules.Models.Workflow();
            Assert.NotNull(engine);
        }

        [Fact]
        public void Workflow_ViaInterface_CompileAndExecute()
        {
            IRuleEngine engine = new global::RoslynRules.Models.Workflow();

            var rule = new Rule
            {
                Expression = "customer.Age >= 18",
                Description = "Age check"
            };
            ((Workflow)engine).Rules.Add(rule);

            engine.Compile(_compileParams);
            var results = engine.Execute(_executeParams).ToArray();

            Assert.Single(results);
            Assert.True(results[0].Success);
        }

        [Fact]
        public void Workflow_ViaInterface_ExecuteParallel()
        {
            IRuleEngine engine = new global::RoslynRules.Models.Workflow();
            var rule = new Rule
            {
                Expression = "customer.Age >= 18",
                Description = "Age check"
            };
            ((Workflow)engine).Rules.Add(rule);

            engine.Compile(_compileParams);
            var results = engine.ExecuteParallel(_executeParams);

            Assert.Single(results);
            Assert.True(results[0].Success);
        }

        [Fact]
        public async Task Workflow_ViaInterface_ExecuteAsync()
        {
            IRuleEngine engine = new global::RoslynRules.Models.Workflow();
            var rule = new Rule
            {
                Expression = "customer.Age >= 18",
                Description = "Age check"
            };
            ((Workflow)engine).Rules.Add(rule);

            engine.Compile(_compileParams);
            var results = new List<RuleResult>();
            await foreach (var result in engine.ExecuteAsync(_executeParams, TestContext.Current.CancellationToken))
            {
                results.Add(result);
            }

            Assert.Single(results);
            Assert.True(results[0].Success);
        }

        [Fact]
        public async Task Workflow_ViaInterface_ExecuteParallelAsync()
        {
            IRuleEngine engine = new global::RoslynRules.Models.Workflow();
            var rule = new Rule
            {
                Expression = "customer.Age >= 18",
                Description = "Age check"
            };
            ((Workflow)engine).Rules.Add(rule);

            engine.Compile(_compileParams);
            var results = await engine.ExecuteParallelAsync(_executeParams, TestContext.Current.CancellationToken);

            Assert.Single(results);
            Assert.True(results[0].Success);
        }

        // ==================== VALIDATION ====================

        [Fact]
        public void Workflow_ViaInterface_Validate_ThrowsOnEmpty()
        {
            IRuleEngine engine = new global::RoslynRules.Models.Workflow();
            Assert.Throws<Exceptions.WorkflowException>(() => engine.Validate());
        }

        [Fact]
        public void Workflow_ViaInterface_RunsOneRule()
        {
            var rule = new Rule { Expression = "customer.Age >= 18" };
            IRuleEngine engine = new Workflow { Rules = { rule, new Rule { Expression = "false" } } };

            Assert.True(engine.Execute(rule.Id, _executeParams).Success);
        }

        /// <summary>Has exactly the members the interface had in 2026.12.23-1, so that it must keep compiling.</summary>
        private sealed class EngineOfAnApp(IRuleEngine inner) : IRuleEngine
        {
            public void Validate() => inner.Validate();
            public ValidationError[] ValidateAll() => inner.ValidateAll();
            public void Compile(RuleParameter parameter, string[]? additionalNamespaces = null, global::RoslynRules.Compiler.AssemblyReferenceProvider? referenceProvider = null)
                => inner.Compile(parameter, additionalNamespaces, referenceProvider);
            public IEnumerable<RuleResult> Execute(RuleParameter parameter) => inner.Execute(parameter);
            public IAsyncEnumerable<RuleResult> ExecuteAsync(RuleParameter parameter, System.Threading.CancellationToken cancellationToken = default) => inner.ExecuteAsync(parameter, cancellationToken);
            public RuleResult[] ExecuteParallel(RuleParameter parameter) => inner.ExecuteParallel(parameter);
            public Task<RuleResult[]> ExecuteParallelAsync(RuleParameter parameter, System.Threading.CancellationToken cancellationToken = default) => inner.ExecuteParallelAsync(parameter, cancellationToken);
        }

        [Fact]
        public void EngineOfAnApp_KeepsWorking()
        {
            var rule = new Rule { Expression = "customer.Age >= 18" };
            IRuleEngine engine = new EngineOfAnApp(new Workflow { Rules = { rule } });

            engine.Compile(_compileParams);

            Assert.True(engine.Execute(_executeParams).Single().Success);
            Assert.Throws<NotSupportedException>(() => engine.Execute(rule.Id, _executeParams));
        }
    }
}
