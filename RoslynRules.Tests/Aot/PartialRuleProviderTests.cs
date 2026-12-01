using FluentAssertions;
using RoslynRules.Models;
using System;
using System.Linq;
using Xunit;

namespace RoslynRules.Tests.Aot
{
    // Front-end B: a [RoslynRulesClass] partial class with a [Rule] partial method. The generator
    // implements the method body AND contributes the rule to RoslynRules.Generated.CompiledRuleProvider.
    [RoslynRules.Generated.RoslynRulesClass]
    public static partial class PartialRuleDefs
    {
        [RoslynRules.Generated.Rule("22222222-2222-2222-2222-222222222222", "o.Total >= 100m")]
        public static partial bool IsLargeOrder(Order o);
    }

    public sealed class Order
    {
        public decimal Total { get; set; }
    }

    public class PartialRuleProviderTests
    {
        private static readonly Guid RuleId = new("22222222-2222-2222-2222-222222222222");

        [Fact]
        public void PartialRule_BindsAndExecutes()
        {
            var rule = new Rule(RuleId) { Description = "Large order", Expression = "o.Total >= 100m" };
            var workflow = new Workflow { Rules = { rule } };

            workflow.BindCompiled(new global::RoslynRules.Generated.CompiledRuleProvider());

            workflow.Execute(new RuleParameter("o", typeof(Order), new Order { Total = 150m }))
                .Single().Success.Should().BeTrue();
            workflow.Execute(new RuleParameter("o", typeof(Order), new Order { Total = 50m }))
                .Single().Success.Should().BeFalse();
        }

        [Fact]
        public void PartialRule_GeneratedMethodBody_IsDirectlyCallable()
        {
            PartialRuleDefs.IsLargeOrder(new Order { Total = 200m }).Should().BeTrue();
            PartialRuleDefs.IsLargeOrder(new Order { Total = 10m }).Should().BeFalse();
        }
    }
}
