using FluentAssertions;
using RoslynRules.Models;
using System;
using System.Linq;
using Xunit;

namespace RoslynRules.Tests.Aot
{
    public sealed class UserInput
    {
        public int Score { get; set; }
    }

    // Front-end C: the rule lives in RuleDefs/sample-rules.json (flagged IsRoslynRulesDefinition=true),
    // which the generator reads at build time and folds into RoslynRules.Generated.CompiledRuleProvider.
    public class JsonRuleProviderTests
    {
        private static readonly Guid RuleId = new("33333333-3333-3333-3333-333333333333");

        [Fact]
        public void JsonRule_BindsAndExecutes()
        {
            var rule = new Rule(RuleId) { Description = "High score", Expression = "u.Score > 70" };
            var workflow = new Workflow { Rules = { rule } };

            workflow.BindCompiled(new global::RoslynRules.Generated.CompiledRuleProvider());

            workflow.Execute(new RuleParameter("u", typeof(UserInput), new UserInput { Score = 85 }))
                .Single().Success.Should().BeTrue();
            workflow.Execute(new RuleParameter("u", typeof(UserInput), new UserInput { Score = 42 }))
                .Single().Success.Should().BeFalse();
        }
    }
}
