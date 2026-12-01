using FluentAssertions;
using RoslynRules.Models;
using System;
using System.Linq;
using Xunit;

// Front-end A (assembly-level [CompiledRule]) — the generator turns this into a typed, cast-based
// invoker inside RoslynRules.Generated.CompiledRuleProvider at build time (no runtime Roslyn).
[assembly: RoslynRules.Generated.CompiledRule(
    "11111111-1111-1111-1111-111111111111",
    "c",
    typeof(RoslynRules.Tests.Aot.Customer),
    "c.Age >= 18 && c.Country == \"US\"")]

namespace RoslynRules.Tests.Aot
{
    public sealed class Customer
    {
        public int Age { get; set; }
        public string Country { get; set; } = string.Empty;
    }

    /// <summary>
    /// End-to-end verification of the source generator's assembly-attribute front-end: a workflow
    /// is bound to the generated provider and executed with no Roslyn compilation.
    /// </summary>
    public class GeneratedProviderTests
    {
        private static readonly Guid RuleId = new("11111111-1111-1111-1111-111111111111");

        [Fact]
        public void GeneratedProvider_BindsAndExecutes_WithoutRoslyn()
        {
            var rule = new Rule(RuleId)
            {
                Description = "Adult US customer",
                Expression = "c.Age >= 18 && c.Country == \"US\""
            };
            var workflow = new Workflow { Description = "generated", Rules = { rule } };

            // The generated provider populates the delegates — no ExpressionCompiler / Roslyn involved.
            workflow.BindCompiled(new global::RoslynRules.Generated.CompiledRuleProvider());

            var pass = workflow
                .Execute(new RuleParameter("c", typeof(Customer), new Customer { Age = 30, Country = "US" }))
                .ToList();
            var fail = workflow
                .Execute(new RuleParameter("c", typeof(Customer), new Customer { Age = 12, Country = "US" }))
                .ToList();

            pass.Should().ContainSingle().Which.Success.Should().BeTrue();
            fail.Should().ContainSingle().Which.Success.Should().BeFalse();
        }

        [Fact]
        public void GeneratedProvider_UnknownRuleId_ReturnsFalse()
        {
            var provider = new global::RoslynRules.Generated.CompiledRuleProvider();
            provider.TryGetBinding(Guid.NewGuid(), out var binding).Should().BeFalse();
            binding.Should().BeNull();
        }
    }
}
