---
layout: default
title: Getting Started
nav_order: 2
---

[← Back to Documentation Index](index.md)

# Getting Started

## Installation

```bash
dotnet add package RoslynRules
```

Or reference the project directly:

```xml
<ProjectReference Include="..\RoslynRules\RoslynRules.csproj" />
```

## Your First Rule

### 1. Define a Model

```csharp
public class Customer
{
    public string Name { get; set; } = "";
    public int Age { get; set; }
    public bool IsAdult { get; set; }
}
```

### 2. Author a Rule

A `Rule` is authored on its own, but it is not an executable unit by itself. You never
compile or run a rule directly — it must be wrapped in a workflow, which owns the
compiler and drives execution.

```csharp
using RoslynRules.Models;

var adultRule = new Rule
{
    Description = "Check if customer is an adult",
    Expression = "customer.Age >= 18",
    Action = "customer.IsAdult = true",
    IsActive = true
};
```

### 3. Wrap the Rule in a Workflow

The workflow is the unit that compiles and executes rules.

```csharp
var workflow = new Workflow
{
    Description = "Customer validation",
    Rules = new List<Rule> { adultRule }
};
```

### 4. Define Parameters

For **compilation**, only the parameter **type** and **name** are needed.

```csharp
var compileParam = RuleParameter.ForCompile("customer", typeof(Customer));
```

For **execution**, pass a parameter with a real value:

```csharp
var customer = new Customer { Name = "Alice", Age = 25 };

var executeParam = RuleParameter.ForExecute("customer", typeof(Customer), customer);
```

### 5. Validate, Compile, Execute

```csharp
// Catch errors before compiling
workflow.Validate();

// Compile once — type and name only
workflow.Compile(compileParam);

// Execute many times with different values
var results = workflow.Execute(executeParam);

foreach (var result in results)
{
    Console.WriteLine($"Success: {result.Success}");
}
```

**Key point:** Compile with `ForCompile()` (types only). Execute with `ForExecute()` (real values). Separate compilation from execution.

## Using Several Parameters

Rules can use any number of parameters. Pass them as a list, and use each one by its name. This uses the `Customer` class from above:

```csharp
var workflow = new Workflow
{
    Rules =
    {
        new Rule
        {
            Description = "Adult with a large order",
            Expression = "customer.Age >= 18 && total > 100"
        },
        new Rule
        {
            Description = "Free shipping",
            Expression = "country == \"US\" && total >= 50"
        }
    }
};

List<RuleParameter> parameters =
[
    new RuleParameter("customer", typeof(Customer), new Customer { Name = "Alice", Age = 25 }),
    new RuleParameter("total", typeof(decimal), 250m),
    new RuleParameter("country", typeof(string), "US")
];

foreach (var result in workflow.Execute(parameters))
    Console.WriteLine($"{result.RuleDescription}: {result.Success}");
```

- Parameters are found by name, so their order makes no difference. A rule doesn't have to use all of them.
- All runs of a workflow use the same names and types. A missing, unknown or duplicate name is an error.
- An action can change what is inside a parameter, such as `customer.Processed = true`. Assigning to the
  parameter itself, such as `total = 0`, has no effect on other rules or on your app.

### Or one class

You can also put the values into one class and pass that as a single parameter. This is a little faster, and
actions can change every value for the rules that follow:

```csharp
public class OrderInput
{
    public Customer Customer { get; set; } = new();
    public decimal Total { get; set; }
}
```

```csharp
var checks = new Workflow
{
    Rules = { new Rule { Expression = "input.Customer.Age >= 18 && input.Total > 100" } }
};

var input = new OrderInput { Customer = new Customer { Name = "Alice", Age = 25 }, Total = 250m };
var passed = checks.Execute(new RuleParameter("input", typeof(OrderInput), input)).First().Success; // True
```

A property can be a list. The rule then runs once and gets the whole list: `cart.Items.Any(i => i.Price > 100)`.

## Next Steps

- [Learn about child rules and bottom-up evaluation](api-reference.md#rule)
- [See async expression examples](examples/streaming-and-cancellation.md)
- [Compare performance modes](performance.md)
