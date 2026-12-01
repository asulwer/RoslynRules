using Microsoft.CodeAnalysis;

namespace RoslynRules.SourceGenerator;

/// <summary>
/// A single compiled-rule definition gathered from a front-end (assembly attribute, partial
/// rules class, or JSON file), normalized to what the provider emitter needs.
/// </summary>
internal sealed record RuleModel(
    string Id,                 // normalized "D"-format guid
    string ParameterName,
    string ParameterTypeFqn,   // global::-qualified type name
    string Expression,
    string? Action,
    bool IsExpressionAsync,
    bool IsActionAsync,
    string Origin);            // front-end label, used in diagnostics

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
}
