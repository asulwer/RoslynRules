---
layout: default
title: Migration
nav_order: 5
---

[<- Back to Documentation Index](index.md)

# Migration

## Breaking: rules only run inside a workflow

A rule can no longer be compiled or run on its own. Add it to a `Workflow`, which compiles it when needed.

| Before | Now |
|--------|-----|
| `rule.Compile(compiler, parameter)` | `workflow.Compile(parameter, compiler: compiler)`, or nothing: a run compiles what it needs |
| `rule.Execute(parameter)` | `workflow.Execute(rule.Id, parameter)` |
| `await rule.ExecuteAsync(parameter)` | `await workflow.ExecuteAsync(rule.Id, parameter)` |
| `rule.BindCompiled(provider)` | `workflow.BindCompiled(provider)`, or `workflow.Compile(parameter, ruleProvider: provider)` to compile the rest too |
| `rule.ExecuteWithContext(...)` | `DependsOnRuleId`; the workflow keeps track of the results |
| `RuleBatch` | `Workflow`; `Evaluate...` methods are called `Execute...` |
| `CompiledWorkflow`, `CompiledWorkflow.Compile(workflow, parameter)` | `Workflow`, `workflow.Compile(parameter)` |
| `template.Instantiate(values, compiler, parameter, assemblies)` | `template.Instantiate(values)`, then add the rule to a workflow |

Behavior that changed:

- **Switched-off rules do not succeed.** Running one by id returns `Success = false` and `IsActive = false`. `rule.Execute` returned `Success = true`.
- **Rules are no longer locked after compiling.** Edits take effect on the next run. If an edited rule does not compile, that run throws and no rule runs.
- **Running before `Compile` works.** It no longer throws `NotCompiledException`.
- **A rule belongs to one workflow.** Adding it to a second one, or adding it twice, throws `InvalidOperationException`. `Workflow` and `ParentRule` are set automatically and can no longer be set by hand.
- **Assigning a list to `Rules` or `ChildRules` copies it.** Rules you add to your own list afterwards are ignored; add them to `workflow.Rules` or `rule.ChildRules` instead.
- **Ids must be unique** across all rules in a workflow, including child rules and rules that are switched off.
- **Compilation errors are `RuleCompilationException`** and name the rule. They used to be a `TargetInvocationException`.
- **Edited rules do not use old build-time code.** See [Native AOT](aot.md#edited-rules).

---

## Breaking: a rule now takes exactly one parameter

A rule takes **exactly one** `RuleParameter`. The previous multi-parameter support (up to 16
parameters) has been removed. When a rule needs several values, wrap them in a small struct or
class and pass one `RuleParameter` of that type; reference the wrapper's members in the
expression.

Before (multi-parameter):
```csharp
var rule = new Rule { Expression = "price > 0 && quantity > 0" };

workflow.Compile(new[]
{
    new RuleParameter("price", typeof(decimal)),
    new RuleParameter("quantity", typeof(int))
});
```

After (single parameter + wrapper):
```csharp
public record Order(decimal Price, int Quantity);

var rule = new Rule { Expression = "order.Price > 0 && order.Quantity > 0" };

workflow.Compile(new RuleParameter("order", typeof(Order)));
```

`Compile`, `Execute`, `ExecuteAsync`, `ExecuteParallel`, `ExecuteParallelAsync`, and
`ExecuteBufferedAsync` now take a single `RuleParameter` instead of a `RuleParameter[]`.
`RuleExecutingEventArgs.Parameters` has been renamed to `Parameter` (a single `RuleParameter`).

---

## From 0.x to 1.x

### Breaking Changes

| 0.x | 1.x | Migration |
|-----|-----|-----------|
| `Rule.Id` auto-generated | `Rule.Id` still auto-generated | No change |
| One parameter per rule | One parameter per rule | Wrap multiple values in a struct/class |
| No `ValidateSemantics` | Static `ValidateSemantics` overloads | Use for input validation |
| `AssemblyReferenceProvider` basic | Whitelist + hardening | Review whitelist |

### Wrapping Multiple Values

A rule takes exactly one parameter. Wrap multiple values in a struct or class and
reference its members in the expression:

```csharp
public record Input(int A, int B);

var rule = new Rule { Expression = "input.A > input.B" };
var param = new RuleParameter("input", typeof(Input), new Input(1, 2));
```

### Static ValidateSemantics

New in 1.x — validate user input without creating a Rule:

```csharp
// Validate API input before storing
Rule.ValidateSemantics(userExpression, typeof(Customer), "customer");
```

---

## From Microsoft.RulesEngine

### Key Changes

| RulesEngine | This Engine |
|-------------|-------------|
| `new RulesEngine.RulesEngine()` | `new Workflow()` |
| `engine.ExecuteAllRulesAsync()` | `workflow.Execute()` or `workflow.ExecuteParallelAsync()` |
| `Rule.Expression` | `Rule.Expression` (same) |
| `Rule.RuleName` | `Rule.Description` |
| `Rule.SuccessEvent` | Use `Rule.Action` |
| `Rule.ErrorMessage` | Not needed — exceptions on failure |
| Multi-parameter | One parameter — wrap multiple values in a struct/class |
| `DynamicInvoke` | Typed delegates |

## Example Migration

### Before (RulesEngine)

```csharp
var rules = new[] {
    new Rule {
        RuleName = "CheckAge",
        Expression = "input1.Age >= 18"
    }
};

var engine = new RulesEngine.RulesEngine(rules);
var result = await engine.ExecuteAllRulesAsync("CheckAge", customer);
```

### After (This Engine)

```csharp
var rule = new Rule {
    Description = "CheckAge",
    Expression = "customer.Age >= 18"
};

var workflow = new Workflow {
    Rules = new List<Rule> { rule }
};

var compileParam = new RuleParameter("customer", typeof(Customer));
var executeParam = new RuleParameter("customer", typeof(Customer), customer);

workflow.Validate();
workflow.Compile(compileParam);

var results = workflow.Execute(executeParam);
```

**Tip:** You can compile without a value if you separate compilation from execution:

```csharp
// Compile at startup with a null value — the type is what matters
workflow.Compile(new RuleParameter("customer", typeof(Customer))); // value defaults to null

// Execute later with a real instance
var results = workflow.Execute(new RuleParameter("customer", typeof(Customer), customer));
```

## Breaking Changes

1. **No built-in error message** — Handle exceptions in caller
2. **Expression uses parameter name** — Not `input1`, use declared name
3. **Compiled when needed** — `Compile()` is optional, and finds mistakes before the first run

## Benefits of Migrating

| Metric | Improvement |
|--------|-------------|
| Execution speed | 10-100x faster (no System.Linq.Dynamic.Core) |
| Memory | Lower allocation |
| Thread safety | Unchangeable compiled versions, no locks |
| Validation | Catch errors before runtime |
| Async | Native async/await support |
| Single parameter | One typed parameter — wrap multiple values in a struct/class |

## License

MIT License — same permissive terms as before.
