# Changelog

All notable changes to RoslynRules will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

A release has the name of its version on NuGet: `1.0.<date>.<time>`, in UTC. Releases up to 2026.12.31-1 were named
after their date, so their version was different.

## [Unreleased]

## [2026.12.31-1] - 2026-12-31

### Changed

- **Expressions can't change values.** An expression that assigns to something (`=`, `+=`, `++`, `--`, `ref` or `out`) is refused by `Validate()`, when it is compiled and by the source generator (`RR0006`). Move the change to the action. This also finds a missing `=`, as in `customer.IsVip = true`, which changed the customer and always succeeded. Filling new objects and variables declared in the expression are still allowed

## [2026.12.31] - 2026-12-31

### Added

- **Workflows accept several parameters.** Every method that takes a `RuleParameter` also takes a list, for example `workflow.Execute([customer, total])` for the rule `customer.Age >= 18 && total > 100`. Parameters are found by name, in any order, and there is no limit of 16. Passing one parameter works as before
- `RuleExecutingEventArgs.Parameters` has all parameters. `Parameter` is the first one
- `RuleTest.WithInput` can be called once for each parameter. A second call with another name replaced the first
- The source generator supports several parameters in attributes, partial methods and JSON files, and reports invalid ones (`RR0005`)

### Changed

- Your own `IRuleEngine` keeps working without changes, but accepts only one parameter until you add the methods with a list
- `Execute(null)` and `Compile(null)` with the word `null` no longer compile, because it can now mean a parameter or a list

## [2026.12.23-3] - 2026-12-23

### Removed

- `RuleExecutionContext`, which the engine never filled in, and `RuleContext`, which apps could no longer get. Let a rule's action store its outcome in the parameter to pass it on

### Changed

- **Entity Framework: existing databases need a migration.** `RuleEntity` has a new required column `Position`, which keeps the order of rules with the same priority and of child rules. Existing rows get `0` and keep their current order
- New `RuleEntity` objects have priority `0`, like new rules. It was `50`
- Entity Framework on SQL Server stores `Timeout` and `CacheDuration` as `bigint`, because `time` ends at 24 hours. If you created these tables by hand, see the README of the package
- `Rule.Timeout` refuses negative values. Such a rule failed or never finished
- `ExecuteParallelAsync` returns results in the order the rules run, like all other methods. It returned them in the order they were added
- `ExecuteParallel` throws the same errors as `Execute`, instead of an `AggregateException` around them
- Cancelling a run stops it before the next child rule, expression or action. It only stopped between rules

### Added

- `AddOrUpdateWorkflowAsync` and `WorkflowEntity.FromDomainModel` save a workflow with Entity Framework, including the order of its rules
- The source generator compiles child rules and rules with only an action from JSON files, and reports files it can't read (`RR0003`) and rules without any code (`RR0004`). It skipped them silently
- The packages contain the code comments for IntelliSense, and symbols with links to the source code for debugging
- The file version of every DLL shows the release it belongs to. Package `1.0.261223.2344` would have `1.26.1223.2344`. It was always `1.0.0.0`
- JSON files for the source generator no longer need a `CompilerVisibleItemMetadata` line in the project. An existing one can stay

### Fixed

- The Entity Framework tables could not be created on SQL Server
- Adding a new `RuleEntity` to a workflow loaded with Entity Framework failed when saving
- A `Timeout` longer than 24 days made the methods without `async` fail and could make the async methods wait forever. It means no timeout now
- Hot reload gave up on a file that another program kept locked for more than a second
- Errors of a rule that had already timed out were reported as unhandled
- With all threads busy, the async methods could accept the result of a rule that took longer than its timeout
- Hot reload stopped working for good when the folder was replaced or the file system watcher failed, and never noticed changes on drives that send no notifications. It now starts watching again and also checks the file every five seconds
- **Loading rules from XML silently replaced values it could not read.** `IsActive="0"` switched a rule on, and a typo in `DependsOnRuleId` dropped the dependency. `0` and `1` work now, and a value that can't be read throws `FormatException` with the rule and line
- JSON validation rejected files saved by the library when a rule had no child rules, failed on a `priority` that is not a whole number, and did not check child rules completely. It also accepts rules with only an action
- Rules in a partial class can use the other members of that class
- Generated rules know the same namespaces as rules compiled at runtime
- An expression with `await` only compiled when it started with it. `(await GetScore(x)) > 3` and `x > 0 && await Check(x)` work now, and so do actions with only `await foreach` or `await using`
- `ValidateSemantics` rejected actions with `await`
- Waiting for an async method on the UI thread of a desktop app could block the app forever. After an `await`, rules and their event handlers continue on a background thread now
- A rule that timed out was missing from its `Metrics` and its log
- `RuleTest.ExpectInactive` passed for active rules
- Parameter types that are generic, nested in a generic type or arrays with several dimensions did not compile

## [2026.12.23-2] - 2026-12-23

### Breaking Changes

- **Rules only run inside a workflow.** `Rule` no longer has `Compile`, `BindCompiled`, `Execute`, `ExecuteAsync`, `ExecuteWithContext` and `ExecuteWithContextAsync`. `RuleBatch` and `CompiledWorkflow` are removed; use `Workflow`, which `WorkflowReloader.Current` and `SnapshotManager.RestoreAndCompile` now return. `RuleTemplate.Instantiate` only takes the placeholder values. See [Migration](docs/migration.md)
- **Rules are no longer locked after compiling.** They can be edited at any time, and the next run compiles what changed. If an edited rule does not compile, that run throws and no rule runs
- **A rule belongs to one workflow.** Adding it to a second one, or adding it twice, throws. `Rule.Workflow` and `Rule.ParentRule` are set automatically, also for rules loaded with Entity Framework, and can no longer be set by hand
- Assigning a list to `Workflow.Rules` or `Rule.ChildRules` copies its rules. Rules added to that list later are ignored; add them to the property instead
- Rule ids must be unique across all rules in a workflow, including child rules and rules that are switched off
- A rule that does not compile throws `RuleCompilationException` with its id and description, instead of `TargetInvocationException`

### Added

- `Workflow.Execute(ruleId, parameter)` and `Workflow.ExecuteAsync(ruleId, parameter)` run one rule, after the rule it depends on. A rule that is switched off returns `Success = false` and `IsActive = false`
- Calling `Workflow.Compile` is now optional: a run compiles what is new or changed
- `Workflow.Compile` accepts an `ICompiledRuleProvider`, to use build-time code and compile the rest, and an `ExpressionCompiler`, to share compiled rules between workflows
- `CompiledRuleBinding.ExpressionText` and `ActionText`, filled in by the source generator

### Changed

- Updated `Microsoft.CodeAnalysis.CSharp` to 5.13.0 and `Microsoft.Extensions.Logging.Abstractions` to 10.0.16, and removed `System.ComponentModel.Annotations`, which is part of .NET
- Rules compile about twice as fast, because they share the assemblies they refer to instead of reading them again for each rule
- Running a workflow with 315 rules takes about half the time it did, because the order is only worked out when rules change. Without dependencies between rules, it also uses a small fraction of the memory

### Security

- `SECURITY.md` and the security guide said that rules cannot access files or start processes. They can: rules are C# code with all the rights of the app, and the assembly list is not a sandbox. Only run rules from people you trust

### Fixed

- **Rules can use the types of your app without setup.** A rule whose parameter type was defined in the app did not compile unless its assembly was allowed with `AssemblyReferenceProvider.AllowAssembly`. The parameter's type, and the types its public members use, now always work
- Rules did not compile at all in apps published as a single file
- `RulePredicates` and `RuleTemplate` wrote some values incorrectly: fractional numbers followed the server's culture, UTC dates were converted to local time, and `TimeSpan`, `DateTimeOffset`, combined flags and text with line breaks did not compile. A value that cannot be written into an expression now throws `ArgumentException`
- **Cached rules could return another input's result.** Tuples, public fields, `JsonElement`, dates that differ by less than a second and some lists of text were treated as equal. The result of a rule whose action changes its parameter was stored for the changed value. A value that cannot be compared reliably is no longer cached; see [Result Caching](docs/api/result-caching.md)
- `Timeout` did not work in the async methods for rules without `await`: the caller waited until the rule was done, however long that took
- **`DependsOnRuleId` works on child rules.** A child rule could run before the top-level rule it depended on, and so was not skipped when that failed. Depending on another child of the same parent was rejected. A rule can now depend on any other rule in the workflow
- A rule that depends on a missing rule made validation report a circular reference as well, and the missing rule twice
- A release could publish packages with different versions, which then depended on a version of `RoslynRules` that does not exist
- Whether a rule could use `Regex` and other allowed types depended on whether the app had already used them
- A rule whose text was edited after the build could run its old build-time code
- A rule without build-time code could succeed without its expression being checked, if it had child rules
- A rule whose action did not compile could still run and succeed
- A rule with a logger or parent rule could not be saved to JSON and loaded again
- Validation messages contained `&apos;` instead of an apostrophe

## [2026.12.23-1] - 2026-12-23

### Added

- **Hot reload.** `WorkflowReloader.Watch` (namespace `RoslynRules.HotReload`) serves a compiled workflow from a rules file and swaps in a new one when the file changes, without a restart. Executions in progress finish on the old version, and a broken file keeps the last good workflow. A file that is broken at startup throws. See [Hot Reload](docs/hot-reload.md)
- **Profiler.** `ProfilerSession.Start` (namespace `RoslynRules.Profiling`) records every rule a workflow runs, and reports self and total time per rule or a flame graph for [speedscope](https://www.speedscope.app). It covers all execution methods, and has no measurable cost when no session is active. See [Profiling](docs/profiling.md)

### Fixed

- Rules compiled with `Compile` that contain `await` were run by blocking the calling thread, even by the async methods. `ExecuteParallelAsync` and `ExecuteBufferedAsync` therefore ran them one after another, and their `Timeout` did not fire. They are now awaited and run concurrently, so rules that share a mutable parameter must be safe to run at the same time. Rules bound with `BindCompiled` were not affected
- The `Timeout` of a synchronously executed rule could fire late, or not at all, while the thread pool was busy
- Compiling a rule could stall while the thread pool was busy, because Roslyn waited for pool threads. Each rule now compiles on the calling thread, at the same speed
- The `AotCompatibilityException` message and the docs recommended running snapshots under Native AOT, which throws `NotCompiledException` because snapshots do not contain compiled code. They now point to the source generator and `BindCompiled`

## [2026.12.23] - 2026-12-23

### Breaking Changes

- **A rule is now skipped when the rule it depends on does not succeed.** Previously `DependsOnRuleId` only controlled order and the dependent always ran. A skipped rule still yields a result, with `Success = false` and the new `RuleResult.SkippedByRuleId` naming the dependency, and its own dependents are skipped in turn. Its action does not run, no lifecycle events fire, and no metrics are recorded. Applies to every `Workflow.Execute*` method. If a rule must run whatever happens to an earlier rule, remove `DependsOnRuleId` and use `Priority` to order them (this does not guarantee order in the parallel methods).

### Fixed

- `RuleContext.GetResult` returned an empty failed result instead of `null` for a rule that has not run
- `CompiledWorkflow.Compile` (and `SnapshotManager.CompileAndSnapshot` / `RestoreAndCompile`) no longer throws when the workflow contains an inactive rule
- Skipping a rule via `RuleExecutingEventArgs.Cancel` no longer caches the skip as a passing result when `CacheDuration` is set
- `OnRuleExecuted` now fires when a rule throws or times out, with `Exception` set and `Result.Success` false, as documented. Handlers that assumed they only saw completed rules should check `args.Exception`
- A synchronous rule that timed out could still raise `OnRuleExecuted` and cache its late result from the abandoned worker thread
- `RuleMetrics.AverageExecutionTimeMs` and `TotalTicks` mixed Stopwatch and `TimeSpan` ticks, over-reporting by 100x on platforms with a 1 GHz stopwatch such as Linux

## [2026.11.30-1] - 2026-11-30

### Added

- **Native AOT execution path.** Rules can now run under Native AOT with no runtime Roslyn compilation and no reflection:
  - `Workflow.BindCompiled(ICompiledRuleProvider)` / `Rule.BindCompiled(...)` populate a rule's compiled delegates from a build-time-generated provider instead of `Compile(...)`. Not gated by AOT detection.
  - New `RoslynRules.Aot` namespace: `ICompiledRuleProvider` and `CompiledRuleBinding`, backed by reflection-free `CompiledInvoker` / `CompiledAsyncInvoker` wrappers.
  - New **`RoslynRules.SourceGenerator`** package (opt-in) — a build-time generator that emits a `RoslynRules.Generated.CompiledRuleProvider` from three front-ends: assembly-level `[CompiledRule]` attributes, a `[RoslynRulesClass]` partial class with `[Rule]` partial methods, and JSON definition files listed as `AdditionalFiles` (flagged `IsRoslynRulesDefinition="true"`). Diagnostics `RR0001` (duplicate id) and `RR0002` (invalid id).
  - `RoslynRules.Aot.Sample` demonstrates the path and (in CI) publishes with `PublishAot=true` as an end-to-end gate; the `Demo` app includes a "Compiled Provider (AOT)" section.

### Breaking Changes

- **A rule now takes exactly ONE parameter.** The 1–16 multi-parameter support added in 2026.6.3 has been removed. `Compile`, `Execute`, `ExecuteParallel`, `ExecuteAsync`, `ExecuteParallelAsync`, and `ExecuteBufferedAsync` on `Rule`, `Workflow`, `RuleBatch`, `CompiledWorkflow`, and `IRuleEngine` now take a single `RuleParameter` instead of a `RuleParameter[]` / `params RuleParameter[]`. To pass multiple values, wrap them in a struct/class and pass that one object.

  ```csharp
  // Before (multi-parameter)
  workflow.Compile(new[] { new RuleParameter("x", typeof(int)), new RuleParameter("y", typeof(int)) });
  workflow.Execute(new RuleParameter("x", typeof(int), 3), new RuleParameter("y", typeof(int), 4)); // "x + y > 5"

  // After (single parameter — wrap in a type)
  public sealed class Point { public int X { get; set; } public int Y { get; set; } }
  workflow.Compile(new RuleParameter("p", typeof(Point)));
  workflow.Execute(new RuleParameter("p", typeof(Point), new Point { X = 3, Y = 4 })); // "p.X + p.Y > 5"
  ```

  Also affected: `SnapshotManager.CompileAndSnapshot` / `RestoreAndCompile`, `RuleTemplate.Instantiate`, and the instance `Rule.ValidateSemantics(compiler, …)` overload now take a single `RuleParameter`. `RuleExecutingEventArgs.Parameters` (array) is renamed to `Parameter` (single). The static `Rule.ValidateSemantics(string, …)` overloads are unchanged (already single-parameter).

### Removed

- Multi-parameter rule support and the `CompiledMultiParamDelegate` / `CompiledAsyncMultiParamDelegate` invocation types (see Breaking Changes). The removed path also relied on `Delegate.DynamicInvoke`, which is not Native-AOT-safe; single-parameter rules invoke through typed, reflection-free delegates.

## [2026.8.5] - 2026-08-05

### Changed

- Target framework moved to `net10.0` only; dropped `net8.0` and `net9.0` multi-targeting across all projects
- `LangVersion` bumped to `latest` (C# 14) for the core, Json, and Xml projects
- Upgraded Entity Framework Core (and the InMemory provider) from `9.0.18` to `10.0.10`
- Solution converted from the legacy `.sln` format to the XML-based `.slnx` format
- CI workflows (`release.yml`, `aot.yml`, `codeql-advanced.yml`) now provision the .NET 10 SDK

### Removed

- Explicit `System.Text.Json` package reference — the type is now provided by the `net10.0` shared framework (resolves `NU1510`)

## [2026.6.3] - 2026-06-03

### Added

- Multi-parameter rule support — rules now accept up to 16 parameters directly (no wrapper struct needed)
- `CompiledMultiParamDelegate` and `CompiledAsyncMultiParamDelegate` for multi-parameter invocation
- Static `Rule.ValidateSemantics(string, Type)` and `Rule.ValidateSemantics(string, string)` overloads for expression validation without creating a Rule instance
- Type alias resolution (`int`, `string`, `bool`, etc.) in static `ValidateSemantics`
- `Rule.TryGetValue<T>()` with `[MaybeNullWhen(false)]` attribute for null-safe value retrieval
- `RuleCache.TryGet()` with `[NotNullWhen(true)]` attribute for null-safe cache access
- ExpressionAssemblyLoadContext unload verification tests (8 stress/integration tests)
- Demo integration tests in `RoslynRules.Tests/Integration/` (JSON round-trip, template instantiation, workflow vs batch comparison, multi-parameter)
- Advanced documentation guides:
  - `docs/security.md` — AssemblyReferenceProvider hardening, sandboxing, input validation, security checklist
  - `docs/performance-tuning.md` — CacheDuration, Timeout, maxCompilesBeforeRecycle tuning, execution strategy selection
- Dependency chaining example in `docs/examples/index.md` — `DependsOnRuleId` + `RuleContext.GetValue<T>` pattern
- BenchmarkDotNet benchmarks for compile, execute, and cache performance
- Rule templates (`RuleTemplate`) with placeholder-based expression substitution
- `PlaceholderKind` enum supporting Type, Identifier, and Value placeholders
- Result caching (`Rule.CacheDuration`) with automatic expiration
- `Rule.ClearCache()` for manual cache invalidation
- Security policy (`SECURITY.md`) documenting expression injection risks
- Contributing guidelines (`CONTRIBUTING.md`)

### Changed

- `Workflow.Rules` is now `IReadOnlyList<Rule>` (via `ReadOnlyCollection`) after compilation; mutation throws `NotSupportedException`
- `Workflow.Compile()` sets `_isCompiled = true` after compiling all rules, locking the rules list
- Tests reorganized into categorized folders (`Compiler/`, `Core/`, `Execution/`, `Integration/`, `Models/`, `WorkflowTests/`)
- `RulesException` documented correctly as inheriting from `Exception` (not `InvalidOperationException`)

### Fixed

- `aot.yml` workflow missing explicit `permissions: contents: read` (GitHub security alert)
- `ExpressionCompiler` cache race condition (now uses `ConcurrentDictionary` with atomic `GetOrAdd`)
- `Workflow.ExecuteParallel` now respects dependency chains via `GetExecutionOrder()`
- Sync timeout implementation refactored to avoid thread-pool starvation
- `DelegateFactory` null-forgiving operators replaced with explicit null checks
- `JsonRuleLoader` reflection-based ID restoration replaced with `[JsonInclude]` attributes
- Duplicate "Result Caching" section removed from README
- Removed lingering EF Core references (`virtual` keyword, EF comments) from `Workflow.cs` and `Rule.cs`
- Removed `[NotMapped]`, `[Key]`, `[JsonInclude]`, `[JsonIgnore]` attributes from core models
- `Customer.cs` in Demo no longer references `System.ComponentModel.DataAnnotations`

## [2026.6.2-2] - 2026-06-02

### Changed

- Version bump for package release

## [2026.6.2-1] - 2026-06-02

### Changed

- `release.yml` CI workflow updated for independent package versioning

### Fixed

- NuGet package creation excludes Demo and Tests projects

## [2026.6.2] - 2026-06-02

### Added

- `RoslynRules.Json` extension package with `JsonRuleLoader`
- `RoslynRules.EntityFrameworkCore` extension package (renamed from `RoslynRules.EFCore`)
- `RuleParameter.ForCompile()` and `ForExecute()` factory methods
- Built-in rule predicates library (`RulePredicates`)
- Rule composition/template system (`RuleTemplate`, `PlaceholderKind`)
- Result caching (`Rule.CacheDuration`) with automatic expiration
- `Rule.ClearCache()` for manual cache invalidation
- `IRuleEngine` abstraction for DI and testing
- Lifecycle events (`OnRuleExecuting`, `OnRuleExecuted`)
- Per-rule timeout with `RuleTimeoutException`
- `ValidateSemantics()` for compile-time semantic validation
- `ValidateAll()` — non-throwing validation returning all errors
- `TryGetValue<T>()` on `RuleContext`
- Source Link support for debugging
- Multi-targeting `net8.0` and `net9.0`
- Comprehensive demo with 12 feature showcases

### Changed

- `RuleResult` converted from class to readonly record struct
- JSON serialization uses direct model serialization (no DTOs)
- Tests reorganized into categorized folders
- `RulesException` documented correctly as inheriting from `Exception`
- Documentation restructured with Jekyll-compatible navigation

### Fixed

- `ExpressionCompiler` cache race condition
- `RuleCache` lazy cleanup race condition
- `Workflow.ExecuteParallelAsync` dependency-level batching
- Cooperative cancellation in sync and async execution
- `CacheKeyBuilder` handling of reference types and collections
- `RulePredicates` parameter name validation
- Actions compiled as void to prevent assignment result leak
- Roslyn syntax tree for await detection
- `DependsOnRuleId` validation in `Rule.Validate()`
- `RuleContext` thread-safety with `ConcurrentDictionary`
- CompiledDelegate null-safety

## [2026.6.1] - 2026-06-01

### Added

- `AssemblyReferenceProvider` sandboxing for expression compilation
- Collectible `AssemblyLoadContext` for expression assemblies
- Assembly memory leak prevention with `Unload()` and `maxCompilesBeforeRecycle`
- AOT/trimming annotations (`RequiresUnreferencedCode`, `RequiresDynamicCode`)
- Comprehensive benchmarks (RuleResult struct vs class, compile, execute, cache)
- `.editorconfig` for consistent formatting
- Security policy (`SECURITY.md`)
- Contributing guidelines (`CONTRIBUTING.md`)

### Changed

- `Rule` and `RuleBatch` sealed (Workflow excluded for EF Core compatibility at the time)
- Target framework updated: `net8.0` and `net9.0`, dropped `netstandard2.1`
- Language version bumped to C# 12.0
- `TreatWarningsAsErrors` enabled

### Fixed

- Async deadlock prevention with `ConfigureAwait(false)`

## [2026.5.31-1] - 2026-05-31

### Fixed

- NuNet push `--skip-duplicate` flag to handle already-published packages

## [2026.5.31] - 2026-05-31

### Added

- Initial release with rule engine core
- `Rule`, `Workflow`, and `RuleBatch` models
- Roslyn-based expression compilation (`ExpressionCompiler`)
- Sync and async rule execution
- Child rule nesting with bottom-up evaluation
- Dependency chains via `DependsOnRuleId`
- Action expressions (`Rule.Action`)
- Rule validation (`Validate`, `ValidateAll`)
- Circular reference detection
- Timeout support (`Rule.Timeout`)
- Lifecycle events (`OnRuleExecuting`, `OnRuleExecuted`)
- Logging integration (`Microsoft.Extensions.Logging`)
- JSON serialization (`JsonRuleLoader`)
- Testing framework (`RuleTest`, `RuleTestSuite`)
- ExpandoObject parameter support
- Partial results (`Workflow.ExecuteBufferedAsync`)
- `IRuleEngine` abstraction

---

## Release Notes Template

```
## [X.Y.Z] - YYYY-MM-DD

### Added
- New features

### Changed
- Changes in existing functionality

### Deprecated
- Soon-to-be removed features

### Removed
- Now removed features

### Fixed
- Bug fixes

### Security
- Security-related changes
```
