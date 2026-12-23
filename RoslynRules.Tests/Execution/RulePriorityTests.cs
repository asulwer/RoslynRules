using FluentAssertions;
using RoslynRules.Models;
using System.Linq;
using Xunit;
using Workflow = global::RoslynRules.Models.Workflow;

namespace RoslynRules.Tests.Execution
{
    /// <summary>
    /// Tests for Rule.Priority execution ordering.
    /// </summary>
    public class RulePriorityTests
    {
        private readonly RuleParameter _parameters;

        public RulePriorityTests()
        {
            _parameters = new RuleParameter("customer", typeof(TestCustomer), new TestCustomer { Age = 25, Name = "Alice" });
        }

        [Fact]
        public void Execute_HighPriorityFirst_ExecutesInOrder()
        {
            var workflow = new Workflow
            {
                Rules =
                {
                    new Rule { Description = "Low", Expression = "true", Priority = 0 },
                    new Rule { Description = "High", Expression = "true", Priority = 10 },
                    new Rule { Description = "Medium", Expression = "true", Priority = 5 }
                }
            };

            workflow.Compile(_parameters, new[] { "RoslynRules.Tests" });
            var results = workflow.Execute(_parameters).ToList();

            results[0].RuleDescription.Should().Be("High");
            results[1].RuleDescription.Should().Be("Medium");
            results[2].RuleDescription.Should().Be("Low");
        }

        [Fact]
        public void Execute_NegativePriority_ExecutesAfterDefault()
        {
            var workflow = new Workflow
            {
                Rules =
                {
                    new Rule { Description = "Default", Expression = "true", Priority = 0 },
                    new Rule { Description = "Negative", Expression = "true", Priority = -5 }
                }
            };

            workflow.Compile(_parameters, new[] { "RoslynRules.Tests" });
            var results = workflow.Execute(_parameters).ToList();

            results[0].RuleDescription.Should().Be("Default");
            results[1].RuleDescription.Should().Be("Negative");
        }

        [Fact]
        public void ExecuteParallel_RespectsPriority()
        {
            var workflow = new Workflow
            {
                Rules =
                {
                    new Rule { Description = "Low", Expression = "true", Priority = 0 },
                    new Rule { Description = "High", Expression = "true", Priority = 10 }
                }
            };

            workflow.Compile(_parameters, new[] { "RoslynRules.Tests" });
            var results = workflow.ExecuteParallel(_parameters);

            results[0].RuleDescription.Should().Be("High");
            results[1].RuleDescription.Should().Be("Low");
        }

    }
}