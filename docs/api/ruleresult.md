---
layout: default
title: RuleResult
parent: API Reference
nav_order: 3
---

[← Back to API Reference](../api-reference.md)

# RuleResult

Immutable result from a single rule evaluation. Includes full child evaluation tree for traceability.

```csharp
public readonly record struct RuleResult
```

**Key characteristics:**
- `readonly record struct` — value-based equality, no heap allocation per result
- Contains full child evaluation tree
- Helper properties for finding failures

---

## Properties

| Property | Type | Description |
|----------|------|-------------|
| `Success` | `bool` | `true` if rule passed |
| `RuleId` | `Guid` | GUID of the evaluated rule |
| `RuleDescription` | `string` | Human-readable rule name |
| `IsActive` | `bool` | `false` when the rule is switched off. It did not run then, so `Success` is `false` too |
| `Value` | `object?` | `null`, unless the rule comes from your own `CompiledRuleBinding` that returns a value. See [Returning Values](../examples/index.md#returning-values) |
| `Exception` | `Exception?` | Exception if execution failed |
| `ChildResults` | `IReadOnlyList<RuleResult>` | Nested results from child rules |
| `SkippedByRuleId` | `Guid?` | If the rule was skipped because its dependency did not succeed, that dependency's Id |
| `FirstFailure` | `RuleResult?` | First failing child (or `null` if all passed) |
| `AllFailures` | `IEnumerable<RuleResult>` | Direct failing children (not recursive) |

---

## Usage Examples

### Basic Check

```csharp
var workflow = new Workflow { Rules = { rule } };
workflow.Compile(parameters);
var result = workflow.Execute(parameters).First();
if (!result.Success)
    Console.WriteLine($"Failed: {result.RuleDescription}");
```

### Find First Failure

```csharp
var failure = result.FirstFailure;
Console.WriteLine($"Caused by: {failure?.RuleDescription}");
```

### Iterate All Failures

```csharp
foreach (var fail in result.AllFailures)
{
    Console.WriteLine($"Failed: {fail.RuleDescription} (Id: {fail.RuleId})");
}
```

### Child Results

```csharp
foreach (var child in result.ChildResults)
{
    Console.WriteLine($"  [{child.Success}] {child.RuleDescription}");
}
```

---

## Related

- [Rule](rule.md) — Produces RuleResult
- [Testing Framework](../examples/testing-framework.md) — Testing framework assertions
