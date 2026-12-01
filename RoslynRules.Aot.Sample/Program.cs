using RoslynRules.Models;
using Sample;

// The source generator turns this assembly-level declaration into a typed, cast-based invoker
// inside RoslynRules.Generated.CompiledRuleProvider at build time — no runtime Roslyn, so this
// program publishes and runs under Native AOT.
[assembly: RoslynRules.Generated.CompiledRule(
    "aaaaaaaa-0000-0000-0000-000000000001",
    "o",
    typeof(OrderInput),
    "o.Amount > 0 && o.Quantity > 0")]

namespace Sample;

public sealed class OrderInput
{
    public decimal Amount { get; set; }
    public int Quantity { get; set; }
}

internal static class Program
{
    private static readonly Guid RuleId = new("aaaaaaaa-0000-0000-0000-000000000001");

    private static int Main()
    {
        var workflow = new Workflow
        {
            Description = "AOT sample",
            Rules = { new Rule(RuleId) { Description = "Valid order", Expression = "o.Amount > 0 && o.Quantity > 0" } }
        };

        // Bind the build-time-generated delegates instead of compiling via Roslyn.
        workflow.BindCompiled(new RoslynRules.Generated.CompiledRuleProvider());

        var valid = workflow
            .Execute(new RuleParameter("o", typeof(OrderInput), new OrderInput { Amount = 9.99m, Quantity = 2 }))
            .Single();
        var invalid = workflow
            .Execute(new RuleParameter("o", typeof(OrderInput), new OrderInput { Amount = 0m, Quantity = 0 }))
            .Single();

        Console.WriteLine($"valid order   => {valid.Success}");
        Console.WriteLine($"invalid order => {invalid.Success}");

        var passed = valid.Success && !invalid.Success;
        Console.WriteLine(passed ? "AOT sample OK" : "AOT sample FAILED");
        return passed ? 0 : 1;
    }
}
