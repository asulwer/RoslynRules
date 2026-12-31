---
layout: default
title: Rule
parent: API Reference
nav_order: 1
---

[← Back to API Reference](../api-reference.md)

# Rule

An individual rule with optional boolean `Expression`, `Action`, and child rules. Evaluated bottom-up: children first, then the parent's `Expression`, then `Action`.

```csharp
public sealed class Rule
```

**Key characteristics:**
- `sealed` — cannot be subclassed
- Can be **edited at any time**; the workflow's next run uses the change
- Belongs to **one workflow** at a time
- Supports both **sync** and **async** expressions (auto-detected via `await`)

> **A rule only runs inside a workflow.** Add it to a [`Workflow`](workflow.md) and run the
> workflow, or run just this rule with `workflow.Execute(rule.Id, parameter)`. The workflow
> compiles the rule when needed.

---

## Properties

| Property | Type | Description |
|----------|------|-------------|
| `Id` | `Guid` | Unique identifier (auto-generated on construction) |
| `Description` | `string` | Human-readable purpose |
| `IsActive` | `bool` | When `false`, the rule and its child rules do not run (default: `true`) |
| `Expression` | `string` | C# boolean expression that decides whether the rule succeeds. It [can't change values](#expressions-decide-actions-change) |
| `Action` | `string` | C# code that runs when the expression is true, for changing values |
| `Priority` | `int` | Execution priority — higher values execute first (default: `0`) |
| `Timeout` | `TimeSpan?` | Per-rule execution timeout (`null` = no timeout) |
| `CacheDuration` | `TimeSpan?` | Result caching duration (`null` = disabled) |
| `DependsOnRuleId` | `Guid?` | Rule that must succeed before this one runs; otherwise this rule is skipped. Can be any rule in the workflow except a parent |
| `WorkflowId` | `Guid?` | Id of the workflow; follows `Workflow` |
| `ParentRuleId` | `Guid?` | Id of the parent rule; follows `ParentRule` |
| `ChildRules` | `IList<Rule>` | Child rules evaluated bottom-up before parent |
| `ParentRule` | `Rule?` | The rule this is a child of; set when it is added to `ChildRules` |
| `DependsOnRule` | `Rule?` | Navigation to dependency rule (EF support) |
| `Workflow` | `Workflow?` | The workflow this rule is in; set when it is added |
| `Logger` | `ILogger?` | Optional logger for structured execution events |
| `OnRuleExecuting` | `event` | Fires before execution; set `Cancel = true` to skip |
| `OnRuleExecuted` | `event` | Fires after execution with result and timing |

---

## Expressions Decide, Actions Change

An expression only decides whether a rule succeeds. Changing a value is what the action is for:

```csharp
var rule = new Rule
{
    Expression = "customer.Orders > 10",
    Action = "customer.IsVip = true"
};
```

An expression that assigns to something (`=`, `+=`, `++`, `--`, or a `ref` or `out` argument) is refused by `Validate()`, when the
rule is compiled, and by the [source generator](../aot.md). This also finds a missing `=`: `customer.IsVip = true` instead of
`customer.IsVip == true` would make every customer a VIP, and the rule would always succeed.

These are allowed, because they don't change your data:

- filling a new object: `customer.Location == new Point { X = 1 }`
- variables that the expression declares itself: `int.TryParse(customer.AgeText, out var age) && age >= 18`

RoslynRules can't see what a method does. Don't call methods that change something from an expression, such as
`customer.Tags.Remove("new")`.

---

## Methods

### `Validate(IEnumerable<Guid>? availableRuleIds)`

Checks rule structure and expression syntax before compilation. Throws on errors.

```csharp
rule.Validate(); // Throws:
                   // - RuleValidationException: empty rule
                   // - SyntaxErrorException: invalid C# syntax
                   // - RuleValidationException: the expression changes a value
```

**Parameters:**
- `availableRuleIds` — Optional set of IDs for validating `DependsOnRuleId` references

### `ValidateAll(IEnumerable<Guid>? availableRuleIds)`

Validates the rule and returns all errors without throwing.

```csharp
ValidationError[] errors = rule.ValidateAll();
if (errors.Any())
{
    foreach (var error in errors)
        Console.WriteLine($"[{error.ErrorType}] {error.Message}");
}
```

### `ClearCache()`

Removes all cached results, forcing the next evaluation to re-execute. Thread-safe.

```csharp
rule.ClearCache();  // The next run evaluates the rule again
```

### `ValidateSemantics(ExpressionCompiler, RuleParameter, string[]?)`

Performs **semantic validation** by attempting a dry-run compilation. Catches errors that syntax-only validation misses: undefined variables, missing types, incorrect method signatures.

```csharp
rule.ValidateSemantics(compiler, parameter); // or a list of parameters
```

---

### Static `ValidateSemantics(string, Type, string, string[]?)`

Validates an expression string **without creating a Rule instance**. Creates a default compiler internally.

```csharp
// With a Type
Rule.ValidateSemantics("param > 0", typeof(int));

// With custom parameter name
Rule.ValidateSemantics("customer.Age >= 18", typeof(int), "customer");
```

**Parameters:**
- `expression` — C# expression to validate
- `parameterType` — CLR type of the parameter
- `parameterName` — Parameter name used in the expression (default: `"param"`)
- `additionalNamespaces` — Optional extra namespaces

**Throws:**
- `RuleCompilationException` — Expression has semantic errors (undefined variable, missing type, etc.)
- `ArgumentException` — Expression is null or whitespace

### Static `ValidateSemantics(string, string, string, string[]?)`

Same as above, but accepts the parameter type as a **string** (full type name or alias).

```csharp
// With C# alias
Rule.ValidateSemantics("param.Length > 0", "string");

// With full type name
Rule.ValidateSemantics("param.Year > 2000", "System.DateTime");

// With custom parameter name
Rule.ValidateSemantics("age >= 18", "int", "age");
```

**Supported aliases:** `bool`, `byte`, `sbyte`, `char`, `decimal`, `double`, `float`, `int`, `uint`, `long`, `ulong`, `short`, `ushort`, `string`, `object`

**Throws:**
- `RuleCompilationException` — Expression has semantic errors
- `ArgumentException` — Expression is null/whitespace, or type name cannot be resolved

---

## Events

### `OnRuleExecuting`

Fires before a rule evaluates. Set `Cancel = true` to skip execution.

```csharp
rule.OnRuleExecuting += (sender, args) =>
{
    Console.WriteLine($"About to execute: {args.Rule.Description}");
    if (shouldSkip) { args.Cancel = true; args.CancelReason = "Skipped"; }
};
```

### `OnRuleExecuted`

Fires after a rule completes — success, failure, or cancellation.

```csharp
rule.OnRuleExecuted += (sender, args) =>
{
    Console.WriteLine($"Rule {args.Rule.Description}: {(args.Result.Success ? "PASS" : "FAIL")}");
    Console.WriteLine($"Elapsed: {args.Elapsed.TotalMilliseconds}ms");
};
```

---

## Child Rules

Child rules are evaluated **bottom-up** before the parent. The parent fails if any child fails.

```csharp
var parent = new Rule
{
    Description = "Valid adult",
    Expression = "customer.IsAdult"
};

parent.ChildRules.Add(new Rule
{
    Description = "Age check",
    Expression = "customer.Age >= 18"
});

parent.ChildRules.Add(new Rule
{
    Description = "Name check",
    Expression = "!string.IsNullOrEmpty(customer.Name)"
});

// parent succeeds only if BOTH children pass
```

---

## Related

- [Workflow](workflow.md) — Container for top-level rules
- [RuleResult](ruleresult.md) — Execution result structure
- [Lifecycle Events](lifecycle-events.md) — Event details
- [Result Caching](result-caching.md) — Caching behavior
