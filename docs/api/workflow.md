---
layout: default
title: Workflow
parent: API Reference
nav_order: 2
---

[← Back to API Reference](../api-reference.md)

# Workflow

Container for rules. Rules only run inside a workflow, which compiles, validates and runs them.

```csharp
public class Workflow : IRuleEngine
```

---

## Properties

| Property | Type | Description |
|----------|------|-------------|
| `Id` | `Guid` | Unique identifier |
| `Description` | `string` | Human-readable purpose |
| `IsActive` | `bool` | When `false`, no rule runs |
| `Rules` | `IList<Rule>` | Top-level rules. A rule can only be in one workflow; remove it before adding it to another. Assigning a list copies it |

---

## Methods

### `Validate()` / `ValidateAll()`

Validates all rules and checks workflow consistency.

```csharp
workflow.Validate();     // Throws on errors
workflow.ValidateAll();  // Returns ValidationError[]
```

### `Execute(Guid ruleId, RuleParameter)` / `ExecuteAsync(Guid ruleId, RuleParameter, CancellationToken = default)`

Runs one rule and returns its result.

```csharp
RuleResult result = workflow.Execute(ruleId, parameter);
```

- Its child rules run as usual. No other rules run, except the rule it depends on, which runs **first**. If that does not succeed, the requested rule is skipped, as in a full run. If that rule is inside another one, the outer rule runs as a whole.
- If the rule, its parent or the workflow is switched off, nothing runs, and `Success` and `IsActive` are both `false`.
- Child rules can be run by id too. Their parent is not checked.
- An id that is not in the workflow throws `RuleNotFoundException`. Ids must be unique across all rules, including child rules.

### `Compile(RuleParameter, ...)`

**Optional.** A run compiles whatever is new or changed. Call `Compile` to find mistakes early, to make the first run faster, or when rules need more than the defaults:

```csharp
workflow.Compile(
    new RuleParameter("customer", typeof(Customer)), // only the name and type matter
    additionalNamespaces: new[] { "MyApp.Models" },
    referenceProvider: references,   // the assemblies rules can use
    ruleProvider: provider,          // build-time code; rules it does not cover are compiled
    compiler: sharedCompiler);       // share compiled rules between workflows
```

- Throws `RuleCompilationException`, with the rule's id and description, if an active rule does not compile. Rules that are switched off are not compiled.
- The settings are kept for rules you edit later, until the next call.
- All runs use the same parameter names and types. Without `Compile`, the first run decides them; call `Compile` to change them.
- For several parameters, pass a list to `Compile` and to the methods below. See [Several Parameters](ruleparameter.md#several-parameters).
- A shared `ExpressionCompiler` belongs to you; the workflow never clears it. It only recognizes a rule again if you also pass the same `AssemblyReferenceProvider` instance.

### `BindCompiled(ICompiledRuleProvider)`

Uses rules that were compiled at build time. See [Native AOT](../aot.md).

### `Execute(RuleParameter)`

Sequential execution in priority order.

```csharp
var results = workflow.Execute(parameter);
```

### `ExecuteParallel(RuleParameter)`

Parallel execution. Rules with dependencies execute after their dependencies complete, and are skipped if a dependency does not succeed.

```csharp
var results = workflow.ExecuteParallel(parameter);
```

### `ExecuteAsync(RuleParameter, CancellationToken = default)`

Async streaming with cancellation support.

```csharp
await foreach (var result in workflow.ExecuteAsync(parameter, cts.Token))
{
    if (!result.Success) break; // Short-circuit
}
```

### `ExecuteParallelAsync(RuleParameter, CancellationToken = default)`

Parallel async execution.

```csharp
var results = await workflow.ExecuteParallelAsync(parameter, cts.Token);
```

### `ExecuteBufferedAsync(RuleParameter, int bufferSize = 10, CancellationToken = default)`

Chunked streaming for large rule sets.

```csharp
await foreach (var chunk in workflow.ExecuteBufferedAsync(parameter, bufferSize: 10))
{
    ProcessBatch(chunk);
}
```

---

## Editing Rules

You can add, remove and edit rules at any time, also while other threads are running the workflow:

```csharp
rule.Expression = "customer.Age >= 21";
workflow.Rules.Add(anotherRule);

var results = workflow.Execute(parameter); // compiles what changed, then runs
```

- Runs in progress finish with the rules they started with.
- If an edited rule does not compile, the next run throws `RuleCompilationException` and **no rule runs** until it is fixed.
- To change several rules at once, or to try an edit before using it, build a new `Workflow`, call `Compile` on it, and then replace the old one. [Hot reload](../hot-reload.md) does this for rules files.

---

## Execution Modes Comparison

| Mode | Use Case | Overhead |
|------|----------|----------|
| `Execute` | Default, predictable order | Lowest |
| `ExecuteParallel` | CPU-intensive rules, many independent rules | Medium (thread scheduling) |
| `ExecuteAsync` | Async I/O in rules, streaming results | Low |
| `ExecuteParallelAsync` | Async + parallel combined | Highest |
| `ExecuteBufferedAsync` | Large rule sets, chunked processing | Low |

All of them return results in the order the rules run: dependencies first, then by priority.

**Cancelling** stops a run before the next child rule, expression or action, and throws `OperationCanceledException`. Code that is already running is not interrupted, except that the caller stops waiting for rules with a `Timeout`.

**Desktop apps:** rules with `await` continue on a background thread, and so do their `OnRuleExecuted` handlers. Switch to the UI thread yourself before you update the user interface from a handler.

---

## Related

- [Rule](rule.md) — Individual rule API
- [IRuleEngine](iruleengine.md) — Abstraction interface
