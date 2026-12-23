using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;

namespace RoslynRules.SourceGenerator;

/// <summary>
/// Incremental source generator for RoslynRules' Native-AOT path. It gathers rule definitions
/// from (1) assembly-level <c>[CompiledRule]</c> attributes, (2) a <c>[RoslynRulesClass]</c>
/// partial class with <c>[Rule]</c> partial methods, and (3) JSON definition files listed as
/// AdditionalFiles, then emits typed, cast-based rule thunks plus a single
/// <c>RoslynRules.Generated.CompiledRuleProvider : ICompiledRuleProvider</c> that the app passes
/// to <c>Workflow.BindCompiled</c> / <c>Rule.BindCompiled</c> — no runtime Roslyn, no reflection.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class CompiledRuleGenerator : IIncrementalGenerator
{
    private const string DefinitionMetadataKey = "build_metadata.AdditionalFiles.IsRoslynRulesDefinition";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // Emit the marker attributes into the consuming compilation.
        context.RegisterPostInitializationOutput(static ctx =>
            ctx.AddSource(EmittedSources.AttributesHintName, SourceText.From(EmittedSources.Attributes, Encoding.UTF8)));

        // Front-end A: assembly-level [CompiledRule] attributes.
        var assemblyRules = context.CompilationProvider.Select(static (comp, ct) => ExtractAssemblyRules(comp, ct));

        // Front-end B: [Rule] partial methods inside [RoslynRulesClass] partial classes.
        var partialMethods = context.SyntaxProvider.ForAttributeWithMetadataName(
            EmittedSources.RuleAttributeMetadataName,
            predicate: static (node, _) => node is MethodDeclarationSyntax,
            transform: static (ctx, ct) => ExtractPartialMethodRule(ctx, ct))
            .Where(static m => m is not null)
            .Select(static (m, _) => m!)
            .Collect();

        // Front-end C: JSON definition files flagged as AdditionalFiles with IsRoslynRulesDefinition=true.
        var jsonRules = context.AdditionalTextsProvider
            .Combine(context.AnalyzerConfigOptionsProvider)
            .Where(static pair => IsRuleDefinitionFile(pair.Left, pair.Right))
            .Select(static (pair, ct) => ParseJsonRules(pair.Left, ct))
            .Collect();

        // Emit partial-method bodies (B) so the consumer's partial declarations compile.
        context.RegisterSourceOutput(partialMethods, static (spc, methods) => EmitPartialBodies(spc, methods));

        // Merge all rule models from every front-end and emit the single provider.
        var merged = assemblyRules
            .Combine(partialMethods)
            .Combine(jsonRules)
            .Select(static (data, ct) =>
            {
                var ((asm, methods), json) = data;
                var all = ImmutableArray.CreateBuilder<RuleModel>();
                all.AddRange(asm);
                foreach (var m in methods)
                    all.Add(m.Model);
                foreach (var arr in json)
                    all.AddRange(arr);
                return all.ToImmutable();
            });

        context.RegisterSourceOutput(merged, static (spc, rules) => EmitProvider(spc, rules));
    }

    // ==================== Front-end A: assembly-level [CompiledRule] ====================

    private static ImmutableArray<RuleModel> ExtractAssemblyRules(Compilation compilation, System.Threading.CancellationToken ct)
    {
        var attrSymbol = compilation.GetTypeByMetadataName(EmittedSources.CompiledRuleAttributeMetadataName);
        if (attrSymbol is null)
            return ImmutableArray<RuleModel>.Empty;

        var builder = ImmutableArray.CreateBuilder<RuleModel>();

        foreach (var attr in compilation.Assembly.GetAttributes())
        {
            ct.ThrowIfCancellationRequested();

            if (!SymbolEqualityComparer.Default.Equals(attr.AttributeClass, attrSymbol))
                continue;
            if (attr.ConstructorArguments.Length < 4)
                continue;

            var id = attr.ConstructorArguments[0].Value as string;
            var paramName = attr.ConstructorArguments[1].Value as string;
            var paramType = attr.ConstructorArguments[2].Value as ITypeSymbol;
            var expression = attr.ConstructorArguments[3].Value as string;

            string? action = null;
            foreach (var na in attr.NamedArguments)
                if (na.Key == "Action")
                    action = na.Value.Value as string;

            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(paramName) ||
                paramType is null || string.IsNullOrWhiteSpace(expression))
                continue;

            var fqn = paramType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var normalizedAction = string.IsNullOrWhiteSpace(action) ? null : action;

            builder.Add(new RuleModel(
                id!, paramName!, fqn, expression!, normalizedAction,
                ContainsAwait(expression!),
                normalizedAction is not null && ContainsAwait(normalizedAction),
                "assembly [CompiledRule]"));
        }

        return builder.ToImmutable();
    }

    // ==================== Front-end B: [Rule] partial methods ====================

    private static PartialMethodRule? ExtractPartialMethodRule(GeneratorAttributeSyntaxContext ctx, System.Threading.CancellationToken ct)
    {
        if (ctx.TargetSymbol is not IMethodSymbol method)
            return null;

        // Must be a static partial method with exactly one parameter, returning bool or Task<bool>.
        if (!method.IsStatic || !method.IsPartialDefinition || method.Parameters.Length != 1)
            return null;

        var ret = method.ReturnType;
        bool isAsync = ret is INamedTypeSymbol nt && nt.IsGenericType &&
                       nt.ConstructedFrom.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
                           == "global::System.Threading.Tasks.Task<TResult>";
        bool isBool = ret.SpecialType == SpecialType.System_Boolean;
        bool isTaskBool = isAsync && ret is INamedTypeSymbol t && t.TypeArguments.Length == 1 &&
                          t.TypeArguments[0].SpecialType == SpecialType.System_Boolean;
        if (!isBool && !isTaskBool)
            return null;

        var attr = ctx.Attributes.FirstOrDefault();
        if (attr is null || attr.ConstructorArguments.Length < 2)
            return null;

        var id = attr.ConstructorArguments[0].Value as string;
        var expression = attr.ConstructorArguments[1].Value as string;
        string? action = null;
        foreach (var na in attr.NamedArguments)
            if (na.Key == "Action")
                action = na.Value.Value as string;

        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(expression))
            return null;

        var param = method.Parameters[0];
        var paramFqn = param.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var normalizedAction = string.IsNullOrWhiteSpace(action) ? null : action;

        var model = new RuleModel(
            id!, param.Name, paramFqn, expression!, normalizedAction,
            ContainsAwait(expression!),
            normalizedAction is not null && ContainsAwait(normalizedAction),
            "partial [Rule]");

        var containing = method.ContainingType;
        var ns = containing.ContainingNamespace is { IsGlobalNamespace: false } n
            ? n.ToDisplayString()
            : null;

        return new PartialMethodRule(
            Model: model,
            Namespace: ns,
            ContainingTypeKeyword: containing.IsValueType ? "struct" : "class",
            ContainingTypeName: containing.Name,
            IsContainingTypeStatic: containing.IsStatic,
            Accessibility: AccessibilityKeyword(method.DeclaredAccessibility),
            ReturnTypeFqn: ret.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            MethodName: method.Name);
    }

    private static void EmitPartialBodies(SourceProductionContext spc, ImmutableArray<PartialMethodRule> methods)
    {
        if (methods.IsDefaultOrEmpty)
            return;

        // Group by (namespace, containing type) so each partial type is emitted once.
        foreach (var group in methods.GroupBy(m => (m.Namespace, m.ContainingTypeName, m.ContainingTypeKeyword, m.IsContainingTypeStatic)))
        {
            var sb = new StringBuilder();
            sb.AppendLine("// <auto-generated/>");
            sb.AppendLine("#nullable enable");
            sb.AppendLine("#pragma warning disable");

            var indent = "";
            if (group.Key.Namespace is not null)
            {
                sb.AppendLine($"namespace {group.Key.Namespace}");
                sb.AppendLine("{");
                indent = "    ";
            }

            var staticKw = group.Key.IsContainingTypeStatic ? "static " : "";
            sb.AppendLine($"{indent}{staticKw}partial {group.Key.ContainingTypeKeyword} {group.Key.ContainingTypeName}");
            sb.AppendLine($"{indent}{{");

            foreach (var m in group)
            {
                var r = m.Model;
                var p = r.ParameterTypeFqn;
                if (r.IsExpressionAsync)
                {
                    var body = r.Expression.TrimStart().StartsWith("await ", StringComparison.Ordinal)
                        ? r.Expression
                        : $"await ({r.Expression})";
                    sb.AppendLine($"{indent}    {m.Accessibility} static async partial {m.ReturnTypeFqn} {m.MethodName}({p} {r.ParameterName}) => {body};");
                }
                else
                {
                    sb.AppendLine($"{indent}    {m.Accessibility} static partial {m.ReturnTypeFqn} {m.MethodName}({p} {r.ParameterName}) => ({r.Expression});");
                }
            }

            sb.AppendLine($"{indent}}}");
            if (group.Key.Namespace is not null)
                sb.AppendLine("}");

            var hint = $"RoslynRules.Generated.PartialRules.{group.Key.Namespace ?? "global"}.{group.Key.ContainingTypeName}.g.cs";
            spc.AddSource(hint, SourceText.From(sb.ToString(), Encoding.UTF8));
        }
    }

    // ==================== Front-end C: JSON AdditionalFiles ====================

    private static bool IsRuleDefinitionFile(AdditionalText text, AnalyzerConfigOptionsProvider options)
    {
        var opts = options.GetOptions(text);
        return opts.TryGetValue(DefinitionMetadataKey, out var flag) &&
               flag.Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    private static ImmutableArray<RuleModel> ParseJsonRules(AdditionalText text, System.Threading.CancellationToken ct)
    {
        var content = text.GetText(ct)?.ToString();
        if (string.IsNullOrWhiteSpace(content))
            return ImmutableArray<RuleModel>.Empty;

        object? root;
        try { root = MiniJson.Parse(content!); }
        catch { return ImmutableArray<RuleModel>.Empty; }

        if (root is not Dictionary<string, object?> obj)
            return ImmutableArray<RuleModel>.Empty;

        // Workflow-level parameter schema: { "name": "...", "type": "Ns.Type" }.
        string paramName = "p";
        string paramType = "global::System.Object";
        if (obj.TryGetValue("parameter", out var pObj) && pObj is Dictionary<string, object?> p)
        {
            if (p.TryGetValue("name", out var pn) && pn is string pns && !string.IsNullOrWhiteSpace(pns))
                paramName = pns;
            if (p.TryGetValue("type", out var pt) && pt is string pts && !string.IsNullOrWhiteSpace(pts))
                paramType = Globalize(pts);
        }

        if (!obj.TryGetValue("rules", out var rulesObj) || rulesObj is not List<object?> rules)
            return ImmutableArray<RuleModel>.Empty;

        var builder = ImmutableArray.CreateBuilder<RuleModel>();
        foreach (var item in rules)
        {
            if (item is not Dictionary<string, object?> rule)
                continue;
            var id = rule.TryGetValue("id", out var idv) ? idv as string : null;
            var expression = rule.TryGetValue("expression", out var ev) ? ev as string : null;
            var action = rule.TryGetValue("action", out var av) ? av as string : null;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(expression))
                continue;

            var normalizedAction = string.IsNullOrWhiteSpace(action) ? null : action;
            builder.Add(new RuleModel(
                id!, paramName, paramType, expression!, normalizedAction,
                ContainsAwait(expression!),
                normalizedAction is not null && ContainsAwait(normalizedAction),
                $"json '{System.IO.Path.GetFileName(text.Path)}'"));
        }

        return builder.ToImmutable();
    }

    // ==================== Provider emission ====================

    private static void EmitProvider(SourceProductionContext spc, ImmutableArray<RuleModel> rules)
    {
        if (rules.IsDefaultOrEmpty)
            return;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var emitted = new List<RuleModel>(rules.Length);
        foreach (var r in rules)
        {
            if (!Guid.TryParse(r.Id, out var g))
            {
                spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidRuleId, Location.None, r.Id, r.Origin));
                continue;
            }
            var norm = g.ToString("D");
            if (!seen.Add(norm))
            {
                spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.DuplicateRuleId, Location.None, norm, r.Origin));
                continue;
            }
            emitted.Add(r with { Id = norm });
        }

        if (emitted.Count == 0)
            return;

        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine("#pragma warning disable");
        sb.AppendLine("namespace RoslynRules.Generated");
        sb.AppendLine("{");
        sb.AppendLine("    internal static class CompiledRuleThunks");
        sb.AppendLine("    {");
        foreach (var r in emitted)
            AppendThunks(sb, r);
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    /// <summary>Build-time-generated compiled rules. Pass to Workflow.BindCompiled or Workflow.Compile.</summary>");
        sb.AppendLine("    internal sealed class CompiledRuleProvider : global::RoslynRules.Aot.ICompiledRuleProvider");
        sb.AppendLine("    {");
        sb.AppendLine("        public bool TryGetBinding(global::System.Guid ruleId, [global::System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out global::RoslynRules.Aot.CompiledRuleBinding? binding)");
        sb.AppendLine("        {");
        sb.AppendLine("            switch (ruleId.ToString(\"D\"))");
        sb.AppendLine("            {");
        foreach (var r in emitted)
            AppendProviderCase(sb, r);
        sb.AppendLine("                default:");
        sb.AppendLine("                    binding = null;");
        sb.AppendLine("                    return false;");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");

        spc.AddSource("RoslynRules.Generated.CompiledRuleProvider.g.cs", SourceText.From(sb.ToString(), Encoding.UTF8));
    }

    private static void AppendThunks(StringBuilder sb, RuleModel r)
    {
        var key = Key(r.Id);
        var p = r.ParameterTypeFqn;

        var exprCore = r.IsExpressionAsync
            ? (r.Expression.TrimStart().StartsWith("await ", StringComparison.Ordinal)
                ? $"(bool)({r.Expression})"
                : $"(bool)(await ({r.Expression}))")
            : $"(bool)({r.Expression})";

        if (r.IsExpressionAsync)
            sb.AppendLine($"        public static async global::System.Threading.Tasks.Task<object?> Expr_{key}(object? v) {{ var {r.ParameterName} = ({p})v!; return (object?)({exprCore}); }}");
        else
            sb.AppendLine($"        public static object? Expr_{key}(object? v) {{ var {r.ParameterName} = ({p})v!; return (object?)({exprCore}); }}");

        if (r.Action is not null)
        {
            var actStmt = r.IsActionAsync
                ? (r.Action.TrimStart().StartsWith("await ", StringComparison.Ordinal) ? $"{r.Action};" : $"await ({r.Action});")
                : $"{r.Action};";
            if (r.IsActionAsync)
                sb.AppendLine($"        public static async global::System.Threading.Tasks.Task<object?> Act_{key}(object? v) {{ var {r.ParameterName} = ({p})v!; {actStmt} return (object?)null; }}");
            else
                sb.AppendLine($"        public static object? Act_{key}(object? v) {{ var {r.ParameterName} = ({p})v!; {actStmt} return (object?)null; }}");
        }
    }

    private static void AppendProviderCase(StringBuilder sb, RuleModel r)
    {
        var key = Key(r.Id);
        sb.AppendLine($"                case \"{r.Id}\":");
        sb.AppendLine("                    binding = new global::RoslynRules.Aot.CompiledRuleBinding");
        sb.AppendLine("                    {");
        sb.AppendLine($"                        Parameter = new global::RoslynRules.Models.RuleParameter(\"{r.ParameterName}\", typeof({r.ParameterTypeFqn})),");
        sb.AppendLine(r.IsExpressionAsync
            ? $"                        ExpressionAsync = CompiledRuleThunks.Expr_{key},"
            : $"                        Expression = CompiledRuleThunks.Expr_{key},");
        if (r.Action is not null)
            sb.AppendLine(r.IsActionAsync
                ? $"                        ActionAsync = CompiledRuleThunks.Act_{key},"
                : $"                        Action = CompiledRuleThunks.Act_{key},");
        // Lets the workflow notice that a rule was edited after the build.
        sb.AppendLine($"                        ExpressionText = {Literal(r.Expression)},");
        if (r.Action is not null)
            sb.AppendLine($"                        ActionText = {Literal(r.Action)},");
        sb.AppendLine("                    };");
        sb.AppendLine("                    return true;");
    }

    // ==================== Helpers ====================

    private static string Literal(string text) => SymbolDisplay.FormatLiteral(text, quote: true);

    private static string Key(string normalizedId) => "g" + normalizedId.Replace("-", "_");

    private static string Globalize(string typeName)
        => typeName.StartsWith("global::", StringComparison.Ordinal) ? typeName : "global::" + typeName;

    private static string AccessibilityKeyword(Accessibility a) => a switch
    {
        Accessibility.Public => "public",
        Accessibility.Internal => "internal",
        Accessibility.Private => "private",
        Accessibility.Protected => "protected",
        Accessibility.ProtectedOrInternal => "protected internal",
        Accessibility.ProtectedAndInternal => "private protected",
        _ => "private"
    };

    private static bool ContainsAwait(string code)
    {
        try
        {
            var tree = CSharpSyntaxTree.ParseText(code);
            return tree.GetRoot().DescendantNodes().OfType<AwaitExpressionSyntax>().Any();
        }
        catch
        {
            return code.Contains("await");
        }
    }
}
