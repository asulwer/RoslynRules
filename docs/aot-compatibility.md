---
layout: default
title: AOT Compatibility
parent: Documentation
nav_order: 7
---

# AOT Compatibility

Rules cannot be compiled at runtime under Native AOT, because Roslyn needs dynamic code generation. Instead, compile them at build time with the `RoslynRules.SourceGenerator` package and call `BindCompiled`. The [Native AOT guide](aot.md) explains how.

## What works where

| Capability | JIT | Native AOT |
|-----------|-----|------------|
| Create workflows and rules, `Validate()` | ✅ | ✅ |
| Load rules from JSON | ✅ | ✅ with `useAot: true` |
| Save, load and restore [snapshots](snapshots.md) | ✅ | ✅ |
| `Compile()` | ✅ | ❌ Throws `AotCompatibilityException`, unless you pass a `ruleProvider` that covers all rules |
| Edit a rule's expression or action | ✅ | ❌ The next run throws `AotCompatibilityException` |
| [Hot reload](hot-reload.md) | ✅ | ❌ Throws `AotCompatibilityException` |
| `BindCompiled()` | ✅ | ✅ |
| `Execute*()` | ✅ | ✅ after `BindCompiled()` |

## Detecting AOT

```csharp
if (AotCompatibility.IsAot)
    workflow.BindCompiled(new RoslynRules.Generated.CompiledRuleProvider());
else
    workflow.Compile(new RuleParameter("customer", typeof(Customer)));
```

`BindCompiled` also works under JIT, so you can use it everywhere and skip the check.

## If you need to compile rules in production

Don't publish with AOT. A self-contained single file still needs no installed runtime and supports `Compile`:

```xml
<SelfContained>true</SelfContained>
<PublishSingleFile>true</PublishSingleFile>
```
