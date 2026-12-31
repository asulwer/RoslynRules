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

// A rule with several parameters.
[assembly: RoslynRules.Generated.CompiledRule(
    "aaaaaaaa-0000-0000-0000-000000000002",
    new[] { "o", "limit" },
    new[] { typeof(OrderInput), typeof(decimal) },
    "o.Amount * o.Quantity <= limit")]

namespace Sample;

public sealed class OrderInput
{
    public decimal Amount { get; set; }
    public int Quantity { get; set; }
}

internal static class Program
{
    private static readonly Guid RuleId = new("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid LimitRuleId = new("aaaaaaaa-0000-0000-0000-000000000002");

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

        var limited = new Workflow
        {
            Description = "AOT sample with several parameters",
            Rules = { new Rule(LimitRuleId) { Description = "Within limit", Expression = "o.Amount * o.Quantity <= limit" } }
        };
        limited.BindCompiled(new RoslynRules.Generated.CompiledRuleProvider());

        bool IsWithin(decimal limit) => limited.Execute(
        [
            new RuleParameter("limit", typeof(decimal), limit),
            new RuleParameter("o", typeof(OrderInput), new OrderInput { Amount = 9.99m, Quantity = 2 })
        ]).Single().Success;
        var within = IsWithin(20m);
        var above = IsWithin(10m);

        Console.WriteLine($"within limit  => {within}");
        Console.WriteLine($"above limit   => {above}");

        var passed = valid.Success && !invalid.Success && within && !above;
        Console.WriteLine(passed ? "AOT sample OK" : "AOT sample FAILED");
        return passed ? 0 : 1;
    }
}
