---
layout: default
title: Exceptions
parent: API Reference
nav_order: 5
---

[← Back to API Reference](../api-reference.md)

# Exceptions

All RoslynRules exceptions inherit from `RulesException`.

```csharp
public abstract class RulesException : Exception
```

---

## Exception Hierarchy

| Exception | When Thrown |
|-----------|-------------|
| `RuleValidationException` | Rule has no Expression, Action, or active children, or its expression [changes a value](rule.md#expressions-decide-actions-change) |
| `CircularReferenceException` | A rule was added below itself, or rules depend on each other in a circle (extends `RuleValidationException`) |
| `SyntaxErrorException` | Invalid C# syntax in expression or action (extends `RuleValidationException`) |
| `RuleCompilationException` | A rule does not compile. `RuleId` says which one |
| `NotCompiledException` | A rule without an Expression, Action or child rules was run (extends `RuleCompilationException`) |
| `RuleNotFoundException` | The workflow has no rule with the id passed to `Execute` |
| `RuleTimeoutException` | Rule exceeded configured `Timeout` |
| `WorkflowException` | Workflow has no active rules |
| `DuplicateRuleIdException` | Two rules in a workflow have the same ID, at any level (extends `WorkflowException`) |
| `AotCompatibilityException` | A JIT-only API was called in an AOT/trimming environment |

---

## ValidationError

Non-throwing validation uses `ValidationError`:

```csharp
public record ValidationError(string Message, ValidationErrorType ErrorType, Guid? RuleId = null, string? RuleDescription = null);
```

**Error types:**

| Type | When |
|------|------|
| `NoActiveRules` | Workflow has no active rules |
| `EmptyRule` | Rule has no Expression, Action, or active children |
| `CircularReference` | Rules wait for each other, or a rule depends on its parent |
| `SyntaxError` | Invalid C# syntax |
| `DuplicateRuleId` | Duplicate rule IDs |
| `MissingDependency` | `DependsOnRuleId` points to non-existent rule |
| `ExpressionChangesValue` | An expression assigns to something. Only an action can do that |
| `General` | Other validation failure |

---

## Usage

```csharp
var compileParam = new RuleParameter("customer", typeof(Customer));
var executeParam = new RuleParameter("customer", typeof(Customer), customer);

try
{
    workflow.Validate();
    workflow.Compile(compileParam);
    var results = workflow.Execute(executeParam);
}
catch (SyntaxErrorException ex)
{
    Console.WriteLine($"Syntax error: {ex.Message}");
}
catch (CircularReferenceException ex)
{
    Console.WriteLine($"Circular ref at rule {ex.RuleId}");
}
catch (RulesException ex)  // Catch-all for any rules error
{
    Console.WriteLine($"Rules error: {ex.Message}");
}
```

---

## Related

- [Rule.Validate()](rule.md#validate) — Validation method
- [Rule.ValidateAll()](rule.md#validateall) — Non-throwing validation
