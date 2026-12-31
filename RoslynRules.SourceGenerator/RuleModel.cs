using Microsoft.CodeAnalysis;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace RoslynRules.SourceGenerator;

/// <summary>
/// A single compiled-rule definition gathered from a front-end (assembly attribute, partial
/// rules class, or JSON file), normalized to what the provider emitter needs.
/// </summary>
internal sealed record RuleModel(
    string Id,                 // normalized "D"-format guid
    ParameterList Parameters,
    string? Expression,
    string? Action,
    string Origin,             // front-end label, used in diagnostics
    string? CodeClass = null,  // partial class that holds the code of this rule; null for the shared one
    bool? ReturnsTask = null); // whether the method of a partial class returns a task

/// <summary>A parameter: its name and its global::-qualified type name.</summary>
internal sealed record ParameterModel(string Name, string TypeFqn);

/// <summary>
/// The parameters of a rule. Compared by content, so that the generator can tell that nothing changed.
/// </summary>
internal sealed class ParameterList(IEnumerable<ParameterModel> items) : IEquatable<ParameterList>
{
    public ParameterModel[] Items { get; } = items.ToArray();

    /// <summary>Whether the code gets one array with all values, instead of one value.</summary>
    public bool IsList => Items.Length > 1;

    /// <summary>The code that reads a parameter from what the generated method receives.</summary>
    public string Read(int index) => IsList
        ? $"({Items[index].TypeFqn})((object?[])__value!)[{index}]!"
        : $"({Items[index].TypeFqn})__value!";

    public bool Equals(ParameterList? other) => other is not null && Items.SequenceEqual(other.Items);
    public override bool Equals(object? obj) => Equals(obj as ParameterList);
    public override int GetHashCode() => Items.Aggregate(17, (hash, p) => unchecked(hash * 31 + p.GetHashCode()));
}

/// <summary>
/// A JSON definition file: its rules, or why it could not be read.
/// </summary>
internal sealed record JsonRules(string Path, ImmutableArray<RuleModel> Rules, string? Error);

/// <summary>
/// Front-end B result: a rule gathered from a [Rule] partial method, plus the metadata needed to
/// emit that method's body so the consumer's partial declaration compiles.
/// </summary>
internal sealed record PartialMethodRule(
    RuleModel Model,
    string? Namespace,
    string ContainingTypeKeyword, // "class" or "struct"
    string ContainingTypeName,
    bool IsContainingTypeStatic,
    string Accessibility,         // e.g. "public", "internal", "private"
    string ReturnTypeFqn,
    bool ReturnsTask,
    string MethodName);

internal static class Diagnostics
{
    public static readonly DiagnosticDescriptor DuplicateRuleId = new(
        id: "RR0001",
        title: "Duplicate compiled rule id",
        messageFormat: "Compiled rule id '{0}' is declared more than once ({1}); only the first is emitted",
        category: "RoslynRules.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidRuleId = new(
        id: "RR0002",
        title: "Invalid compiled rule id",
        messageFormat: "Compiled rule id '{0}' ({1}) is not a valid GUID and was skipped",
        category: "RoslynRules.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnreadableFile = new(
        id: "RR0003",
        title: "Rule definition file cannot be read",
        messageFormat: "The rule definition file '{0}' cannot be read, so none of its rules are compiled: {1}",
        category: "RoslynRules.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidParameters = new(
        id: "RR0005",
        title: "Rule parameters are not valid",
        messageFormat: "The parameters of rule '{0}' ({1}) need a name and a type each, and different names; the rule was skipped",
        category: "RoslynRules.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor ExpressionChangesValue = new(
        id: "RR0006",
        title: "Rule expression changes a value",
        messageFormat: "The expression of rule '{0}' ({1}) changes a value: '{2}'. Use == to compare, or move the change to the action.",
        category: "RoslynRules.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor NothingToCompile = new(
        id: "RR0004",
        title: "Rule has nothing to compile",
        messageFormat: "Rule '{0}' ({1}) has no expression, action or child rules and was skipped",
        category: "RoslynRules.SourceGenerator",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);
}
