---
layout: default
title: Examples
nav_order: 4
has_children: true
---

[← Back to Documentation Index](../index.md)

# Examples

Quick-reference code snippets for common scenarios.

## On This Page
- [Basic Boolean Rule](#basic-boolean-rule)
- [Rule with Action](#rule-with-action)
- [Parent with Child Rules](#parent-with-child-rules)
- [Several Parameters](#several-parameters)
- [Async Rule](#async-rule)
- [Returning Values](#returning-values)
- [Workflow with Multiple Rules](#workflow-with-multiple-rules)
- [Dependency Chaining](#dependency-chaining)
- [Logging with Serilog](#logging-with-serilog)
- [ExpandoObject](#expandoobject-dynamic)
- [JSON Configuration](#json-configuration)
- [Loading Rules into a Batch](#loading-rules-into-a-batch)
- [Batch Evaluation](#batch-evaluation-10-rules)
- [Rule Priority](#rule-priority)
- [Per-Rule Timeout](#per-rule-timeout)
- [Validation Before Compile](#validation-before-compile)
- [Semantic Validation (No Rule Instance)](#semantic-validation-no-rule-instance)
- [Non-Throwing Validation](#non-throwing-validation)

## Detailed Guides

| Guide | What It Covers |
|-------|---------------|
| [Rule Action Chaining](rule-action-chaining.md) | Parent-Child vs DependsOn, multi-stage pipelines |
| [Streaming and Cancellation](streaming-and-cancellation.md) | ExecuteAsync, ExecuteBufferedAsync, CancellationToken patterns |
| [Testing Framework](testing-framework.md) | RuleTest, RuleResult assertions, test suites, custom assertions |
| [Real-World Use Cases](real-world-use-cases.md) | Form validation, fraud detection, feature flags, compliance, pricing |
| [EF Core Serialization](ef-serialization.md) | DbContext setup, storing/loading rules, temporal tables |
| [When to Use What](when-to-use-what.md) | Decision matrix, execution modes, choosing by rule count |
| [Localization](localization.md) | i18n with DescriptionKey and IRuleDescriptionProvider |
| [Visualization](visualization.md) | DOT/Mermaid dependency graphs |

## Basic Boolean Rule

```csharp
var rule = new Rule
{
    Description = "Adult check",
    Expression = "customer.Age >= 18",
    IsActive = true
};
```

## Rule with Action

```csharp
var rule = new Rule
{
    Description = "Mark adult",
    Expression = "customer.Age >= 18",
    Action = "customer.IsAdult = true",
    IsActive = true
};
```

## Parent with Child Rules

Children evaluated bottom-up. Parent only runs if all children pass.

```csharp
var parent = new Rule
{
    Description = "Full validation",
    Expression = "customer.IsValid"
};

var child1 = new Rule
{
    Description = "Name check",
    Expression = "!string.IsNullOrEmpty(customer.Name)"
};

var child2 = new Rule
{
    Description = "Age check",
    Expression = "customer.Age > 0"
};

parent.ChildRules.Add(child1);
parent.ChildRules.Add(child2);
```

## Several Parameters

Pass a list, and use each parameter by its name:

```csharp
var rule = new Rule
{
    Description = "Price check",
    Expression = "price > 0 && quantity > 0"
};

RuleParameter[] parameters =
[
    new("price", typeof(decimal), 9.99m),
    new("quantity", typeof(int), 5)
];

var workflow = new Workflow { Rules = { rule } };
var result = workflow.Execute(parameters).First();
// result.Success = true
```

### One class with several values

Or put the values into a struct or class and pass one `RuleParameter` of that type; the expression references the
members.

```csharp
public record Order(decimal Price, int Quantity);

var rule = new Rule
{
    Description = "Price check",
    Expression = "order.Price > 0 && order.Quantity > 0",
    IsActive = true
};

var parameter = new RuleParameter("order", typeof(Order), new Order(9.99m, 5));

var workflow = new Workflow { Rules = { rule } };
workflow.Compile(parameter);

var result = workflow.Execute(parameter).First();
// result.Success = true
```

**Member names in expressions** match the members of the class exactly:

```csharp
public record Pair(int X, int Y);

var rule = new Rule
{
    Expression = "pair.X > pair.Y"
};

var parameter = new RuleParameter("pair", typeof(Pair), new Pair(10, 5));

var workflow = new Workflow { Rules = { rule } };
workflow.Compile(parameter);
workflow.Execute(parameter); // first result Success = true
```

## Async Rule

Auto-detected by `await` keyword. Compiled to `Func<T, Task<bool>>`.

```csharp
var rule = new Rule
{
    Description = "Check price from API",
    Expression = "await PriceService.GetAsync(customer.ProductId) > 100"
};

// Compile normally
workflow.Compile(parameter);

// Execute async
var results = await workflow.ExecuteParallelAsync(parameter);
```

## Returning Values

A rule tells you whether it passed. To get more out of it, let its `Action` store the outcome in the parameter:

```csharp
public class PriceCheck
{
    public Customer Customer { get; set; }
    public decimal Discount { get; set; } // filled in by the rules
}

var rule = new Rule
{
    Expression = "check.Customer.Age >= 65",
    Action = "check.Discount = 0.10m"
};
var workflow = new Workflow { Rules = { rule } };

var check = new PriceCheck { Customer = customer };
workflow.Execute(new RuleParameter("check", typeof(PriceCheck), check)).ToList();

Console.WriteLine(check.Discount);
```

Rules that depend on this one can use the value too. An action doesn't return a value itself: `RuleResult.Value` is `null` for normal rules.

## Workflow with Multiple Rules

```csharp
var workflow = new Workflow
{
    Description = "Customer processing",
    Rules = new List<Rule>
    {
        new Rule { Expression = "customer.Age >= 18", Description = "Adult" },
        new Rule { Expression = "customer.Name.StartsWith(\"A\")", Description = "Starts with A" },
        new Rule { 
            Expression = "customer.IsActive",
            Action = "customer.Processed = true",
            Description = "Process active"
        }
    }
};

workflow.Validate();
workflow.Compile(parameter);

// All rules evaluated, results in order
var results = workflow.ExecuteParallel(parameter);
```

## Dependency Chaining

Chain rules with `DependsOnRuleId` so each upstream rule's `Action` mutates the shared parameter object and downstream rules read those mutated properties. Compiled expressions can only reference the parameters — there is no `context` variable inside expression strings.

```csharp
var authId = Guid.NewGuid();
var authRule = new Rule(authId)
{
    Description = "Authenticated?",
    Expression = "user.IsAuthenticated",
    Action = "user.IsAuthenticated = true",
    IsActive = true
};

var adminId = Guid.NewGuid();
var adminRule = new Rule(adminId)
{
    Description = "Admin?",
    Expression = "user.IsAuthenticated && user.Role == \"Admin\"",
    Action = "user.IsAdmin = user.IsAuthenticated && user.Role == \"Admin\"",
    DependsOnRuleId = authId,
    IsActive = true
};

var discountId = Guid.NewGuid();
var discountRule = new Rule(discountId)
{
    Description = "VIP discount",
    Expression = "user.IsAdmin && user.IsVip",
    DependsOnRuleId = adminId,
    IsActive = true
};

var workflow = new Workflow();
workflow.Rules.Add(authRule);
workflow.Rules.Add(adminRule);
workflow.Rules.Add(discountRule);

workflow.Compile(new RuleParameter("user", typeof(User)));

// Auth → Admin → Discount (dependency order)
var results = workflow.Execute(new RuleParameter("user", typeof(User), currentUser));
```

**Key points:**
- `DependsOnRuleId` ensures execution order, and skips the dependent if its dependency does not succeed
- Upstream rules pass data downstream by mutating the shared parameter object in their `Action`; downstream rules read the mutated properties
- Cyclic dependencies throw `CircularReferenceException` on `Validate()`

## Logging with Serilog

```csharp
using Serilog;
using Microsoft.Extensions.Logging;

// Create a Serilog logger
var serilog = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateLogger();

var logger = new SerilogLoggerFactory(serilog).CreateLogger<Rule>();

// Attach to any rule
var rule = new Rule
{
    Description = "Check adult",
    Expression = "customer.Age >= 18",
    Logger = logger
};

// Execute — output appears in console:
// [15:42:10.123] [PASS] Check adult (Id: ...) — 0.031ms
```

## ExpandoObject (Dynamic)

Use when the data shape is not known at compile time. Slower but flexible.

```csharp
using System.Dynamic;

dynamic customer = new ExpandoObject();
customer.Name = "Alice";
customer.Age = 25;

var parameter = new RuleParameter("customer", typeof(object), customer);

var rule = new Rule
{
    Description = "Check adult",
    Expression = "((dynamic)customer).Age >= 18",
    IsActive = true
};

var workflow = new Workflow { Rules = { rule } };
workflow.Compile(parameter, new[] { "System.Dynamic" });

var result = workflow.Execute(parameter).First();
// result.Success = true
```

**Caveat:** Missing properties return `null`, not throw. Test for existence if needed:
```csharp
Expression = "((dynamic)customer).Age != null && ((dynamic)customer).Age >= 18"
```

## JSON Configuration

Store rules in JSON files for configuration-driven setups:

```csharp
using RoslynRules.Json;

// Load from JSON
var workflow = JsonRuleLoader.LoadWorkflowFromFile("customer-rules.json");

// Validate, compile, execute as normal
workflow.Validate();
workflow.Compile(parameter);
var results = workflow.Execute(parameter);
```

**customer-rules.json:**
```json
{
  "description": "Customer validation",
  "rules": [
    {
      "description": "Adult check",
      "expression": "customer.Age >= 18",
      "isActive": true
    },
    {
      "description": "Name required",
      "expression": "!string.IsNullOrEmpty(customer.Name)",
      "isActive": true
    }
  ]
}
```

## Rules from Several Sources

Combine rules from different sources in one workflow:

```csharp
using RoslynRules.Json;

var workflow = new Workflow { Description = "All checks" };

// From code
workflow.Rules.Add(new Rule
{
    Description = "Adult check",
    Expression = "customer.Age >= 18"
});

// From a JSON file. A rule can only be in one workflow, so take it out of the loaded one first.
var loaded = JsonRuleLoader.LoadWorkflowFromFile("compliance-rules.json");
foreach (var rule in loaded.Rules.ToList())
{
    loaded.Rules.Remove(rule);
    workflow.Rules.Add(rule);
}

var results = workflow.ExecuteParallel(parameter);

foreach (var result in results.Where(r => !r.Success))
{
    Console.WriteLine($"Failed: {result.RuleDescription}");
}
```

## Running One Rule

```csharp
var result = workflow.Execute(ruleId, parameter);

if (!result.IsActive)
    Console.WriteLine("The rule is switched off");
```

If the rule depends on another one, that one runs first.

## Rule Priority

Control execution order when some checks must run before others:

```csharp
var workflow = new Workflow
{
    Rules =
    {
        // Critical checks run first
        new Rule
        {
            Description = "Check authentication",
            Expression = "customer.IsAuthenticated",
            Priority = 100
        },
        new Rule
        {
            Description = "Check authorization",
            Expression = "customer.HasPermission",
            Priority = 90
        },
        // Standard validation
        new Rule
        {
            Description = "Validate email",
            Expression = "customer.Email.Contains(\"@\")",
            Priority = 0 // Default
        },
        // Cleanup / logging runs last
        new Rule
        {
            Description = "Audit log",
            Expression = "true",
            Action = "Log(customer.Id)",
            Priority = -10
        }
    }
};

workflow.Compile(parameter);

// Order: Auth (100) → AuthZ (90) → Email (0) → Audit (-10)
var results = workflow.Execute(parameter);
```

**Priority rules:**
- Higher number = earlier execution
- `0` is default
- Negative numbers = after defaults
- Same priority = original order preserved
- Changes take effect on the next run

## Per-Rule Timeout

Prevent infinite loops or blocking operations from hanging execution:

```csharp
var rule = new Rule
{
    Description = "External API call",
    Expression = "await CheckApiAsync(customer.Id)",
    Timeout = TimeSpan.FromSeconds(10),  // Fail after 10 seconds
    IsActive = true
};

// If execution exceeds 10s, RuleTimeoutException is thrown
```

This works in all methods, with and without `await`. The caller stops waiting, and the rule does not go on to its next step. Code that is already running can't be interrupted: an endless loop keeps using a thread until the app ends.

In the async methods, waiting for a free thread does not count towards the timeout.

A rule with a `Timeout` runs on a background thread, so it can't touch the user interface of a desktop app.

## Validation Before Compile

```csharp
try
{
    workflow.Validate();
    workflow.Compile(parameter);
}
catch (InvalidOperationException ex)
{
    // Catches:
    // - Empty rules
    // - Syntax errors in expressions
    // - Circular child references
    // - Duplicate rule IDs
    Console.WriteLine($"Validation failed: {ex.Message}");
}
```

## Semantic Validation (No Rule Instance)

Validate an expression string without creating a Rule — useful for validating user input or API parameters before storing them.

```csharp
// Using a Type
Rule.ValidateSemantics("param > 0", typeof(int));

// Using a type alias
Rule.ValidateSemantics("name.Length > 0", "string", "name");

// Using full type name
Rule.ValidateSemantics("date.Year >= 2000", "System.DateTime", "date");
```

**Supported aliases:** `bool`, `byte`, `char`, `decimal`, `double`, `float`, `int`, `long`, `short`, `string`, `object`, and any full type name (e.g., `System.DateTime`).

**Throws `RuleCompilationException`** if the expression has undefined variables, missing types, or incorrect method signatures.

## Non-Throwing Validation

Collect all validation errors without throwing:

```csharp
ValidationError[] errors = workflow.ValidateAll();
foreach (var error in errors)
{
    Console.WriteLine($"[{error.ErrorType}] {error.Message}");
}
// ErrorType values: NoActiveRules, EmptyRule, CircularReference, SyntaxError, DuplicateRuleId, MissingDependency, General
```
