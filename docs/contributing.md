---
layout: default
title: Contributing
nav_order: 9
---

# Contributing to RoslynRules

Thank you for your interest in contributing! This project welcomes bug reports, feature requests, documentation improvements, and code contributions.

---

## Quick Start

1. **Fork** the repository on GitHub
2. **Clone** your fork locally
3. **Turn on the commit hook**: `git config core.hooksPath .githooks`
4. **Build** the solution: `dotnet build`
5. **Create a branch**: `git checkout -b feature/my-change`
6. **Commit** with a descriptive message (see format below). The hook runs all tests first
7. **Push** and open a Pull Request

---

## Development Setup

### Requirements

- .NET 10 SDK or later
- Visual Studio 2026, VS Code, or JetBrains Rider
- PowerShell 7+ (for scripts in `/scripts`)

### Build

```bash
dotnet build --configuration Release
```

### Test

The tests run on your machine, not on GitHub. The commit hook runs all of them before each commit and
refuses the commit if anything fails. It tests exactly what you are committing, so stage everything that
belongs together. To run them yourself, use Test Explorer in Visual Studio, or:

```bash
# All tests
dotnet build --configuration Release
dotnet exec RoslynRules.Tests/bin/Release/net10.0/RoslynRules.Tests.dll

# One class
dotnet exec RoslynRules.Tests/bin/Release/net10.0/RoslynRules.Tests.dll -class "*RuleTimeoutTests"
```

### Benchmarks

```bash
dotnet run --project RoslynRules.Benchmarks --configuration Release
```

---

## Project Structure

| Directory | Contents |
|-----------|----------|
| `RoslynRules/` | Core library |
| `RoslynRules.Json/` | JSON serialization |
| `RoslynRules.Xml/` | XML serialization |
| `RoslynRules.EntityFrameworkCore/` | Storing rules with Entity Framework Core |
| `RoslynRules.SourceGenerator/` | Compiles rules at build time, for Native AOT |
| `RoslynRules.Aot.Sample/` | Small app that shows and checks Native AOT |
| `RoslynRules.Tests/` | Unit and integration tests |
| `RoslynRules.Benchmarks/` | BenchmarkDotNet suite |
| `Demo/` | Demo application |
| `docs/` | GitHub Pages documentation |

---

## Commit Message Format

Use [Conventional Commits](https://www.conventionalcommits.org/):

```
<type>(<scope>): <short description>

[optional body]

[optional footer: Fixes #123]
```

Types: `feat`, `fix`, `docs`, `test`, `perf`, `refactor`, `chore`

Examples:
```
feat(compiler): add async delegate compilation
fix(execution): handle null parameters in RuleContext
docs(api): document RuleMetrics properties
test(aot): add trim compatibility tests
```

---

## Code Style

- Follow existing formatting (4-space indentation)
- Add XML documentation for all public APIs
- Keep methods focused and under 50 lines where possible
- Use `sealed` for classes not designed for inheritance
- Run `dotnet format` before committing

---

## Testing Guidelines

### Unit Tests

- Name format: `MethodName_Scenario_ExpectedResult`
- Use xUnit facts and theories
- Assert with `FluentAssertions` where available

### Integration Tests

- Test real compilation and execution
- Use `TestCompiler.Instance` to share `ExpressionCompiler` across tests
- Clean up with `compiler.Unload()` where appropriate

### AOT Tests

- Mark AOT-requiring tests with `[RequiresUnreferencedCode]`
- Place in `RoslynRules.Tests/AotCompatibility/`

---

## Documentation

When adding or changing features:

1. Update XML docs in source code
2. Add/update markdown docs in `docs/`
3. Include Jekyll frontmatter for page navigation
4. Cross-link related pages
5. Update `CHANGELOG.md`

---

## Pull Request Process

1. Ensure all tests pass locally
2. Update docs for any API changes
3. Add CHANGELOG entry
4. Keep PRs focused — one concern per PR
5. Respond to review feedback promptly

---

## Releasing

The tag, the GitHub release, the heading in the changelog and the version on NuGet are all the same: `1.0.<date>.<time>`,
in UTC.

1. Take the current time as the version: `echo "1.0.$(date -u +%y%m%d).$((10#$(date -u +%H%M)))"`. The time has no
   leading zeros, because NuGet drops them.
2. In `CHANGELOG.md`, add a heading such as `## [1.0.270105.1430] - 2027-01-05` below `## [Unreleased]`, and merge that.
3. Tag the merge commit with the version and push the tag. The release workflow publishes all packages with it.

The workflow stops before it publishes anything if the tag is not a valid version, is in the future, or has no heading in
the changelog.

---

## Reporting Issues

When reporting bugs, include:

- .NET version (`dotnet --version`)
- RoslynRules version
- Minimal reproduction code
- Expected vs actual behavior
- Full exception stack trace (if applicable)

---

## License

By contributing, you agree that your contributions will be licensed under the MIT License.
