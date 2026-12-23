---
layout: default
title: Rule Templates
parent: API Reference
nav_order: 9
---

[← Back to API Reference](../api-reference.md)

# Rule Templates

Reusable rule templates with placeholders for type-safe rule generation.

```csharp
using RoslynRules.Templates;
```

---

## RuleTemplate

```csharp
public class RuleTemplate
```

### Properties

| Property | Type | Description |
|----------|------|-------------|
| `Description` | `string` | Template description |
| `Expression` | `string` | Expression template with `{placeholder}` syntax |
| `Action` | `string` | Action template (optional) |
| `Placeholders` | `Dictionary<string, PlaceholderKind>` | Defined placeholders |

### Methods

#### `Instantiate(Dictionary<string, object>)`

Creates a `Rule` from the template with the placeholder values filled in. Add it to a workflow to run it.

```csharp
var template = new RuleTemplate
{
    Description = "Age threshold",
    Expression = "customer.Age >= {minAge}"
};
template.Placeholders.Add("minAge", PlaceholderKind.Value);

var values = new Dictionary<string, object> { ["minAge"] = 18 };
workflow.Rules.Add(template.Instantiate(values));
```

#### `ExtractPlaceholders()`

Instance method that extracts placeholder names from this template's `Expression` (no
parameters). Returns `IReadOnlyList<string>`.

```csharp
var template = new RuleTemplate
{
    Expression = "customer.Age >= {minAge} && customer.Score >= {minScore}"
};

IReadOnlyList<string> names = template.ExtractPlaceholders();
// ["minAge", "minScore"]
```

---

## PlaceholderKind

| Kind | Substitution | Example |
|------|------------|---------|
| `Value` | Quoted/escaped value | `"Alice"`, `42`, `true` |
| `Type` | Unquoted type name | `Customer`, `System.String` |
| `Identifier` | Raw text | `Name`, `Age` |

---

## Related

- [Rule](rule.md) — Produced by template instantiation
