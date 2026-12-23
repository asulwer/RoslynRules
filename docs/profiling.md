---
layout: default
title: Profiling
nav_order: 7
---

# Profiling

`ProfilerSession` records every rule a workflow runs and shows where the time went, as totals per rule or as a flame graph.

```csharp
using RoslynRules.Profiling;

using var session = ProfilerSession.Start(workflow);
workflow.Execute(parameter).ToList();   // one or many runs, any Execute* method

var report = session.Report();
foreach (var rule in report.Rules)      // slowest first
    Console.WriteLine($"{rule.Description}: self={rule.SelfMs:F2} ms, total={rule.TotalMs:F2} ms, calls={rule.Calls}");

report.WriteSpeedscope("profile.speedscope.json");
```

Open the file at [speedscope.app](https://www.speedscope.app). It is processed in your browser and not uploaded.

`Execute` runs rules as you read its results, so read them all (`ToList()`) while the session is active.

## Reading the report

- **Total** is the time a rule took including its child rules. **Self** excludes them, so it shows which rule to optimize.
- **Only child rules are nested**, because only they run inside another rule. A rule with `DependsOnRuleId` runs *after* its dependency, so it appears next to it, labelled `Offer (after Eligible)`.
- **Overlapping rules** in parallel and async runs are spread over lanes. Each lane is a separate profile in speedscope (click the lane name at the top to switch). Lanes are not threads.
- Rules that did not simply pass are labelled:

| Label | Meaning |
|-------|---------|
| `[failed]` | Evaluated, and did not succeed |
| `[threw]` | Threw an exception |
| `[timed out]` | Exceeded its `Timeout` |
| `[cached]` | A cached result was returned |
| `[cancelled]` | Cancelled by an `OnRuleExecuting` handler |
| `[skipped]` | Its dependency did not succeed |

The same information is available in code through `report.Roots`.

## Good to know

- Without a session, profiling has no measurable cost.
- A session keeps every invocation in memory. Profile a limited number of runs; don't leave it on in production.
- A workflow can have one active session at a time.
- One rule is the smallest unit. Time inside an expression cannot be broken down.
- Rules run directly with `rule.Execute(...)` or in a `RuleBatch` are not recorded.
- It works under Native AOT with `BindCompiled`.
