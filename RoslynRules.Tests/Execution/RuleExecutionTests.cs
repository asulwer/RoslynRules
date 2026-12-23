using FluentAssertions;
using RoslynRules.Compiler;
using RoslynRules.Models;
using Xunit;

namespace RoslynRules.Tests.Execution
{
    public class RuleExecutionTests
    {
        private readonly RuleParameter _parameters;
        private readonly string[] _namespaces;

        private readonly ExpressionCompiler _compiler;

        public RuleExecutionTests()
        {
            _compiler = TestCompiler.Instance;
            _parameters = new RuleParameter("customer", typeof(TestCustomer), new TestCustomer { Age = 25, Name = "Alice" });
            _namespaces = new[] { "RoslynRules.Tests" };
        }

        [Fact]
        public void Execute_SimpleExpression_ReturnsTrue()
        {
            var rule = new Rule
            {
                Description = "Adult check",
                Expression = "customer.Age >= 18",
                IsActive = true
            };

                        rule.CompileInWorkflow(_compiler, _parameters, _namespaces);

            var result = rule.RunInWorkflow(_parameters);

            result.Success.Should().BeTrue();
        }

        [Fact]
        public void Execute_SimpleExpression_ReturnsFalse()
        {
            var rule = new Rule
            {
                Description = "Adult check",
                Expression = "customer.Age >= 30",
                IsActive = true
            };

                        rule.CompileInWorkflow(_compiler, _parameters, _namespaces);

            var result = rule.RunInWorkflow(_parameters);

            result.Success.Should().BeFalse();
        }

        [Fact]
        public void Execute_InactiveRule_DoesNotSucceed()
        {
            var rule = new Rule
            {
                Description = "Inactive",
                Expression = "customer.Age >= 100",
                IsActive = false
            };

                        rule.CompileInWorkflow(_compiler, _parameters, _namespaces);

            var result = rule.RunInWorkflow(_parameters);

            result.Success.Should().BeFalse();
            result.IsActive.Should().BeFalse();
        }

        [Fact]
        public void Execute_Action_ModifiesParameter()
        {
            var customer = new TestCustomer { Age = 25, Name = "Alice" };
            var parameters = new RuleParameter("customer", typeof(TestCustomer), customer);

            var rule = new Rule
            {
                Description = "Mark adult",
                Expression = "customer.Age >= 18",
                Action = "customer.IsAdult = true",
                IsActive = true
            };

                        rule.CompileInWorkflow(_compiler, parameters, _namespaces);

            var result = rule.RunInWorkflow(parameters);

            result.Success.Should().BeTrue();
            customer.IsAdult.Should().BeTrue();
        }

        [Fact]
        public void Execute_ParentWithChild_ChildFails_ParentFails()
        {
            var parent = new Rule
            {
                Description = "Parent",
                Expression = "true",
                IsActive = true
            };

            var child = new Rule
            {
                Description = "Child fails",
                Expression = "customer.Age > 100",
                IsActive = true
            };

            parent.ChildRules.Add(child);

                        parent.CompileInWorkflow(_compiler, _parameters, _namespaces);

            var result = parent.RunInWorkflow(_parameters);

            result.Success.Should().BeFalse();
        }

        [Fact]
        public void Execute_ParentWithChild_ChildPasses_ParentPasses()
        {
            var parent = new Rule
            {
                Description = "Parent",
                Expression = "true",
                IsActive = true
            };

            var child = new Rule
            {
                Description = "Child passes",
                Expression = "customer.Age > 0",
                IsActive = true
            };

            parent.ChildRules.Add(child);

                        parent.CompileInWorkflow(_compiler, _parameters, _namespaces);

            var result = parent.RunInWorkflow(_parameters);

            result.Success.Should().BeTrue();
        }

        [Fact]
        public void Compile_MultipleParameters_CompilesSuccessfully()
        {
            var rule = new Rule
            {
                Description = "Multi-param",
                Expression = "p.A > 0 && p.B > 0",
                IsActive = true
            };

            // Multiple values are bundled into a single wrapper parameter.
            var parameters = new RuleParameter("p", typeof(IntPair), new IntPair { A = 1, B = 2 });

            // Act - should not throw
            rule.CompileInWorkflow(_compiler, parameters, _namespaces);
            
            // Assert - rule should be executable (no exception = compiled successfully)
            var result = rule.RunInWorkflow(parameters);
            result.Success.Should().BeTrue();
        }

        [Fact]
        public void Execute_ParameterNameMismatch_ThrowsInvalidOperationException()
        {
            var rule = new Rule
            {
                Description = "Name mismatch test",
                Expression = "customer.Age >= 18",
                IsActive = true
            };

            var compileParams = new RuleParameter("customer", typeof(TestCustomer), new TestCustomer { Age = 25, Name = "Alice" });
            var executeParams = new RuleParameter("cust", typeof(TestCustomer), new TestCustomer { Age = 25, Name = "Alice" });

                        rule.CompileInWorkflow(_compiler, compileParams, _namespaces);

            var act = () => rule.RunInWorkflow(executeParams);
            act.Should().Throw<RoslynRules.Exceptions.RuleValidationException>()
                .WithMessage("*Expected parameter name 'customer'*")
                .WithMessage("*but received 'cust'*");
        }

        [Fact]
        public void Execute_ParameterTypeMismatch_ThrowsArgumentException()
        {
            var rule = new Rule
            {
                Description = "Type mismatch test",
                Expression = "customer.Age >= 18",
                IsActive = true
            };

            var compileParams = new RuleParameter("customer", typeof(TestCustomer), new TestCustomer { Age = 25, Name = "Alice" });
            var executeParams = new RuleParameter("customer", typeof(string), "not a customer");

                        rule.CompileInWorkflow(_compiler, compileParams, _namespaces);

            var act = () => rule.RunInWorkflow(executeParams);
            act.Should().Throw<RoslynRules.Exceptions.RuleValidationException>()
                .WithMessage("*Expected type 'TestCustomer'*")
                .WithMessage("*but received 'String'*");
        }

        [Fact]
        public void Execute_ParameterNameAndTypeMatch_Succeeds()
        {
            var rule = new Rule
            {
                Description = "Matching parameters",
                Expression = "customer.Age >= 18",
                IsActive = true
            };

            var parameters = new RuleParameter("customer", typeof(TestCustomer), new TestCustomer { Age = 25, Name = "Alice" });

                        rule.CompileInWorkflow(_compiler, parameters, _namespaces);

            var result = rule.RunInWorkflow(parameters);

            result.Success.Should().BeTrue();
        }
    }
}
