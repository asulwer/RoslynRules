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

## Breaking: expressions can't change values

An expression that assigns to something no longer compiles, and `Validate()` reports it. Move the change to the action:

```csharp
// Before
new Rule { Expression = "(order.Discount = order.Total * 0.1m) > 5" };

// After
new Rule
{
    Expression = "order.Total * 0.1m > 5",
    Action = "order.Discount = order.Total * 0.1m"
};
```

An action runs only when the expression is true. If the value must always change, use a rule with only an action. See
[Expressions Decide, Actions Change](api/rule.md#expressions-decide-actions-change).

---

## Several parameters

Versions from 2026.6.3 accepted up to 16 parameters, and later ones only a single `RuleParameter`. Now both work: every
method that takes a `RuleParameter` also takes a list, and the list can have any length.

```csharp
var rule = new Rule { Expression = "price > 0 && quantity > 0" };
var workflow = new Workflow { Rules = { rule } };

workflow.Compile(new[]
{
    new RuleParameter("price", typeof(decimal)),
    new RuleParameter("quantity", typeof(int))
});
```

Rules that you rewrote to use one class, such as `order.Price > 0 && order.Quantity > 0`, keep working as they are.

In an `OnRuleExecuting` handler, `Parameters` has all parameters. `Parameter` is the first one.

---

## From 0.x to 1.x

### Breaking Changes

| 0.x | 1.x | Migration |
|-----|-----|-----------|
| `Rule.Id` auto-generated | `Rule.Id` still auto-generated | No change |
| One parameter per rule | Any number of parameters | [Several parameters](#several-parameters) |
| No `ValidateSemantics` | Static `ValidateSemantics` overloads | Use for input validation |
| `AssemblyReferenceProvider` basic | Whitelist + hardening | Review whitelist |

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
| Multi-parameter | The same: `Execute(parameters)` with a list |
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
| Parameters | One, or a list of any length; checked by name and type |

## License

MIT License — same permissive terms as before.
