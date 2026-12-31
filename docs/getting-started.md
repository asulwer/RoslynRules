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

## Using Several Values

A rule takes **exactly one** parameter. To use several values, make each one a property of a
class and read them in the expression through the parameter. This uses the `Customer` class from above:

```csharp
// One property for each value the rules need
public class OrderInput
{
    public Customer Customer { get; set; } = new();
    public decimal Total { get; set; }
    public string Country { get; set; } = "";
}
```

```csharp
var workflow = new Workflow
{
    Rules =
    {
        new Rule
        {
            Description = "Adult with a large order",
            Expression = "input.Customer.Age >= 18 && input.Total > 100"
        },
        new Rule
        {
            Description = "Free shipping",
            Expression = "input.Country == \"US\" && input.Total >= 50"
        }
    }
};

// Fill in all the values and pass them as one parameter
var parameter = new RuleParameter("input", typeof(OrderInput), new OrderInput
{
    Customer = new Customer { Name = "Alice", Age = 25 },
    Total = 250m,
    Country = "US"
});

foreach (var result in workflow.Execute(parameter))
    Console.WriteLine($"{result.RuleDescription}: {result.Success}");
```

The name `input` is your choice; it only has to match the first argument of `RuleParameter`. A rule
doesn't have to use every property, and adding a property later doesn't affect existing rules.

## Next Steps

- [Learn about child rules and bottom-up evaluation](api-reference.md#rule)
- [See async expression examples](examples/streaming-and-cancellation.md)
- [Compare performance modes](performance.md)
