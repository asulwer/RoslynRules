---
layout: default
title: IRuleEngine
parent: API Reference
nav_order: 12
---

[← Back to API Reference](../api-reference.md)

# IRuleEngine

Abstraction for dependency injection and unit testing.

```csharp
public interface IRuleEngine
```

---

## Methods

| Method | Returns | Use Case |
|--------|---------|----------|
| `Compile(parameter, namespaces?)` | `void` | One-time compilation |
| `Execute(parameter)` | `IEnumerable<RuleResult>` | Sequential execution |
| `ExecuteAsync(parameter, ct)` | `IAsyncEnumerable<RuleResult>` | Streaming async |
| `ExecuteParallel(parameter)` | `RuleResult[]` | CPU-bound parallel |
| `ExecuteParallelAsync(parameter, ct)` | `Task<RuleResult[]>` | Async parallel |
| `Validate()` | `void` | Pre-compile validation (throws) |
| `ValidateAll()` | `ValidationError[]` | Pre-compile validation (returns) |

Every method takes a single `RuleParameter`. Wrap multiple values in a struct or class.

---

## DI Registration

```csharp
services.AddSingleton<IRuleEngine, Workflow>();
// Or
services.AddSingleton<IRuleEngine, RuleBatch>();
```

---

## Mocking with Moq

```csharp
var mock = new Mock<IRuleEngine>();
mock.Setup(x => x.Execute(It.IsAny<RuleParameter>()))
    .Returns(new[] { new RuleResult(true) });

var service = new MyService(mock.Object);
```

---

## Implementations

| Class | When to Use |
|-------|-------------|
| `Workflow` | General-purpose rule container |
| `RuleBatch` | 10+ rules with shared compilation context |

---

## Related

- [Workflow](workflow.md) — Default implementation
- [RuleBatch](rulebatch.md) — Batch implementation
