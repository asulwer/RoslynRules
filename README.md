# RoslynRules

> Turn business rules into compiled C# delegates — JSON-configurable, type-safe, and fast.

```bash
dotnet add package RoslynRules
```

📖 **Full docs:** [asulwer.github.io/RoslynRules](https://asulwer.github.io/RoslynRules/)

---

## What it does

You write rules in JSON or C#. RoslynRules compiles them to native IL delegates using the actual Roslyn compiler. No expression tree interpreters. No reflection at runtime.

The result: rules execute at near-hand-coded speed, with full compile-time validation, async support, and dependency chaining between rules.

```csharp
var workflow = new Workflow
{
    Rules =
    {
        new Rule
        {
            Description = "Adult customer",
            Expression = "customer.Age >= 18",
            Action = "customer.Processed = true"
        }
    }
};

// Compile with a type-only parameter (no value needed at compile time)
workflow.Compile(new RuleParameter("customer", typeof(Customer)));

// Execute with real data
var customer = new Customer { Age = 25 };
var results = workflow.Execute(new RuleParameter("customer", typeof(Customer), customer));
```

| Instead of... | RoslynRules does... |
|--------------|---------------------|
| Interpreting expressions at runtime | **Compiles to typed delegates** (Roslyn → IL) |
| No validation until execution fails | **Compile-time syntax + semantic checks** |
| Sequential-only execution | **Sequential, parallel, async, and streaming** |
| No rule dependencies | **Topological sort + `DependsOnRuleId` chaining** |
| Changing rules needs a restart | **Edit rules at any time**; only what changed is compiled again |
| No built-in predicates | **25+ static factory methods** (`IsNotNull`, `GreaterThan`, etc.) |
| No caching | **Per-rule memoization** with TTL |

## Quick start

> **Rules only run inside a workflow.** Add your `Rule` objects to a `Workflow` and run that. It
> compiles rules when needed, so you can also add and edit rules later.

### 1. Define your model

```csharp
public class Customer
{
    public string Name { get; set; } = "";
    public int Age { get; set; }
    public bool Processed { get; set; }
}
```

Types used in rules must be `public`. Rules can use the parameter's type and everything it exposes without further setup.

### 2. Author your rules

```csharp
using RoslynRules.Models;

var rule = new Rule
{
    Description = "Check adult customers",
    Expression = "customer.Age >= 18",
    Action = "customer.Processed = true"
};
```

### 3. Wrap the rules in a workflow

```csharp
var workflow = new Workflow
{
    Rules = { rule }
};
```

### 4. Compile and execute the workflow

```csharp
// Compile parameter (type-only, no value needed for compilation).
// The workflow owns its own compiler — pass the single parameter only, no compiler argument.
var compileParam = new RuleParameter("customer", typeof(Customer));
workflow.Compile(compileParam);

// Execute with real data
var adult = new Customer { Name = "Alice", Age = 25 };
var param = new RuleParameter("customer", typeof(Customer), adult);
var results = workflow.Execute(param);

foreach (var result in results)
    Console.WriteLine(result.Success); // True
```

### Run one rule, or edit rules later

```csharp
// Runs only this rule, after the rule it depends on (if any)
RuleResult one = workflow.Execute(rule.Id, param);

// The next run compiles what changed
rule.Expression = "customer.Age >= 21";
workflow.Rules.Add(new Rule { Description = "Has name", Expression = "customer.Name != null" });
results = workflow.Execute(param);
```

### Or load rules from JSON

```json
{
  "description": "Customer validation",
  "rules": [
    {
      "description": "Adult check",
      "expression": "customer.Age >= 18",
      "action": "customer.Processed = true"
    }
  ]
}
```

```csharp
using RoslynRules.Json;

var workflow = JsonRuleLoader.LoadWorkflowFromFile("rules.json");

// Optional: compile now, to find mistakes before the first run
var compileParam = new RuleParameter("customer", typeof(Customer));
workflow.Compile(compileParam);

// Execute
var customer = new Customer { Name = "Alice", Age = 25 };
var param = new RuleParameter("customer", typeof(Customer), customer);
var results = workflow.Execute(param);
```

## One Parameter per Rule

A rule takes **exactly one** parameter. To use several values, make each one a property of a
class and read them in the expression through the parameter:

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

## Hot Reload

Serve rules from a file and pick up changes without restarting:

```csharp
using var reloader = WorkflowReloader.Watch(
    "rules.json",
    new RuleParameter("customer", typeof(Customer)),
    path => JsonRuleLoader.LoadWorkflowFromFile(path));

var results = reloader.Current.Execute(new RuleParameter("customer", typeof(Customer), customer));
```

If a changed file is broken, the last good rules keep running. See the [Hot Reload guide](docs/hot-reload.md).

## Native AOT

`Compile(...)` uses Roslyn, which isn't available under Native AOT. For AOT deployments, add the
opt-in **`RoslynRules.SourceGenerator`** package, declare your rules so the generator can see them at
build time, and call `BindCompiled(...)` instead of `Compile(...)`:

```csharp
// Build time: the generator reads this and emits a typed, reflection-free provider.
[assembly: RoslynRules.Generated.CompiledRule(
    "7b2e4c10-0000-0000-0000-000000000001", "c", typeof(Customer), "c.Age >= 18")]

// Run time (AOT-safe): bind the generated delegates — no Roslyn, no reflection.
var workflow = new Workflow { Rules = { new Rule(ruleId) { Expression = "c.Age >= 18" } } };
workflow.BindCompiled(new RoslynRules.Generated.CompiledRuleProvider());
var result = workflow.Execute(new RuleParameter("c", typeof(Customer), customer)).First();
```

Rules can be declared via assembly attributes, a `[RoslynRulesClass]` partial class, or JSON
`AdditionalFiles`. JIT-only APIs (`Compile`, `SnapshotManager.*Compile*`,
the instance `Rule.ValidateSemantics`) throw `AotCompatibilityException` under AOT; use `BindCompiled`
instead. `RoslynRules.AotCompatibility.IsAot` detects AOT at runtime.

See the [Native AOT guide](docs/aot.md) for all three front-ends and publishing instructions.

## What makes it different

**Not an interpreter.**
Most rules engines parse expressions into trees and walk them every execution. RoslynRules emits real C# assemblies via `Microsoft.CodeAnalysis.CSharp`. The first compile takes ~50ms. Every call after that is a direct delegate invocation — nanoseconds, not milliseconds.

**Compile once, run forever.**
The `ExpressionCompiler` caches delegates in a `ConcurrentDictionary`. Compile a rule, and you get back the same delegate on subsequent calls. No recompilation, no assembly bloat.

**Rules can depend on each other.**
Use `DependsOnRuleId` to build pipelines where a dependent rule runs after its dependency, and is skipped if that dependency fails. The dependency's `Action` mutates the shared parameter, and the dependent rule reads that value. Dependencies are validated at compile time (no missing references) and resolved with topological sorting.

```csharp
var validate = new Rule
{
    Description = "Validate",
    Expression = "customer.IsActive",
    Action = "customer.Validated = true"   // write to the shared parameter
};

var process = new Rule
{
    Description = "Process",
    DependsOnRuleId = validate.Id,         // runs after 'validate'
    Expression = "customer.Validated"      // reads what 'validate' wrote
};
```

> Expressions and actions can only reference the parameter you pass to `Compile`/`Execute`. Pass data on by changing the shared parameter object.

**Async without ceremony.**
Expressions with `await` are auto-detected and compiled to async delegates. No manual `Task` wrapping.

```csharp
new Rule
{
    Expression = "await GetPriceAsync(customer.ProductId) > 100"
};
```

**Memory-safe by design.**
Compiled assemblies live in collectible `AssemblyLoadContexts`. After 1000 compilations (configurable), the ALC unloads and a fresh one takes over. No permanent assembly accumulation in long-running apps.

## When to use it

| Scenario | Why RoslynRules |
|----------|----------------|
| Business rules that change frequently | JSON-driven, no redeploy needed |
| High-throughput validation (10K+ items/sec) | Compiled delegates, parallel execution |
| Multi-stage approval workflows | `DependsOnRuleId` with dependency resolution |
| Rules with external API calls | Native async/await support |
| Compliance/audit requirements | Per-rule logging, lifecycle events, structured results |

## Safety

RoslynRules compiles arbitrary C# expressions. By default, the compiler only references a whitelist of safe assemblies (`System.Runtime`, `System.Linq`, your app assembly). Dangerous namespaces like `System.IO` and `System.Net` are excluded.

Rules are C# code with all the rights of your app, and there is no sandbox. Only run rules from people you trust. See [SECURITY.md](SECURITY.md).

## Requirements

- .NET 10 or later
- `Microsoft.CodeAnalysis.CSharp` (pulled in via NuGet)

## License

MIT — see [LICENSE.txt](LICENSE.txt)
