# RoslynRules.SourceGenerator

A build-time **source generator** for [RoslynRules](https://github.com/asulwer/RoslynRules) that
emits pre-compiled rule delegates so rules execute under **Native AOT** with **no runtime Roslyn
compilation** and no reflection.

It gathers rule definitions from three front-ends and produces a single
`RoslynRules.Generated.CompiledRuleProvider : ICompiledRuleProvider`, which you hand to
`Workflow.BindCompiled(...)` in place of `Compile(...)`, or to `Compile(...)` itself to have the rest compiled at runtime:

1. **Assembly attributes** — `[assembly: CompiledRule(id, parameterName, parameterType, expression)]`
2. **Partial rules class** — a `[RoslynRulesClass]` partial class with `[Rule]` partial methods
3. **JSON files** — rule-definition files listed as `AdditionalFiles`

This is an opt-in package: add a reference only in projects that need the AOT path.

```xml
<PackageReference Include="RoslynRules.SourceGenerator" Version="x.y.z"
                  PrivateAssets="all" />
```

Rules can use one parameter or several. For several, use `CompiledRule(id, parameterNames, parameterTypes, expression)`, a
partial method with several parameters, or a list called `parameters` in the JSON file.
