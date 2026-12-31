---
layout: default
title: Hot Reload
nav_order: 6
---

# Hot Reload

`WorkflowReloader` serves a compiled workflow from a rules file and swaps in a new one when the file changes, without restarting your application.

```csharp
using RoslynRules.HotReload;
using RoslynRules.Json;

using var reloader = WorkflowReloader.Watch(
    path: "rules.json",
    parameter: new RuleParameter("customer", typeof(Customer)),
    loader: path => JsonRuleLoader.LoadWorkflowFromFile(path));

reloader.Reloaded += (_, e) => Console.WriteLine($"Now serving v{e.Workflow.Version}");
reloader.ReloadFailed += (_, e) => Console.WriteLine($"Kept the last good rules: {e.Error.Message}");

// Always returns a compiled, valid workflow
var results = reloader.Current.Execute(new RuleParameter("customer", typeof(Customer), customer));
```

## What happens on a change

1. Repeated saves within the debounce time (250 ms by default) are combined into one reload.
2. The file is loaded, validated and compiled into a **new** workflow in the background. The current one keeps serving.
3. If that succeeds, `Current` switches to the new workflow and `Reloaded` fires.
4. If anything fails, `Current` does not change and `ReloadFailed` fires. Fix the file and save again to recover.

Executions already in progress finish on the version they started with. If several calls must use the same version, read `Current` once and reuse it.

The **first** load has no earlier version to fall back on, so `Watch` throws if the file is missing or broken.

## The loader

The loader turns a file path into a `Workflow`, so any format works. It must return a new workflow each time.

Loggers, event handlers and description providers are not part of a rules file and are **not carried over** to the new workflow. Attach them in the loader:

```csharp
loader: path =>
{
    var workflow = JsonRuleLoader.LoadWorkflowFromFile(path);
    foreach (var rule in workflow.Rules)
        rule.Logger = logger;
    return workflow;
}
```

Metrics and cached results also start fresh after each reload. So do edits: changes made in code to `Current` are gone after the next reload.

## Good to know

- **Your own types:** rules can use the parameter's type and what it exposes. For other types, pass the same `additionalNamespaces` and `referenceProvider` you would pass to `Compile`.
- **Several parameters:** pass a list to `Watch`, like to `Compile`.
- **Network shares and containers:** change notifications can be missing there, for example with mounted Kubernetes ConfigMaps. Changes are still found, see [Missed Notifications](#missed-notifications). To load them at once, call `reloader.ReloadNow()`, which returns `false` if the reload failed.
- **Reload time:** each rule takes roughly 10 ms to compile, so a file with 100 rules takes about one second to take effect.
- **Memory:** old versions are freed once nothing uses them. Don't keep references to old workflows, including `WorkflowReloadedEventArgs.Previous`.
- **Event handlers** run on a background thread. Exceptions they throw are logged if you pass a `logger`, and otherwise ignored.
- **Security:** rules are compiled as trusted code. Anyone who can write to the rules file can run code in your process.
- **Native AOT:** not supported, because it needs runtime compilation. `Watch` throws `AotCompatibilityException`.

## Missed Notifications

The system does not report every change to a file: notifications can be lost on network drives, in containers and
when the whole folder is replaced. The reloader therefore also looks at the size and date of the file every five
seconds. If the file or its folder is missing, `ReloadFailed` is raised once, the last good version stays in use,
and the rules are loaded again as soon as the file is back.
