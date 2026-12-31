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
| `Compile(parameter, ...)` | `void` | Optional: compile before the first run |
| `Execute(ruleId, parameter)` | `RuleResult` | Run one rule. Optional for your own engines |
| `ExecuteAsync(ruleId, parameter, ct)` | `Task<RuleResult>` | Run one rule, async. Optional for your own engines |
| `Execute(parameter)` | `IEnumerable<RuleResult>` | Sequential execution |
| `ExecuteAsync(parameter, ct)` | `IAsyncEnumerable<RuleResult>` | Streaming async |
| `ExecuteParallel(parameter)` | `RuleResult[]` | CPU-bound parallel |
| `ExecuteParallelAsync(parameter, ct)` | `Task<RuleResult[]>` | Async parallel |
| `Validate()` | `void` | Pre-compile validation (throws) |
| `ValidateAll()` | `ValidationError[]` | Pre-compile validation (returns) |

Every method that compiles or runs rules takes a `RuleParameter`, or a list of them for
[several parameters](ruleparameter.md#several-parameters).

The versions with a list are optional for your own engines. If you leave them out, a list with one parameter is passed on
to the method for one parameter, and a longer one throws `NotSupportedException`.

---

## DI Registration

```csharp
services.AddSingleton<IRuleEngine, Workflow>();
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

## Related

- [Workflow](workflow.md) — The implementation
