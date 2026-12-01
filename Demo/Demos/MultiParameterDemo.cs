using RoslynRules.Models;
using Demo.Models;

namespace Demo.Demos;

/// <summary>
/// Demonstrates the single-parameter + wrapper-class pattern. A rule now takes
/// exactly one parameter, so multiple values are bundled into a small wrapper
/// object and the rule expression references the object's members.
/// </summary>
public static class MultiParameterDemo
{
    public static Task Run()
    {
        Console.WriteLine("\n--- Wrapper Parameter Rules ---");

        var compiler = DemoRunner.Compiler;
        var referenceProvider = DemoRunner.ReferenceProvider;

        // Example 1: Two values bundled into one wrapper object.
        var rule1 = new Rule
        {
            Description = "Price and quantity check",
            Expression = "order.Price > 0 && order.Quantity > 0",
            IsActive = true
        };

        var compileParam1 = new RuleParameter("order", typeof(PurchaseRequest));
        rule1.Compile(compiler, compileParam1, null, referenceProvider);

        var executeParam1 = new RuleParameter("order", typeof(PurchaseRequest),
            new PurchaseRequest { Price = 9.99m, Quantity = 5 });
        var result1 = rule1.Execute(executeParam1);
        Console.WriteLine($"  Price {9.99m:C} x {5} = {result1.Success}");

        // Example 2: Several values of different types in one wrapper object.
        var rule2 = new Rule
        {
            Description = "Age range and name check",
            Expression = "person.Name.Length > 0 && person.Age >= 18 && person.Age <= 65",
            IsActive = true
        };

        var compileParam2 = new RuleParameter("person", typeof(PersonInfo));
        rule2.Compile(compiler, compileParam2, null, referenceProvider);

        var executeParam2 = new RuleParameter("person", typeof(PersonInfo),
            new PersonInfo { Name = "Alice", Age = 25 });
        var result2 = rule2.Execute(executeParam2);
        Console.WriteLine($"  Alice age 25 = {result2.Success}");

        var executeParam2b = new RuleParameter("person", typeof(PersonInfo),
            new PersonInfo { Name = "Bob", Age = 70 });
        var result2b = rule2.Execute(executeParam2b);
        Console.WriteLine($"  Bob age 70 = {result2b.Success} (age > 65)");

        // Example 3: Parameter validation - wrong parameter name.
        try
        {
            var wrongName = new RuleParameter("cart", typeof(PurchaseRequest),
                new PurchaseRequest { Price = 5.00m, Quantity = 1 });
            rule1.Execute(wrongName);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  Caught wrong parameter name: {ex.GetType().Name}");
        }

        // Example 4: Parameter validation - wrong parameter type.
        try
        {
            var wrongType = new RuleParameter("order", typeof(string), "not an order");
            rule1.Execute(wrongType);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  Caught wrong parameter type: {ex.GetType().Name}");
        }

        return Task.CompletedTask;
    }
}
