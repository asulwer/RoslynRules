---
layout: default
title: Snapshots
nav_order: 5
---

# Snapshots

A snapshot is an immutable copy of a workflow's **definition**: its rules, expressions, versions and settings. Use snapshots to store, version or transfer rules.

> A snapshot does **not** contain compiled code. A restored workflow must be compiled before it can run, or bound with `BindCompiled` under [Native AOT](aot.md).

## Save and load

```csharp
using RoslynRules.Models;
using RoslynRules.Snapshots;
using RoslynRules.Json; // or RoslynRules.Xml

var serializer = new JsonSnapshotSerializer(); // or XmlSnapshotSerializer

// Save. The workflow does not need to be compiled.
var snapshot = WorkflowSnapshot.FromWorkflow(workflow);
SnapshotManager.SaveSnapshot(snapshot, serializer, "orders.snapshot.json");

// Load and run
var loaded = SnapshotManager.LoadSnapshot(serializer, "orders.snapshot.json");
var restored = SnapshotManager.RestoreWorkflow(loaded);
restored.Compile(new RuleParameter("order", typeof(Order)));

var results = restored.Execute(new RuleParameter("order", typeof(Order), order));
```

To store a workflow only if it compiles, use `SnapshotManager.CompileAndSnapshot`. `SnapshotManager.RestoreAndCompile` restores and compiles in one step. Both need JIT.

## Under Native AOT

Saving, loading and restoring snapshots all work under AOT, but compiling does not. Compile the rules at build time with the source generator, then bind them to the restored workflow. Snapshots preserve rule `Id`s, which is how the two are matched:

```csharp
var restored = SnapshotManager.RestoreWorkflow(SnapshotManager.LoadSnapshot(serializer, "orders.snapshot.json"));
restored.BindCompiled(new RoslynRules.Generated.CompiledRuleProvider());
```

What runs is the rule that was compiled into the application. Changing an expression in the snapshot has no effect until you rebuild. See [Native AOT](aot.md).

## Checking versions

```csharp
if (!loaded.Version.IsCompatibleWith(expectedVersion))
    throw new InvalidOperationException("Snapshot version mismatch");
```

## Troubleshooting

**`NotCompiledException` when executing a restored workflow:** call `Compile`, or `BindCompiled` under AOT, before `Execute`.

**`AotCompatibilityException`:** something called a compiling API under AOT. Use `BindCompiled` instead.

## See Also

- [Native AOT](aot.md)
- [Hot Reload](hot-reload.md) — Pick up rule changes in a running JIT application
