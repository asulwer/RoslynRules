using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using RoslynRules.Aot;
using RoslynRules.Json;
using RoslynRules.Models;
using RoslynRules.SourceGenerator;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Workflow = global::RoslynRules.Models.Workflow;

namespace RoslynRules.Tests.Aot
{
    /// <summary>
    /// Runs the source generator on small programs without any using directives, then runs the result.
    /// </summary>
    public class SourceGeneratorTests
    {
        private const string Id1 = "aaaaaaaa-0000-0000-0000-000000000001", Id2 = "aaaaaaaa-0000-0000-0000-000000000002", Id3 = "aaaaaaaa-0000-0000-0000-000000000003";

        private const string Order = """

            namespace Shop
            {
                public class Order
                {
                    public decimal Total { get; set; } = 150;
                    public string Note { get; set; } = "";
                    public System.Collections.Generic.List<int> Items { get; } = new() { 1, 2 };
                }
            }
            """;

        private sealed class JsonFile(string text, string path) : AdditionalText
        {
            public override string Path => path;
            public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
        }

        private sealed class Options(bool isMarked) : AnalyzerConfigOptionsProvider
        {
            private sealed class Values(bool isMarked) : AnalyzerConfigOptions
            {
                public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value)
                {
                    value = isMarked && key == "build_metadata.AdditionalFiles.IsRoslynRulesDefinition" ? "true" : null;
                    return value is not null;
                }
            }

            public override AnalyzerConfigOptions GlobalOptions { get; } = new Values(false);
            public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;
            public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new Values(isMarked);
        }

        private static (Diagnostic[] Diagnostics, Compilation Result) Generate(string code, string? json = null)
        {
            var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(p) == "RoslynRules.dll")
                .Select(p => MetadataReference.CreateFromFile(p));
            var parse = new CSharpParseOptions(LanguageVersion.Latest);
            var compilation = CSharpCompilation.Create("Generated" + Guid.NewGuid().ToString("N"),
                [CSharpSyntaxTree.ParseText(code + Order, parse, cancellationToken: TestContext.Current.CancellationToken)], references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

            CSharpGeneratorDriver.Create([new CompiledRuleGenerator().AsSourceGenerator()],
                    json is null ? [] : [new JsonFile(json, "C:/app/rules.json")], parse, new Options(isMarked: true))
                .RunGeneratorsAndUpdateCompilation(compilation, out var result, out var diagnostics, TestContext.Current.CancellationToken);
            return (diagnostics.ToArray(), result);
        }

        private static (ICompiledRuleProvider Provider, RuleParameter Order) Load(Compilation compilation)
        {
            using var stream = new MemoryStream();
            var result = compilation.Emit(stream);
            result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Should().BeEmpty();
            stream.Position = 0;
            var assembly = AssemblyLoadContext.Default.LoadFromStream(stream);
            var type = assembly.GetType("Shop.Order")!;
            return ((ICompiledRuleProvider)Activator.CreateInstance(assembly.GetType("RoslynRules.Generated.CompiledRuleProvider")!, nonPublic: true)!,
                new RuleParameter("o", type, Activator.CreateInstance(type)));
        }

        private static (ICompiledRuleProvider Provider, RuleParameter Order) GenerateAndLoad(string code, string? json = null)
        {
            var (diagnostics, result) = Generate(code, json);
            diagnostics.Should().BeEmpty();
            return Load(result);
        }

        private static string Declare(string id, string expression, string? action = null)
            => $"[assembly: RoslynRules.Generated.CompiledRule(\"{id}\", \"o\", typeof(Shop.Order), {SymbolDisplay.FormatLiteral(expression, true)}{(action is null ? "" : $", Action = {SymbolDisplay.FormatLiteral(action, true)}")})]\n";

        [Theory]
        [InlineData("o.Items.Any(i => i > 1)")] // System.Linq
        [InlineData("new List<int>(o.Items).Count == 2 && new StringBuilder(\"a\").Length == 1 && Math.Max(1, 2) == 2")]
        [InlineData("(await Task.FromResult(o.Total)) > 100")]
        [InlineData("o.Total > 0 && await Task.FromResult(true)")]
        [InlineData("Task.Run(async () => { await Task.Yield(); return o.Total > 0; })")]
        [InlineData("Task.Run(() => o.Total > 0, await Task.FromResult(default(System.Threading.CancellationToken)))")] // still a task
        [InlineData("o.Items.Count < await Task.FromResult(9)")]
        public async Task Expression_WorksTheSameAsAtRuntime(string expression)
        {
            var (provider, order) = GenerateAndLoad(Declare(Id1, expression));
            var bound = new Workflow { Rules = { new Rule(Guid.Parse(Id1)) { Expression = expression } } };
            bound.BindCompiled(provider);
            provider.TryGetBinding(Guid.Parse(Id1), out var binding).Should().BeTrue();
            binding!.ExpressionText.Should().Be(expression);

            (await bound.ExecuteAsync(Guid.Parse(Id1), order, TestContext.Current.CancellationToken)).Success.Should().BeTrue();

            var compiled = new Workflow { Rules = { new Rule { Expression = expression } } };
            compiled.Execute(order).Single().Success.Should().BeTrue();
        }

        [Fact]
        public async Task PartialClass_CanUseItsOwnMembers()
        {
            const string code = $$"""
                namespace Shop.Rules
                {
                    [RoslynRules.Generated.RoslynRulesClass]
                    public static partial class Checks
                    {
                        private const decimal Limit = 100m;
                        private static System.Threading.Tasks.Task<bool> Ask(Order o) => System.Threading.Tasks.Task.FromResult(o.Total > Limit);
                        private static void Mark(Order o) => o.Note += "x";

                        [RoslynRules.Generated.Rule("{{Id1}}", "o.Total >= Limit", Action = "Mark(o)")]
                        private static partial bool IsLarge(Order o);

                        [RoslynRules.Generated.Rule("{{Id2}}", "Ask(o)")]
                        public static partial System.Threading.Tasks.Task<bool> WithoutAwait(Order o);

                        [RoslynRules.Generated.Rule("{{Id3}}", "await Ask(o) && o.Total > 0")]
                        public static partial System.Threading.Tasks.Task<bool> WithAwait(Order o);

                        [RoslynRules.Generated.Rule("aaaaaaaa-0000-0000-0000-000000000004", "Ask(await System.Threading.Tasks.Task.FromResult(v))", Action = "var x = v.Total; v.Note += x > 0 ? \"y\" : \"\"")]
                        public static partial System.Threading.Tasks.Task<bool> v(Order v);
                    }
                }

                """;
            var (provider, order) = GenerateAndLoad(code);
            var workflow = new Workflow
            {
                Rules =
                {
                    new Rule(Guid.Parse(Id1)) { Expression = "o.Total >= Limit", Action = "Mark(o)" },
                    new Rule(Guid.Parse(Id2)) { Expression = "Ask(o)" },
                    new Rule(Guid.Parse(Id3)) { Expression = "await Ask(o) && o.Total > 0" }
                }
            };
            workflow.BindCompiled(provider);

            (await workflow.ExecuteParallelAsync(order, TestContext.Current.CancellationToken)).Should().OnlyContain(r => r.Success && r.Exception == null);
            order.Type.GetProperty("Note")!.GetValue(order.Value).Should().Be("x");
        }

        [Fact]
        public void JsonFile_ChildRulesAndActionsWithoutExpression_AreCompiled()
        {
            const string json = $$"""
                {
                  "description": "Checks", "parameter": { "name": "o", "type": "Shop.Order" },
                  "rules": [
                    { "id": "{{Id1}}", "description": "Group", "childRules": [
                      { "id": "{{Id2}}", "expression": "o.Total > 100", "childRules": [ { "id": "{{Id3}}", "action": "o.Note = \"checked\"" } ] } ] }
                  ]
                }
                """;
            var (provider, order) = GenerateAndLoad("", json);
            var workflow = JsonRuleLoader.DeserializeWorkflow(json);
            workflow.BindCompiled(provider);

            workflow.Execute(order).Single().Success.Should().BeTrue();
            order.Type.GetProperty("Note")!.GetValue(order.Value).Should().Be("checked");
            foreach (var id in new[] { Id2, Id3 })
                provider.TryGetBinding(Guid.Parse(id), out _).Should().BeTrue();
        }

        [Theory]
        [InlineData("{ \"rules\": [ }", "RR0003", DiagnosticSeverity.Error)]
        [InlineData("", "RR0003", DiagnosticSeverity.Error)]
        [InlineData("[]", "RR0003", DiagnosticSeverity.Error)]
        [InlineData("{", "RR0003", DiagnosticSeverity.Error)]
        [InlineData("{ \"Rules\": [] }", "RR0003", DiagnosticSeverity.Error)]
        [InlineData("{ \"rules\": [ { \"id\": \"" + Id1 + "\" } ] }", "RR0004", DiagnosticSeverity.Warning)]
        [InlineData("{ \"rules\": [ { \"id\": \"" + Id1 + "\", \"childRules\": [ { \"expression\": \"true\" } ] } ] }", "RR0002", DiagnosticSeverity.Warning)]
        public void JsonFile_WithMistakes_IsReported(string json, string expectedId, DiagnosticSeverity severity)
        {
            var diagnostic = Generate("", json).Diagnostics.Should().ContainSingle().Which;

            diagnostic.Id.Should().Be(expectedId);
            diagnostic.Severity.Should().Be(severity);
            diagnostic.GetMessage().Should().Contain("rules.json").And.NotContain("Index");
        }

        [Fact]
        public void PartialMethod_WithAnInvalidId_StillCompiles()
        {
            var (diagnostics, result) = Generate("""
                namespace Shop.Rules
                {
                    [RoslynRules.Generated.RoslynRulesClass]
                    public static partial class Checks
                    {
                        [RoslynRules.Generated.Rule("x", "await System.Threading.Tasks.Task.FromResult(true)")]
                        public static partial System.Threading.Tasks.Task<bool> Any(Order o);
                    }
                }

                """);

            diagnostics.Should().ContainSingle().Which.Id.Should().Be("RR0002");
            result.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error).Should().BeEmpty();
        }

        [Fact]
        public async Task SeveralParameters_WorkInEveryKindOfDeclaration()
        {
            const string expression = "o.Total > min && await Task.FromResult(o.Items.Any(i => i < min))", action = "o.Note += min";
            const string code = $$"""
                [assembly: RoslynRules.Generated.CompiledRule("{{Id1}}", new[] { "o", "min" }, new[] { typeof(Shop.Order), typeof(int) }, "{{expression}}", Action = "{{action}}")]
                namespace Shop.Rules
                {
                    [RoslynRules.Generated.RoslynRulesClass]
                    public static partial class Checks
                    {
                        [RoslynRules.Generated.Rule("{{Id2}}", "o.Total > min", Action = "{{action}}")]
                        public static partial bool IsLarge(Order o, int min);
                    }
                }

                """;
            const string json = $$"""
                {
                  "parameters": [ { "name": "o", "type": "Shop.Order" }, { "name": "min", "type": "System.Int32" } ],
                  "rules": [ { "id": "{{Id3}}", "expression": "o.Total > min", "action": "{{action}}" } ]
                }
                """;
            var (provider, order) = GenerateAndLoad(code, json);
            var workflow = JsonRuleLoader.DeserializeWorkflow(json);
            workflow.Rules.Add(new Rule(Guid.Parse(Id1)) { Expression = expression, Action = action });
            workflow.Rules.Add(new Rule(Guid.Parse(Id2)) { Expression = "o.Total > min", Action = action });
            workflow.BindCompiled(provider);
            foreach (var id in new[] { Id1, Id2, Id3 })
            {
                provider.TryGetBinding(Guid.Parse(id), out var binding).Should().BeTrue();
                binding!.Parameters!.Select(p => p.Name).Should().Equal("o", "min");
            }

            // In another order than they were declared in.
            RuleParameter[] input = [new("min", typeof(int), 7), order];
            (await workflow.ExecuteParallelAsync(input, TestContext.Current.CancellationToken)).Should().HaveCount(3).And.OnlyContain(r => r.Success && r.Exception == null);
            workflow.Execute(input).Should().OnlyContain(r => r.Success && r.Exception == null);
            order.Type.GetProperty("Note")!.GetValue(order.Value).Should().Be("777777");

            var incomplete = () => workflow.Execute(order).ToList();
            incomplete.Should().Throw<RoslynRules.Exceptions.RuleValidationException>().WithMessage("*'min' is missing*");
        }

        [Theory]
        [InlineData("[]")]
        [InlineData("{}")]
        [InlineData("[ { \"name\": \"a\" } ]")]
        [InlineData("[ { \"name\": \"a\", \"type\": \"System.Int32\" }, { \"name\": \"a\", \"type\": \"System.Int32\" } ]")]
        [InlineData("[ { \"name\": \"a\", \"type\": \"System.Int32\" } ], \"parameter\": { \"name\": \"b\" }")]
        public void JsonFile_WithInvalidParameters_IsReported(string parameters)
            => Generate("", $"{{ \"parameters\": {parameters}, \"rules\": [ {{ \"id\": \"{Id1}\", \"expression\": \"true\" }} ] }}")
                .Diagnostics.Should().ContainSingle().Which.Id.Should().Be("RR0003");

        [Theory]
        [InlineData("new[] { \"a\", \"b\" }, new[] { typeof(int) }")]
        [InlineData("new[] { \"a\", \"a\" }, new[] { typeof(int), typeof(int) }")]
        [InlineData("new string[0], new System.Type[0]")]
        public void Attribute_WithInvalidParameters_IsReported(string parameters)
            => Generate($"[assembly: RoslynRules.Generated.CompiledRule(\"{Id1}\", {parameters}, \"true\")]\n")
                .Diagnostics.Should().ContainSingle().Which.Id.Should().Be("RR0005");

        [Fact]
        public void ExpressionThatChangesAValue_IsReportedForEveryKindOfDeclaration()
        {
            var code = Declare(Id1, "(o.Total = 5) > 1", action: "o.Total = 5") + $$"""
                namespace Shop.Rules
                {
                    [RoslynRules.Generated.RoslynRulesClass]
                    public static partial class Checks
                    {
                        [RoslynRules.Generated.Rule("{{Id2}}", "o.Total++ > 1")]
                        public static partial bool IsLarge(Order o);
                    }
                }

                """;
            var diagnostics = Generate(code, $$"""
                { "parameter": { "name": "o", "type": "Shop.Order" }, "rules": [ { "id": "{{Id3}}", "expression": "(o.Note = \"\") == \"\"" } ] }
                """).Diagnostics;

            diagnostics.Should().HaveCount(3).And.OnlyContain(d => d.Id == "RR0006" && d.Severity == DiagnosticSeverity.Error);
            diagnostics.Select(d => d.GetMessage()).Should().Contain(m => m.Contains("'o.Total = 5'")).And.Contain(m => m.Contains("'o.Total++'"));
        }

        [Fact]
        public void Attribute_WithoutCode_IsReported()
            => Generate(Declare(Id1, " ")).Diagnostics.Should().ContainSingle().Which.Id.Should().Be("RR0004");
    }
}
