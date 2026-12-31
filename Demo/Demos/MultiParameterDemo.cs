using RoslynRules.Models;
using Demo.Models;

namespace Demo.Demos;

/// <summary>
/// Demonstrates the two ways to give rules several values: as a list of parameters,
/// or as one object whose members the rule expression uses.
/// </summary>
public static class MultiParameterDemo
{
    public static Task Run()
    {
        Console.WriteLine("\n--- List of Parameters ---");

        // The expression uses every parameter by its name.
        var shipping = new Workflow
        {
            Rules = { new Rule { Description = "Free shipping", Expression = "person.Age >= 18 && total > 100" } }
        };
        var free = shipping.Execute(
        [
            new RuleParameter("person", typeof(PersonInfo), new PersonInfo { Name = "Alice", Age = 25 }),
            new RuleParameter("total", typeof(decimal), 250m)
        ]).First();
        Console.WriteLine($"  Alice age 25, total {250m:C} = {free.Success}");

        Console.WriteLine("\n--- Wrapper Parameter Rules ---");

        // Example 1: Two values bundled into one wrapper object.
        var rule1 = new Rule
        {
            Description = "Price and quantity check",
            Expression = "order.Price > 0 && order.Quantity > 0",
            IsActive = true
        };

        var compileParam1 = new RuleParameter("order", typeof(PurchaseRequest));
        var workflow1 = new Workflow { Rules = { rule1 } };
        workflow1.Compile(compileParam1);

        var executeParam1 = new RuleParameter("order", typeof(PurchaseRequest),
            new PurchaseRequest { Price = 9.99m, Quantity = 5 });
        var result1 = workflow1.Execute(rule1.Id, executeParam1);
        Console.WriteLine($"  Price {9.99m:C} x {5} = {result1.Success}");

        // Example 2: Several values of different types in one wrapper object.
        var rule2 = new Rule
        {
            Description = "Age range and name check",
            Expression = "person.Name.Length > 0 && person.Age >= 18 && person.Age <= 65",
            IsActive = true
        };

        var compileParam2 = new RuleParameter("person", typeof(PersonInfo));
        var workflow2 = new Workflow { Rules = { rule2 } };
        workflow2.Compile(compileParam2);

        var executeParam2 = new RuleParameter("person", typeof(PersonInfo),
            new PersonInfo { Name = "Alice", Age = 25 });
        var result2 = workflow2.Execute(rule2.Id, executeParam2);
        Console.WriteLine($"  Alice age 25 = {result2.Success}");

        var executeParam2b = new RuleParameter("person", typeof(PersonInfo),
            new PersonInfo { Name = "Bob", Age = 70 });
        var result2b = workflow2.Execute(rule2.Id, executeParam2b);
        Console.WriteLine($"  Bob age 70 = {result2b.Success} (age > 65)");

        // Example 3: Parameter validation - wrong parameter name.
        try
        {
            var wrongName = new RuleParameter("cart", typeof(PurchaseRequest),
                new PurchaseRequest { Price = 5.00m, Quantity = 1 });
            workflow1.Execute(rule1.Id, wrongName);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  Caught wrong parameter name: {ex.GetType().Name}");
        }

        // Example 4: Parameter validation - wrong parameter type.
        try
        {
            var wrongType = new RuleParameter("order", typeof(string), "not an order");
            workflow1.Execute(rule1.Id, wrongType);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  Caught wrong parameter type: {ex.GetType().Name}");
        }

        return Task.CompletedTask;
    }
}
