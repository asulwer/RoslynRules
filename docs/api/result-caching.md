---
layout: default
title: Result Caching
parent: API Reference
nav_order: 16
---

[← Back to API Reference](../api-reference.md)

# Result Caching (Memoization)

Cache rule evaluation results to skip redundant execution.

---

## Enabling Cache

```csharp
var rule = new Rule
{
    Description = "Complex validation",
    Expression = "ExpensiveOperation(customer)",
    CacheDuration = TimeSpan.FromMinutes(5)
};
```

**Behavior:**
- Opt-in per-rule via `CacheDuration` (`null` = disabled)
- Thread-safe via `ConcurrentDictionary`
- Lazy expiration on read
- Two parameter values only share a result when they hold **exactly the same data**: fields, properties, items and nested objects
- The result belongs to the value as it was **before** the rule ran, even if the action changes it
- Only final result cached; children evaluated independently
- Exceptions **not** cached — subsequent calls re-evaluate

---

## What Is Not Cached

Some values can't be compared reliably. The rule then runs every time, as if caching were off:

- Queries and other sequences that are not a collection yet, such as the result of `Where(...)` or `GroupBy(...)`. Call `ToList()` first
- Less common collections, such as `NameValueCollection` and `ReadOnlyDictionary`
- Objects that hold framework classes such as streams, database connections or `Lazy<T>`, or that have event handlers attached. This includes Entity Framework's lazy-loading proxies
- Under Native AOT, your own classes and structs

Making the comparison takes time for large objects. Only cache rules that take longer than that.

---

## Clearing Cache

```csharp
rule.ClearCache();  // Force next evaluation to re-run
```

---

## Recommendations

| Scenario | Duration |
|----------|----------|
| Database lookups | 30s – 5min |
| API calls | 1 – 10min |
| CPU-intensive calculations | 1 – 60min |
| Static reference data | Hours or until `ClearCache()` |

---

## Important

Enable only for **idempotent** rules — rules whose result won't change for the same input during the cache window.

---

## Related

- [Rule.CacheDuration](rule.md#properties) — Property
- [Rule.ClearCache](rule.md#clearcache) — Method
