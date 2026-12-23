# Security Policy

## Supported Versions

| Version | Supported          |
| ------- | ------------------ |
| latest  | :white_check_mark: |

## Reporting a Vulnerability

If you discover a security vulnerability in RoslynRules, please report it by opening a private security advisory on GitHub or emailing the maintainers directly.

Please do not open public issues for security vulnerabilities.

---

## Rules Are Code

**Only run rules written by people you trust as much as the developers of your app.** An expression or action is ordinary C#, compiled and run inside your app with all of its rights. It can read and delete files, read environment variables, open connections, and use anything your app can use:

```csharp
// This rule compiles and runs with the default settings.
new Rule { Expression = "System.IO.File.Exists(\"C:/secrets.txt\")" }
```

RoslynRules has no sandbox. In particular, none of these make untrusted rules safe:

- **`AssemblyReferenceProvider`** only decides which assemblies rules can refer to by accident or on purpose while compiling. Files, processes and reflection can be reached through the core of .NET, which every rule needs.
- **`Validate` and `ValidateSemantics`** check that a rule compiles, not what it does.
- **`Timeout`** makes the caller stop waiting. The code keeps running.

Anyone who can change your rules can run code in your app. Protect the places they come from, such as files, database tables and admin pages, like you protect the app itself.

### Rules from people you don't trust

Don't pass their text to RoslynRules. Let them choose from rules you wrote, and pass their input as data in the rule's parameter. If they really have to write expressions, use an engine with a language of its own that can't call .NET, or run RoslynRules in a separate process or container that has access to nothing important.

See the [Security Guide](docs/security.md) for examples.
