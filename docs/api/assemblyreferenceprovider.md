---
layout: default
title: AssemblyReferenceProvider
parent: API Reference
nav_order: 17
---

[← Back to API Reference](../api-reference.md)

# AssemblyReferenceProvider

Controls which assemblies are available to compiled expressions, so that a rule can't use unrelated ones by accident.

You usually don't need it. Rules can always use the **type of their parameter** and the types its public members, base types and interfaces use, for example `customer.Address.Region`. Use a provider to allow other assemblies, or to block some.

```csharp
public class AssemblyReferenceProvider
```

---

## Default Behavior

The default provider includes a safe whitelist of common assemblies (`DefaultWhitelist`) and
excludes a set of known dangerous assemblies (`KnownDangerousAssemblies`). Matching is a
case-insensitive substring (`Contains`) match against each loaded assembly's name. Assemblies listed
by their full name are loaded when a rule is compiled, so rules don't depend on what the app used before.

**Included by default (`DefaultWhitelist`):**
- `System.Runtime`
- `System.Private.CoreLib`
- `mscorlib`
- `netstandard`
- `System.Core`
- `System.Linq`
- `System.Linq.Expressions`
- `System.Collections`
- `System.Text.Json`
- `System.Text.RegularExpressions`
- `System.ComponentModel.Annotations`
- `RoslynRules`
- `Microsoft.Extensions.Logging.Abstractions`
- `Microsoft.CodeAnalysis`
- `Microsoft.CodeAnalysis.CSharp`
- `Microsoft.CSharp`
- `Microsoft.CodeAnalysis.CSharp.Scripting`

**Excluded (`KnownDangerousAssemblies`, blocked even when the parameter exposes one of their types):**
- `System.IO` — file system access
- `System.IO.FileSystem` — file system access
- `System.Diagnostics.Process` — process execution
- `System.Net.Http` — network access
- `System.Net.Sockets` — network access
- `System.Net.Security` — network access
- `System.Security.Cryptography` — cryptography
- `System.Reflection.Emit` — runtime code generation
- `System.Runtime.Loader` — assembly loading
- `System.Data.SqlClient` — database access
- `System.Data.OleDb` — database access
- `System.Data.Odbc` — database access
- `Microsoft.Win32.Registry` — registry access

---

## Custom Provider

```csharp
var provider = new AssemblyReferenceProvider();
provider.AllowAssembly("MyCompany.Helpers"); // not needed for the parameter's own type

var del = compiler.Compile<Func<Customer, bool>>(
    "MyCompany.Helpers.Names.IsValid(customer.Name)",
    new[] { "customer" },
    referenceProvider: provider
);
```

---

## Security Note

This is not a sandbox. Rules can reach files, processes and reflection through the core of .NET, whatever the lists say. Only run rules from people you trust. See [Security](../security.md).

---

## Related

- [ExpressionCompiler](expressioncompiler.md) — Uses provider
- [Security](../security.md) — Security guide
