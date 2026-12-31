# Native AOT

RoslynRules compiles rule expressions at runtime with Roslyn. That is powerful, but Roslyn
compilation and the reflection it depends on are **not available under Native AOT** (and are
trimmed away by aggressive trimming). For those deployments RoslynRules offers a second path:
compile the rules **at build time** with a source generator, then **bind** the generated
delegates at runtime instead of calling `Compile(...)`.

- **JIT / normal apps** — keep using `Compile(...)`. Nothing changes.
- **Native AOT apps** — add the `RoslynRules.SourceGenerator` package, declare your rules so the
  generator can see them at build time, and call `BindCompiled(...)` instead of `Compile(...)`.

No runtime Roslyn, no reflection, no runtime assembly loading.

> Rules can use one parameter or [several](api/ruleparameter.md#several-parameters). Each front-end below shows how to
> declare both.

## How it works

1. At build time the **`RoslynRules.SourceGenerator`** reads your rule definitions (from any of the
   three front-ends below) and emits:
   - typed, cast-based invoker methods compiled as ordinary C# by the AOT toolchain, and
   - one `RoslynRules.Generated.CompiledRuleProvider` that implements
     `RoslynRules.Aot.ICompiledRuleProvider`, mapping each rule's `Id` to a `CompiledRuleBinding`.
2. At runtime you build your `Workflow`/`Rule` as usual (the rule `Id` values must match the
   definitions), then call `BindCompiled` instead of `Compile`:

```csharp
var workflow = new Workflow { Rules = { new Rule(ruleId) { Expression = "c.Age >= 18" } } };

workflow.BindCompiled(new RoslynRules.Generated.CompiledRuleProvider()); // no Roslyn

var result = workflow.Execute(new RuleParameter("c", typeof(Customer), customer)).First();
```

`BindCompiled` works on JIT and AOT. Rules without matching build-time code are compiled on the next
run under JIT, and throw `AotCompatibilityException` under AOT. To bind and compile in one step, pass
the provider to `Compile`: `workflow.Compile(parameter, ruleProvider: provider)`.

### Edited rules

The generated code remembers the text it was built from. If a rule's `Expression` or `Action` is
different at runtime, for example because it was edited in a database, the old code is not used: the
rule is compiled under JIT and throws under AOT.

If you write your own `ICompiledRuleProvider`, set `ExpressionText` and `ActionText` on the binding to
get the same check. Without them your provider is trusted, until the rule is edited in memory.

### Why `Id` matters

The generated provider is keyed by rule `Id` (a GUID). The `Id` on your runtime `Rule` must equal
the `Id` in the build-time definition so `BindCompiled` can find the generated delegate. The JSON
front-end avoids any duplication because the generator and your runtime loader read the *same* file.

## Setup

Add the generator as an analyzer-only (opt-in) reference:

```xml
<PackageReference Include="RoslynRules.SourceGenerator" Version="x.y.z" PrivateAssets="all" />
```

(Within this repo, reference the project with `OutputItemType="Analyzer" ReferenceOutputAssembly="false"`.)

## Front-ends

You can declare rules for the generator in three ways; mix and match freely — they all feed the one
generated `CompiledRuleProvider`.

### 1. Assembly attributes

```csharp
[assembly: RoslynRules.Generated.CompiledRule(
    "7b2e4c10-0000-0000-0000-000000000001", // Id — must match the runtime Rule.Id
    "c",                                     // parameter name used in the expression
    typeof(Customer),                        // parameter type
    "c.Age >= 18 && c.Country == \"US\"")]   // expression
// Optional named argument: Action = "..."
```

For several parameters, give their names and their types in the same order:

```csharp
[assembly: RoslynRules.Generated.CompiledRule(
    "7b2e4c10-0000-0000-0000-000000000004",
    new[] { "c", "total" },
    new[] { typeof(Customer), typeof(decimal) },
    "c.Age >= 18 && total > 100")]
```

Repeat the attribute per rule. `typeof(Customer)` gives the generator the exact type, so the
emitted invoker casts without reflection.

### 2. Partial rules class

```csharp
[RoslynRules.Generated.RoslynRulesClass]
public static partial class EligibilityRules
{
    [RoslynRules.Generated.Rule("7b2e4c10-0000-0000-0000-000000000002", "o.Total >= 100m")]
    public static partial bool IsLargeOrder(Order o);
}
```

The generator implements the partial method body **and** registers the rule in the provider. The
method signature supplies the parameter names/types (one or several) and return type (`bool`, or `Task<bool>` for an
async rule). The generated method is also directly callable. Expressions and actions can use the other
members of the class, such as constants and private methods.

### 3. JSON definition files

Author a JSON file and list it as an `AdditionalFiles` entry flagged for the generator:

```xml
<ItemGroup>
  <AdditionalFiles Include="Rules\eligibility.json" IsRoslynRulesDefinition="true" />
</ItemGroup>
```

```json
{
  "parameter": { "name": "c", "type": "MyApp.Models.Customer" },
  "rules": [
    { "id": "7b2e4c10-0000-0000-0000-000000000003", "expression": "c.Age >= 18", "action": null }
  ]
}
```

Child rules (`childRules`) and rules with only an `action` are compiled as well.

`parameter` is workflow-level: all rules in the file use it. For several parameters, use a list called `parameters`
instead:

```json
"parameters": [
  { "name": "c", "type": "MyApp.Models.Customer" },
  { "name": "total", "type": "System.Decimal" }
]
```

`type` is a fully-qualified type name resolved in your project.
The same file can be loaded at runtime to build the `Workflow` (the extra `parameter` or `parameters` field is
ignored by the runtime loader), so the rule `Id` values line up automatically:

```csharp
var workflow = JsonRuleLoader.LoadWorkflowFromFile("eligibility.json", useAot: true);
workflow.BindCompiled(new RoslynRules.Generated.CompiledRuleProvider());
```

If the file is changed after the build, rules whose text differs are treated as
[edited rules](#edited-rules).

## Namespaces

Like at runtime, rules can use `System`, `System.Collections.Generic`, `System.Linq`, `System.Text` and
`System.Threading.Tasks` without naming them. For other namespaces, write the full type name or add a
`global using` to your project.

## Async rules

Expressions/actions that `await` are detected automatically. The generated binding uses an async
invoker, and `ExecuteAsync` awaits it genuinely (no blocking).

An action whose only `await` is inside a lambda, such as `Task.Run(async () => await Save(o))`, is awaited by the
generated code, so it must return a task. The runtime compiler starts it without waiting.

## Diagnostics

| Id | Meaning |
|----|---------|
| `RR0001` | Duplicate compiled rule `Id` — only the first is emitted. |
| `RR0002` | A rule `Id` is missing or not a valid GUID, and the rule was skipped. |
| `RR0003` | Error: a JSON definition file can't be read, so none of its rules are compiled. |
| `RR0004` | A rule has no expression, action or child rules, and was skipped. |
| `RR0005` | Error: the parameters of a rule don't each have a name and a type, or a name is used twice. |
| `RR0006` | Error: an expression [changes a value](api/rule.md#expressions-decide-actions-change), which only an action can do. |

## Publishing with Native AOT

The rule path adds no reflection or dynamic code, so a `BindCompiled`-only app publishes cleanly:

```bash
dotnet publish -c Release -r linux-x64 -p:PublishAot=true
```

Setting `<PublishAot>true</PublishAot>` also turns on the trim/AOT analyzers for ordinary builds, so
`dotnet build` flags any unsafe path early. See `RoslynRules.Aot.Sample` in the repository for a
complete, publishable example; the AOT Compatibility CI workflow publishes and runs it natively as a
gate.

## Caveat

Do not call `Compile(...)` without a provider, `SnapshotManager.CompileAndSnapshot/`
`RestoreAndCompile(...)`, or the instance `Rule.ValidateSemantics(...)` on the AOT path — those
require Roslyn and throw `AotCompatibilityException` when dynamic code is unavailable. Use
`BindCompiled` and the generator instead. Structural APIs (building rules, `Validate()`, execution)
are AOT-safe.
