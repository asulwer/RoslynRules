using RoslynRules.Models;
using Demo.Models;
using System.Linq;

// Declares a rule for the build-time source generator (front-end A). The generator emits a typed,
// cast-based invoker in RoslynRules.Generated.CompiledRuleProvider — so this rule can be bound and
// executed with no runtime Roslyn compilation, which is what makes the Native AOT path possible.
[assembly: RoslynRules.Generated.CompiledRule(
    "dddddddd-0000-0000-0000-000000000001",
    "order",
    typeof(PurchaseRequest),
    "order.Price > 0 && order.Quantity > 0")]

namespace Demo.Demos;

/// <summary>
/// Demonstrates the AOT path: instead of <c>Compile(...)</c> (which needs Roslyn), the workflow is
/// bound to the source-generated <c>CompiledRuleProvider</c> via <c>BindCompiled(...)</c>.
/// </summary>
public static class CompiledProviderDemo
{
    private static readonly Guid RuleId = new("dddddddd-0000-0000-0000-000000000001");

    public static Task Run()
    {
        Console.WriteLine("\n--- Compiled Provider (AOT BindCompiled) ---");

        var rule = new Rule(RuleId)
        {
            Description = "Valid purchase",
            Expression = "order.Price > 0 && order.Quantity > 0",
            IsActive = true
        };
        var workflow = new Workflow { Description = "AOT-bound workflow", Rules = { rule } };

        // No ExpressionCompiler / Roslyn — the delegates come from the generated provider.
        workflow.BindCompiled(new global::RoslynRules.Generated.CompiledRuleProvider());

        var ok = workflow
            .Execute(new RuleParameter("order", typeof(PurchaseRequest), new PurchaseRequest { Price = 9.99m, Quantity = 2 }))
            .Single();
        Console.WriteLine($"  Valid order bound & executed without Roslyn = {ok.Success}");

        var bad = workflow
            .Execute(new RuleParameter("order", typeof(PurchaseRequest), new PurchaseRequest { Price = 0m, Quantity = 0 }))
            .Single();
        Console.WriteLine($"  Invalid order = {bad.Success}");

        return Task.CompletedTask;
    }
}
