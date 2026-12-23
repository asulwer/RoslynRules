---
layout: default
title: When to Use What
parent: Examples
nav_order: 10
---

[← Back to Examples Index](index.md)

# When to Use What

Choose the right tool for your rules evaluation scenario.

> **Rules only run inside a `Workflow`.** Even a single rule is added to a workflow, which
> compiles and runs it. What you choose is how to structure the rules and how to run them.

## Decision Matrix

| Scenario | Use | Not | Why |
|----------|-----|-----|-----|
| Run all rules | `workflow.Execute(parameter)` | A loop over ids | Handles order and dependencies |
| Run one of many rules | `workflow.Execute(ruleId, parameter)` | One workflow per rule | Also runs the rule it depends on |
| All parts of one check must pass | A rule with child rules | Separate rules | Stops at the first failure |
| A rule only makes sense if another passed | `DependsOnRuleId` | Checking it again | Skipped automatically |
| Rules stored in a database | `RoslynRules.EntityFrameworkCore` | Mapping `Rule` yourself | Ready-made entities |
| Rules change while the app runs | Edit the workflow, or [hot reload](../hot-reload.md) for files | Restarting | Only changed rules are compiled |
| Need streaming results | `Workflow.ExecuteAsync` | `Workflow.Execute` | Memory efficient |
| CPU-intensive expressions | `ExecuteParallel` | `Execute` | Parallel evaluation |
| Async I/O in rules | `ExecuteParallelAsync` | `Execute` | Proper async/await |
| Real-time progress | `ExecuteAsync` | `Execute` | Yield results as ready |
| Batch processing | `ExecuteBufferedAsync` | `Execute` | Fixed memory footprint |

## Single-Rule Workflow

Use when you have a single, standalone condition. The rule still lives inside a
workflow — the workflow compiles and executes it.

```csharp
// Simple validation
var workflow = new Workflow
{
    Rules = new List<Rule>
    {
        new Rule
        {
            Description = "Age check",
            Expression = "customer.Age >= 18",
            IsActive = true
        }
    }
};

workflow.Compile(parameters);
var result = workflow.Execute(parameters).First();

// result.Success tells you pass/fail
```

**When to use:**
- One-off validations
- Simple boolean checks
- A single condition that may later grow into a multi-rule workflow

## Workflow

Use when you have multiple related rules that form a cohesive unit.

```csharp
var workflow = new Workflow
{
    Description = "Customer onboarding",
    Rules = new List<Rule>
    {
        new Rule { Description = "Age", Expression = "customer.Age >= 18" },
        new Rule { Description = "Email", Expression = "customer.Email.Contains(\"@\")" },
        new Rule { Description = "Country", Expression = "customer.Country != null" }
    }
};

workflow.Validate();
workflow.Compile(parameters);
var results = workflow.Execute(parameters);
```

**When to use:**
- Multiple rules that validate the same entity
- Parent-child relationships needed
- Dependency chains (DependsOnRuleId)
- Need workflow-level activation (IsActive)
- Rules stored in database (EF navigation)

## Execution Modes

### Sequential (Execute)

```csharp
// Best for: Few rules, predictable order, low overhead
foreach (var result in workflow.Execute(parameters))
{
    Console.WriteLine($"{result.RuleDescription}: {result.Success}");
}
```

- Rules execute one at a time
- Results in priority order
- Lowest overhead
- Use when: < 10 rules, simple expressions

### Parallel (ExecuteParallel)

```csharp
// Best for: Many CPU-intensive rules
var results = workflow.ExecuteParallel(parameters);
```

- All rules execute concurrently
- Results in rule order (not completion order)
- Higher throughput for CPU-bound work
- Use when: > 10 rules, complex expressions, no dependencies

### Async Streaming (ExecuteAsync)

```csharp
// Best for: Many rules, UI updates, early exit
await foreach (var result in workflow.ExecuteAsync(parameters))
{
    UpdateUI(result);
    if (!result.Success && result.RuleDescription == "Critical")
        break;
}
```

- Results yielded as they complete
- Can break early
- Memory efficient
- Use when: > 50 rules, real-time progress, UI updates

### Parallel Async (ExecuteParallelAsync)

```csharp
// Best for: Async I/O in rules (HTTP, DB)
var results = await workflow.ExecuteParallelAsync(parameters);
```

- Concurrent async execution
- Properly awaits async expressions
- Maximum throughput for I/O-bound rules
- Use when: Rules call external APIs, database queries

### Buffered (ExecuteBufferedAsync)

```csharp
// Best for: Large rule sets, batch processing
await foreach (var chunk in workflow.ExecuteBufferedAsync(parameters, bufferSize: 100))
{
    await SaveChunkToDatabase(chunk);
}
```

- Fixed-size chunks
- Constant memory usage
- Batch operations
- Use when: > 1000 rules, batch processing

## Choosing by Rule Count

| Count | Recommended | Execution |
|-------|-------------|-----------|
| 1 | `Workflow` (one rule) | `Execute()` |
| 2-5 | `Workflow` | `Execute()` |
| 5-20 | `Workflow` | `ExecuteParallel()` |
| 20-100 | `Workflow` | `ExecuteParallel()` or `ExecuteAsync()` |
| 100-1000 | `Workflow` | `ExecuteBufferedAsync()` |
| 1000+ | `Workflow` | `ExecuteBufferedAsync()` with large buffer |

## Choosing by Workload Type

| Workload | Recommended | Why |
|----------|-------------|-----|
| Simple boolean checks | `Execute()` | Low overhead |
| CPU-intensive math | `ExecuteParallel()` | Utilize all cores |
| Database queries | `ExecuteParallelAsync()` | Async I/O throughput |
| HTTP API calls | `ExecuteParallelAsync()` | Concurrent requests |
| File processing | `ExecuteBufferedAsync()` | Memory management |
| Real-time UI | `ExecuteAsync()` | Progressive updates |

## Examples

### Example 1: Form Validation (5 rules)

```csharp
// Use Workflow + sequential execution
var workflow = new Workflow
{
    Rules = new List<Rule>
    {
        new Rule { Description = "Email", Expression = "..." },
        new Rule { Description = "Password", Expression = "..." },
        new Rule { Description = "Age", Expression = "..." },
        new Rule { Description = "Phone", Expression = "..." },
        new Rule { Description = "Terms", Expression = "..." }
    }
};

workflow.Compile(parameters);
var results = workflow.Execute(parameters); // Sequential is fine for 5 rules
```

### Example 2: Health Checks (50 rules)

```csharp
// Use Workflow + parallel async
var workflow = new Workflow();
foreach (var service in services)
{
    workflow.Rules.Add(new Rule
    {
        Description = $"{service.Name} health",
        Expression = $"await HealthClient.CheckAsync(\"{service.Url}\")"
    });
}

var results = await workflow.ExecuteParallelAsync(parameters); // Parallel async for HTTP checks
```

### Example 3: Transaction Screening (200 rules)

```csharp
// Use Workflow + buffered execution
var workflow = await LoadWorkflowFromDatabaseAsync("fraud-detection");

await foreach (var chunk in workflow.ExecuteBufferedAsync(parameters, bufferSize: 50))
{
    await ProcessFraudChunk(chunk);
}
```

### Example 4: Feature Flags (10 rules)

```csharp
// Use Workflow + sequential (flags are simple)
var workflow = new Workflow
{
    Rules = featureFlagDefinitions.Select(fd => new Rule
    {
        Description = fd.Name,
        Expression = fd.Expression,
        Action = $"user.EnableFeature(\"{fd.Name}\")"
    }).ToList()
};

workflow.Compile(parameters);
var results = workflow.Execute(parameters);
```

## See Also

- [Workflow API](../api-reference.md#workflow)
- [Performance Tuning](../performance.md)
