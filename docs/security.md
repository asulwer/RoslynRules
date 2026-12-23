---
layout: default
title: Security
parent: Documentation
nav_order: 7
---

[<- Back to Documentation Index](index.md)

# Security Guide

**Rules are code.** An expression or action is ordinary C# that runs inside your app with all of its rights, including access to files, the network and everything in memory. Only run rules written by people you trust as much as the developers of your app.

There is no sandbox. The assembly list of [`AssemblyReferenceProvider`](api/assemblyreferenceprovider.md) prevents accidents, not attacks: much of .NET, such as `System.IO.File` and reflection, is part of the core that every rule needs.

---

## Protect Where Rules Come From

Whoever can change a rule can run code in your app.

- **Files:** only administrators should be able to write to them. This matters most with [hot reload](hot-reload.md), which picks up changes on its own.
- **Database:** give the app read-only access to the rule tables where possible, and record who changed what. `ModifiedBy` and `ModifiedAt` are there for this.
- **Admin pages:** treat permission to edit rules like permission to deploy the app.

---

## Never Build Expressions from User Input

Text from users must stay data. Pass it in the parameter, don't put it into the expression:

```csharp
// WRONG: input like  "); System.IO.File.Delete(...  becomes part of the code
var rule = new Rule { Expression = $"customer.Name == \"{userInput}\"" };

// RIGHT: the input is a value
public record Input(Customer Customer, string ExpectedName);

var rule = new Rule { Expression = "input.Customer.Name == input.ExpectedName" };
var parameter = new RuleParameter("input", typeof(Input), new Input(customer, userInput));
```

[Rule predicates](api/rule-predicates.md) and the `Value` placeholders of [templates](api/rule-templates.md) write values safely. `Identifier` placeholders insert text as it is, so never fill them from user input.

---

## Rules from People You Don't Trust

Let them choose from rules you wrote, and pass their input as data. If they have to write expressions themselves, use an engine whose language can't call .NET, or run RoslynRules in a separate process or container that has access to nothing important. Validation, timeouts and assembly lists are not enough.

---

## Mistakes in Trusted Rules

These help against mistakes, not against attacks:

- **Check rules before saving them.** `workflow.Compile(...)` on a new workflow throws if a rule does not compile, and names the rule.
- **Limit how long callers wait** with `Timeout`. The rule can't be stopped, though: an endless loop keeps using a thread until the app ends.
- **Limit what rules refer to** with an `AssemblyReferenceProvider`, so that they don't start to depend on parts of your app they shouldn't.

---

## Related

- [AssemblyReferenceProvider](api/assemblyreferenceprovider.md)
- [Hot Reload](hot-reload.md)
- [Rule](api/rule.md) — `Timeout`
