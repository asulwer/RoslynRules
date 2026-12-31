---
layout: default
title: RuleParameter
parent: API Reference
nav_order: 4
---

[← Back to API Reference](../api-reference.md)

# RuleParameter

Defines a parameter for rule expression compilation and execution.

```csharp
public class RuleParameter
```

---

## Constructor

```csharp
public RuleParameter(string name, Type type, object? value = null)
```

| Parameter | Description |
|-----------|-------------|
| `name` | Parameter name used in expressions |
| `type` | CLR type for compilation |
| `value` | Optional runtime value (can be `null` for compile-only) |

---

## Factory Methods

### `ForCompile(string name, Type type)`

Creates a parameter for **compilation only** — no value needed.

```csharp
var compileParam = RuleParameter.ForCompile("customer", typeof(Customer));
workflow.Compile(compileParam);
```

### `ForExecute(string name, Type type, object value)`

Creates a parameter for **execution** — requires a real value.

```csharp
var customer = new Customer { Name = "Alice", Age = 25 };
var executeParam = RuleParameter.ForExecute("customer", typeof(Customer), customer);
var results = workflow.Execute(executeParam);
```

---

## Properties

| Property | Type | Description |
|----------|------|-------------|
| `Name` | `string` | Parameter name |
| `Type` | `Type` | CLR type |
| `Value` | `object?` | Runtime value |
| `HasValue` | `bool` | True if a runtime value is set |

---

## Compile vs Execute

| Phase | What Matters | Factory Method |
|-------|-----------|----------------|
| **Compile** | Name + Type only (value can be null) | `ForCompile(name, type)` |
| **Execute** | Name + Type + Value (all required) | `ForExecute(name, type, value)` |

```csharp
// Compile at startup — types only
workflow.Compile(RuleParameter.ForCompile("customer", typeof(Customer)));

// Execute later with real data
var results = workflow.Execute(RuleParameter.ForExecute("customer", typeof(Customer), customer));
```

**Why separate them?**
- Compile once at startup (no data needed)
- Execute many times with different data
- Prevents accidental name/type mismatches between compile and execute

---

## Several Parameters

Rules can use any number of parameters. Pass them as a list, and use each one by its name:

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

Every method that takes a `RuleParameter` also takes a list, an array or any other `IEnumerable<RuleParameter>`.
A list with one parameter is the same as passing that parameter.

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

**Rules for names and values:**
- The name must be a valid C# identifier, and is case-sensitive
- Every parameter needs a value when rules run; `null` makes the rules that run fail
- The type must be `public`

---

## Related

- [Rule](rule.md) — Accepts RuleParameter
- [Delegate Types](delegate-types.md) — Supported signatures
