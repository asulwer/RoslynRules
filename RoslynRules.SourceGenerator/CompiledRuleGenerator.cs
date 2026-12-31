using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using RoslynRules.Compiler;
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
/// to <c>Workflow.BindCompiled</c> — no runtime Roslyn, no reflection.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class CompiledRuleGenerator : IIncrementalGenerator
{
    // The same ones that rules can use when they are compiled at runtime.
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Text;
        using System.Threading.Tasks;

        """;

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

        context.RegisterSourceOutput(jsonRules, static (spc, files) =>
        {
            foreach (var file in files)
            {
                if (file.Error is not null)
                {
                    spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.UnreadableFile,
                        Location.Create(file.Path, default, default), System.IO.Path.GetFileName(file.Path), file.Error));
                }
            }
        });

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
                foreach (var file in json)
                    all.AddRange(file.Rules);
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
            var parameters = ReadParameters(attr.ConstructorArguments[1], attr.ConstructorArguments[2]);
            var expression = attr.ConstructorArguments[3].Value as string;

            string? action = null;
            foreach (var na in attr.NamedArguments)
                if (na.Key == "Action")
                    action = na.Value.Value as string;

            builder.Add(new RuleModel(id ?? "", parameters, NullIfBlank(expression), NullIfBlank(action), "assembly [CompiledRule]"));
        }

        return builder.ToImmutable();
    }

    /// <summary>
    /// Reads one name and type, or a list of each. A missing one becomes empty, which is reported later.
    /// </summary>
    private static ParameterList ReadParameters(TypedConstant names, TypedConstant types)
    {
        static TypedConstant[] Items(TypedConstant value) => value.Kind != TypedConstantKind.Array ? new[] { value }
            : value.IsNull ? Array.Empty<TypedConstant>() : value.Values.ToArray();

        var name = Items(names);
        var type = Items(types);
        return new ParameterList(Enumerable.Range(0, Math.Max(name.Length, type.Length)).Select(i => new ParameterModel(
            i < name.Length ? name[i].Value as string ?? "" : "",
            i < type.Length ? (type[i].Value as ITypeSymbol)?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) ?? "" : "")));
    }

    // ==================== Front-end B: [Rule] partial methods ====================

    private static PartialMethodRule? ExtractPartialMethodRule(GeneratorAttributeSyntaxContext ctx, System.Threading.CancellationToken ct)
    {
        if (ctx.TargetSymbol is not IMethodSymbol method)
            return null;

        // Must be a static partial method with parameters, returning bool or Task<bool>.
        if (!method.IsStatic || !method.IsPartialDefinition || method.Parameters.Length == 0 || method.Parameters.Any(p => p.RefKind != RefKind.None))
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

        var parameters = new ParameterList(method.Parameters.Select(p =>
            new ParameterModel(p.Name, p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))));

        var containing = method.ContainingType;
        var model = new RuleModel(
            id!, parameters, expression, NullIfBlank(action), "partial [Rule]",
            containing.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), isTaskBool);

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
            ReturnsTask: isTaskBool,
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
            sb.AppendLine(Usings);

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

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in group)
            {
                var r = m.Model;
                var usage = AwaitUsage.Of(r.Expression);
                var body = usage.IsAsync ? $"await global::RoslynRules.Generated.RuleResultValue.Of({r.Expression})" : $"({r.Expression})";
                sb.AppendLine($"{indent}    {m.Accessibility} static {(usage.IsAsync ? "async " : "")}partial {m.ReturnTypeFqn} {m.MethodName}({string.Join(", ", r.Parameters.Items.Select(p => $"{p.TypeFqn} {p.Name}"))}) => {body};");

                // The provider calls this code, which is here so that the rule can use the members of the class.
                if (Guid.TryParse(r.Id, out var id) && seen.Add(id.ToString("D")))
                {
                    var call = $"{m.MethodName}({string.Join(", ", r.Parameters.Items.Select((_, i) => r.Parameters.Read(i)))})";
                    AppendThunks(sb, r with { Id = id.ToString("D") }, indent + "    ",
                        expression: m.ReturnsTask ? $"(object?)await {call}" : $"(object?){call}", isExpressionAsync: m.ReturnsTask);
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

    private static JsonRules ParseJsonRules(AdditionalText text, System.Threading.CancellationToken ct)
    {
        JsonRules Unreadable(string error) => new(text.Path, ImmutableArray<RuleModel>.Empty, error);

        object? root;
        try { root = MiniJson.Parse(text.GetText(ct)?.ToString() ?? ""); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return Unreadable(ex.Message); }

        if (root is not Dictionary<string, object?> file)
            return Unreadable("it does not contain a JSON object");
        if (!file.TryGetValue("rules", out var rulesObj) || rulesObj is not List<object?> rules)
            return Unreadable("it has no list called 'rules'");

        // Workflow-level parameter schema: "parameter": { "name": "...", "type": "Ns.Type" }, or a list of
        // those called "parameters".
        ParameterList parameters;
        if (file.TryGetValue("parameters", out var listObj) && listObj is not null)
        {
            if (listObj is not List<object?> { Count: > 0 } list)
                return Unreadable("'parameters' is not a list with at least one parameter");
            if (file.TryGetValue("parameter", out var other) && other is not null)
                return Unreadable("it has both 'parameter' and 'parameters'");

            parameters = new ParameterList(list.Select(item => item is Dictionary<string, object?> p
                ? new ParameterModel(Text(p, "name") ?? "", Text(p, "type") is { } type ? Globalize(type) : "")
                : new ParameterModel("", "")));
            if (!IsValid(parameters))
                return Unreadable("each of the 'parameters' needs a name and a type, and different names");
        }
        else
        {
            var p = file.TryGetValue("parameter", out var pObj) ? pObj as Dictionary<string, object?> : null;
            parameters = new ParameterList(new[]
            {
                new ParameterModel(p is null ? "p" : Text(p, "name") ?? "p",
                    p is not null && Text(p, "type") is { } type ? Globalize(type) : "global::System.Object")
            });
        }

        var builder = ImmutableArray.CreateBuilder<RuleModel>();
        AddJsonRules(builder, rules, parameters, $"json '{System.IO.Path.GetFileName(text.Path)}'");
        return new JsonRules(text.Path, builder.ToImmutable(), null);
    }

    private static void AddJsonRules(ImmutableArray<RuleModel>.Builder builder, List<object?> rules, ParameterList parameters, string origin)
    {
        foreach (var rule in rules.OfType<Dictionary<string, object?>>())
        {
            var children = rule.TryGetValue("childRules", out var c) ? c as List<object?> : null;
            var model = new RuleModel(Text(rule, "id") ?? "", parameters, Text(rule, "expression"), Text(rule, "action"), origin);

            // A rule can have no code of its own when it only groups child rules.
            if (model.Expression is not null || model.Action is not null || children is not { Count: > 0 })
                builder.Add(model);
            if (children is not null)
                AddJsonRules(builder, children, parameters, origin);
        }
    }

    private static bool IsValid(ParameterList parameters) => parameters.Items.Length > 0 &&
        parameters.Items.All(p => !string.IsNullOrWhiteSpace(p.Name) && p.TypeFqn.Length > 0) &&
        parameters.Items.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() == parameters.Items.Length;

    private static string? Text(Dictionary<string, object?> obj, string name) =>
        obj.TryGetValue(name, out var value) ? NullIfBlank(value as string) : null;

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
            if (r.Expression is null && r.Action is null)
            {
                spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.NothingToCompile, Location.None, norm, r.Origin));
                continue;
            }
            if (!IsValid(r.Parameters))
            {
                spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidParameters, Location.None, norm, r.Origin));
                continue;
            }
            if (ExpressionChange.Find(r.Expression) is { } change)
            {
                spc.ReportDiagnostic(Diagnostic.Create(Diagnostics.ExpressionChangesValue, Location.None, norm, r.Origin, change));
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
        sb.AppendLine(Usings);
        sb.AppendLine("namespace RoslynRules.Generated");
        sb.AppendLine("{");
        sb.AppendLine("    internal static class CompiledRuleThunks");
        sb.AppendLine("    {");
        foreach (var r in emitted.Where(r => r.CodeClass is null))
        {
            var usage = AwaitUsage.Of(r.Expression);
            var value = usage.IsAsync ? $"await RuleResultValue.Of({r.Expression})" : r.Expression;
            AppendThunks(sb, r, "        ", $"(object?)(bool)({value})", usage.IsAsync);
        }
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

    /// <summary>
    /// Writes the methods the provider refers to. They take and return objects, so calling them needs no reflection.
    /// </summary>
    private static void AppendThunks(StringBuilder sb, RuleModel r, string indent, string expression, bool isExpressionAsync)
    {
        var key = Key(r.Id);
        var parameters = string.Join(" ", r.Parameters.Items.Select((p, i) => $"var {p.Name} = {r.Parameters.Read(i)};"));
        var visibility = r.CodeClass is null ? "public" : "[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)] internal";

        if (r.Expression is not null)
        {
            sb.AppendLine($"{indent}{visibility} static {(isExpressionAsync ? "async global::System.Threading.Tasks.Task<object?>" : "object?")} Expr_{key}(object? __value)");
            // In a partial class this only calls the method, which can have the same name as the parameter.
            sb.AppendLine($"{indent}{{ {(r.CodeClass is null ? parameters + " " : "")}return {expression}; }}");
        }

        if (r.Action is not null)
        {
            var usage = AwaitUsage.Of(r.Action);
            var statement = usage.IsAsync && !usage.HasOwnAwait ? $"await ({r.Action});" : $"{r.Action};";
            sb.AppendLine($"{indent}{visibility} static {(usage.IsAsync ? "async global::System.Threading.Tasks.Task<object?>" : "object?")} Act_{key}(object? __value)");
            sb.AppendLine($"{indent}{{ {parameters} {statement} return (object?)null; }}");
        }
    }

    private static void AppendProviderCase(StringBuilder sb, RuleModel r)
    {
        var key = Key(r.Id);
        var code = r.CodeClass ?? "CompiledRuleThunks";
        sb.AppendLine($"                case \"{r.Id}\":");
        sb.AppendLine("                    binding = new global::RoslynRules.Aot.CompiledRuleBinding");
        sb.AppendLine("                    {");
        var parameters = string.Join(", ", r.Parameters.Items.Select(p => $"new global::RoslynRules.Models.RuleParameter(\"{p.Name}\", typeof({p.TypeFqn}))"));
        sb.AppendLine($"                        {(r.Parameters.IsList ? $"Parameters = new[] {{ {parameters} }}" : $"Parameter = {parameters}")},");

        // The texts let the workflow notice that a rule was edited after the build.
        if (r.Expression is not null)
        {
            sb.AppendLine($"                        {(r.ReturnsTask ?? AwaitUsage.Of(r.Expression).IsAsync ? "ExpressionAsync" : "Expression")} = {code}.Expr_{key},");
            sb.AppendLine($"                        ExpressionText = {Literal(r.Expression)},");
        }
        if (r.Action is not null)
        {
            sb.AppendLine($"                        {(AwaitUsage.Of(r.Action).IsAsync ? "ActionAsync" : "Action")} = {code}.Act_{key},");
            sb.AppendLine($"                        ActionText = {Literal(r.Action)},");
        }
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

    private static string? NullIfBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}

/// <summary>
/// Whether code uses await. The same as in the runtime compiler, so that rules behave alike in both.
/// </summary>
internal readonly record struct AwaitUsage(bool IsAsync, bool HasOwnAwait)
{
    public static AwaitUsage Of(string? code)
    {
        if (code is null || !code.Contains("await"))
            return default;

        // Read as an expression first: as a statement, "a < await b" looks like the start of a generic type.
        var tree = CSharpSyntaxTree.ParseText("class C { async object M() => " + code + "\n; }");
        if (tree.GetDiagnostics().Any())
            tree = CSharpSyntaxTree.ParseText("class C { async void M() {" + code + "\n;} }");

        // The keyword also covers await foreach and await using.
        var awaits = tree.GetRoot().DescendantTokens().Where(t => t.IsKind(SyntaxKind.AwaitKeyword)).ToList();

        // An await inside a lambda belongs to that lambda. The code around it returns a task then.
        return new AwaitUsage(awaits.Count > 0,
            awaits.Exists(a => !a.Parent!.AncestorsAndSelf().Any(n => n is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)));
    }
}
