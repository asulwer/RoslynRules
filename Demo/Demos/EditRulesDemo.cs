using RoslynRules.Models;
using Demo.Models;

namespace Demo.Demos;

/// <summary>
/// Runs one rule by its id, and edits rules between runs. The next run compiles only what changed.
/// </summary>
public static class EditRulesDemo
{
    public static Task Run()
    {
        var adult = new Rule { Description = "Adult", Expression = "customer.Age >= 18" };
        var discount = new Rule { Description = "Discount", Expression = "customer.IsVip", DependsOnRuleId = adult.Id };
        var workflow = new Workflow { Rules = { adult, discount } };
        workflow.Compile(new RuleParameter("customer", typeof(Customer)), null, DemoRunner.ReferenceProvider);

        var customer = new RuleParameter("customer", typeof(Customer), new Customer { Name = "Alice", Age = 40, IsVip = true });

        // Runs "Adult" first, because "Discount" depends on it.
        DemoRunner.PrintResult(workflow.Execute(discount.Id, customer), "Age 40, minimum age 18: discount");

        adult.Expression = "customer.Age >= 65";
        var result = workflow.Execute(discount.Id, customer);
        DemoRunner.PrintResult(result, "Age 40, minimum age 65: discount");
        Console.WriteLine($"  Skipped because the rule it depends on failed: {result.SkippedByRuleId == adult.Id}");

        discount.IsActive = false;
        result = workflow.Execute(discount.Id, customer);
        Console.WriteLine($"  Switched off: Success={result.Success}, IsActive={result.IsActive}");

        return Task.CompletedTask;
    }
}
