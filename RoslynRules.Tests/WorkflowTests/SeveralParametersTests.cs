using FluentAssertions;
using RoslynRules.Abstractions;
using RoslynRules.Compiler;
using RoslynRules.Exceptions;
using RoslynRules.HotReload;
using RoslynRules.Json;
using RoslynRules.Models;
using RoslynRules.Snapshots;
using RoslynRules.Testing;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Workflow = global::RoslynRules.Models.Workflow;

namespace RoslynRules.Tests.WorkflowTests
{
    /// <summary>
    /// Rules that use several parameters by name, instead of one.
    /// </summary>
    public class SeveralParametersTests
    {
        public class Person
        {
            public int Age { get; set; } = 30;
            public string Note { get; set; } = "";
            public List<int> Scores { get; } = new() { 1, 5, 9 };
        }

        public sealed class Employee : Person;

        private const string Adult = "person.Age >= 18 && total > 100";

        private static RuleParameter PersonOf(Person value) => new("person", typeof(Person), value);
        private static RuleParameter Total(decimal value) => new("total", typeof(decimal), value);
        private static RuleParameter[] Input(decimal total = 250m) => [PersonOf(new Person()), Total(total)];
        private static Workflow Create(params Rule[] rules) => new() { Rules = rules };
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task EveryWayToRun_FindsParametersByName(bool reversed)
        {
            var rule = new Rule { Expression = Adult };
            var workflow = Create(rule, new Rule { Expression = "total == 250m" }, new Rule { Expression = "person.Age == 30" });
            workflow.Compile([new RuleParameter("person", typeof(Person)), new RuleParameter("total", typeof(decimal))]);
            var input = reversed ? Input().Reverse().ToList() : Input().ToList();

            var results = new List<RuleResult>();
            results.AddRange(workflow.Execute(input));
            results.AddRange(workflow.ExecuteParallel(input));
            results.AddRange(await workflow.ExecuteParallelAsync(input, Token));
            await foreach (var result in workflow.ExecuteAsync(input, Token))
                results.Add(result);
            await foreach (var chunk in workflow.ExecuteBufferedAsync(input, 2, Token))
                results.AddRange(chunk);
            results.Should().HaveCount(15);
            results.Add(workflow.Execute(rule.Id, input));
            results.Add(await workflow.ExecuteAsync(rule.Id, input, Token));

            results.Should().OnlyContain(r => r.Success && r.Exception == null);
            workflow.Execute(rule.Id, Input(total: 50m)).Success.Should().BeFalse();
        }

        [Fact]
        public void WithoutCompile_TheFirstRunDecidesTheParameters()
        {
            var workflow = Create(new Rule { Expression = Adult });

            workflow.Execute(Input().Where(_ => true)).Single().Success.Should().BeTrue();
            workflow.Rules.Add(new Rule { Expression = "total < 0" });
            workflow.Execute(Input()).Select(r => r.Success).Should().Equal(true, false);
        }

        [Fact]
        public void OneParameter_IsTheSameWithAndWithoutAList()
        {
            var workflow = Create(new Rule { Expression = "total > 100" });

            workflow.Compile(Total(0));
            workflow.Execute([Total(101)]).Single().Success.Should().BeTrue();
            workflow.Compile([Total(0)]);
            workflow.Execute(Total(101)).Single().Success.Should().BeTrue();
        }

        [Fact]
        public void MoreThan16Parameters_Work()
        {
            var parameters = Enumerable.Range(1, 40).Select(i => new RuleParameter($"p{i}", typeof(int), i)).ToList();
            var workflow = Create(new Rule { Expression = string.Join(" + ", parameters.Select(p => p.Name)) + " == 820" });

            workflow.Execute(parameters).Single().Success.Should().BeTrue();
        }

        [Theory]
        [InlineData("person.Scores.Any(s => s > limit)")] // a lambda uses another parameter
        [InlineData("await Task.FromResult(limit) == 8 && person.Age > limit")]
        [InlineData("Task.Run(async () => { await Task.Yield(); return person.Age > limit; })")]
        [InlineData("person is { Age: var limitOfAge } && limitOfAge > limit")]
        public async Task AnyExpression_Works(string expression)
        {
            var rule = new Rule { Expression = expression, Action = "await Task.Yield(); person.Note += limit" };
            var person = new Person();
            RuleParameter[] input = [PersonOf(person), new("limit", typeof(int), 8)];

            Create(rule).Execute(input).Single().Should().Match<RuleResult>(r => r.Success && r.Exception == null);
            (await rule.Workflow!.ExecuteParallelAsync(input, Token)).Single().Success.Should().BeTrue();
            person.Note.Should().Be("88");
        }

        [Fact]
        public void ChildRulesAndDependencies_SeeAllParameters()
        {
            var first = new Rule { Expression = "total > 0", Action = "person.Note = \"checked\"", Timeout = TimeSpan.FromMinutes(1) };
            var second = new Rule
            {
                DependsOnRuleId = first.Id,
                Expression = "person.Note == \"checked\"",
                ChildRules = { new Rule { Expression = Adult } }
            };

            Create(second, first).Execute(Input()).Should().HaveCount(2).And.OnlyContain(r => r.Success);
        }

        [Fact]
        public void DerivedType_IsAccepted()
        {
            var workflow = Create(new Rule { Expression = Adult });
            workflow.Compile(Input());

            workflow.Execute([new RuleParameter("person", typeof(Employee), new Employee()), Total(101)]).Single().Success.Should().BeTrue();
        }

        // ==================== MISTAKES ====================

        [Fact]
        public void OtherParametersThanCompiled_AreAllNamed()
        {
            var workflow = Create(new Rule { Expression = Adult });
            workflow.Compile(Input());

            void Fails(IEnumerable<RuleParameter> input, params string[] expected)
            {
                var run = () => workflow.Execute(input).ToList();
                var message = run.Should().Throw<RuleValidationException>().Which.Message;
                message.Should().ContainAll(expected).And.Contain("person (Person), total (Decimal)");
            }

            Fails([Total(1)], "'person' is missing");
            Fails([PersonOf(new Person()), new("Total", typeof(decimal), 1m)], "'total' is missing", "'Total' is not one of");
            Fails([.. Input(), new("extra", typeof(int), 1)], "'extra' is not one of");
            Fails([PersonOf(new Person()), new("total", typeof(string), "1")], "'total' has the type 'String' instead of 'Decimal'");
            var single = () => workflow.Execute(Total(1)).ToList();
            single.Should().Throw<RuleValidationException>().WithMessage("*'person' is missing*");
        }

        [Fact]
        public void ListForOneCompiledParameter_NamesTheUnknownOne()
        {
            var workflow = Create(new Rule { Expression = "total > 0" });
            workflow.Compile(Total(0));

            var run = () => workflow.ExecuteParallel(Input());
            run.Should().Throw<RuleValidationException>().WithMessage("*'person' is not one of*");
        }

        [Fact]
        public void InvalidList_ThrowsRightAway()
        {
            var workflow = Create(new Rule { Expression = "true" });
            foreach (var list in new RuleParameter[][] { [], [Total(1), Total(2)], [Total(1), null!] })
            {
                // Not only when the results are read.
                ((Action)(() => workflow.Execute(list))).Should().Throw<ArgumentException>();
                ((Action)(() => workflow.ExecuteAsync(list, Token))).Should().Throw<ArgumentException>();
                ((Action)(() => workflow.Compile(list))).Should().Throw<ArgumentException>();
            }
            ((Action)(() => workflow.Execute((List<RuleParameter>)null!))).Should().Throw<ArgumentNullException>();
        }

        [Fact]
        public void MissingValue_NamesTheParameter()
        {
            var result = Create(new Rule { Expression = Adult }).Execute([PersonOf(null!), Total(1)]).Single();

            result.Success.Should().BeFalse();
            result.Exception.Should().BeOfType<ArgumentNullException>().Which.ParamName.Should().Be("person");
        }

        [Fact]
        public void ChangingTheListAfterTheCall_HasNoEffect()
        {
            var input = Input().ToList();
            var results = Create(new Rule { Expression = Adult }).Execute(input);
            input.Clear();

            results.Single().Success.Should().BeTrue();
        }

        // ==================== CODE AND CACHED RESULTS ====================

        [Fact]
        public void SameNamesWithOtherTypes_DoNotShareCode()
        {
            var compiler = new ExpressionCompiler();
            bool Run(RuleParameter a, RuleParameter b)
            {
                var workflow = Create(new Rule { Expression = "a / b == 2" });
                workflow.Compile([a, b], compiler: compiler);
                return workflow.Execute([a, b]).Single().Success;
            }

            Run(new("a", typeof(int), 5), new("b", typeof(int), 2)).Should().BeTrue();
            Run(new("a", typeof(double), 5d), new("b", typeof(double), 2d)).Should().BeFalse();
            compiler.CompileCount.Should().Be(2);
        }

        [Fact]
        public void Compile_CanChangeTheParameters()
        {
            var rule = new Rule { Expression = "total > 100" };
            var workflow = Create(rule);
            workflow.Execute(Total(101)).Single().Success.Should().BeTrue();

            rule.Expression = Adult;
            workflow.Compile(Input());
            workflow.Execute(Input()).Single().Success.Should().BeTrue();
        }

        [Fact]
        public void Cache_LooksAtEveryValueButNotAtTheOrder()
        {
            var rule = new Rule { Expression = "a > b", CacheDuration = TimeSpan.FromMinutes(5) };
            var workflow = Create(rule);
            var runs = 0;
            rule.OnRuleExecuting += (_, _) => runs++;
            bool Run(params RuleParameter[] input) => workflow.Execute(input).Single().Success;
            RuleParameter A(int value) => new("a", typeof(int), value);
            RuleParameter B(int value) => new("b", typeof(int), value);

            Run(A(2), B(1)).Should().BeTrue();
            Run(B(1), A(2)).Should().BeTrue();
            runs.Should().Be(1);

            Run(A(1), B(2)).Should().BeFalse();
            Run(A(2), B(3)).Should().BeFalse();
            runs.Should().Be(3);
        }

        // ==================== AROUND THE WORKFLOW ====================

        [Fact]
        public void Event_HasAllParameters()
        {
            var rule = new Rule { Expression = Adult };
            RuleExecutingEventArgs? seen = null;
            rule.OnRuleExecuting += (_, e) => seen = e;
            var input = Input();

            Create(rule).Execute(input).ToList();
            seen!.Parameters.Should().Equal(input);
            seen.Parameter.Should().BeSameAs(input[0]);

            rule.Expression = "total > 0";
            rule.Workflow!.Compile(input[1]);
            rule.Workflow.Execute(input[1]).ToList();
            seen.Parameters.Should().Equal(input[1]);
        }

        [Fact]
        public void ValidateSemantics_KnowsAllParameters()
        {
            Rule.ValidateSemantics(Adult, Input());
            new Rule { Expression = Adult, Action = "person.Age++" }.ValidateSemantics(new ExpressionCompiler(), Input());

            var validate = () => Rule.ValidateSemantics("person.Age > limit", Input());
            validate.Should().Throw<RuleCompilationException>().WithMessage("*limit*");
        }

        [Fact]
        public async Task RuleTest_AddsOneParameterPerName()
        {
            foreach (var test in new[] { RuleTest.For(new Rule { Expression = Adult }), RuleTest.For(Create(new Rule { Expression = Adult })) })
            {
                test.WithInput("person", new Person()).WithInput("total", 1m).WithInput("total", 250m).ExpectSuccess().Run();
                await test.RunAsync();
                test.WithInput("total", 1m).ExpectFailure().Run();
            }
        }

        [Fact]
        public void Snapshots_CompileWithAllParameters()
        {
            var snapshot = SnapshotManager.CompileAndSnapshot(Create(new Rule { Expression = Adult }), Input());

            SnapshotManager.RestoreAndCompile(snapshot, Input()).Execute(Input()).Single().Success.Should().BeTrue();
        }

        [Fact]
        public void HotReload_CompilesWithAllParameters()
        {
            var file = Path.GetTempFileName();
            try
            {
                File.WriteAllText(file, JsonRuleLoader.Serialize(Create(new Rule { Expression = Adult })));
                using var reloader = WorkflowReloader.Watch(file, Input(), path => JsonRuleLoader.LoadWorkflowFromFile(path));
                reloader.Current.Execute(Input()).Single().Success.Should().BeTrue();
            }
            finally
            {
                File.Delete(file);
            }
        }

        [Fact]
        public async Task Interface_AcceptsAList()
        {
            var rule = new Rule { Expression = Adult };
            IRuleEngine engine = Create(rule);

            engine.Compile(Input());
            engine.Execute(Input()).Single().Success.Should().BeTrue();
            engine.Execute(rule.Id, Input()).Success.Should().BeTrue();
            (await engine.ExecuteAsync(rule.Id, Input(), Token)).Success.Should().BeTrue();
            engine.ExecuteParallel(Input()).Single().Success.Should().BeTrue();
            (await engine.ExecuteParallelAsync(Input(), Token)).Single().Success.Should().BeTrue();
            await foreach (var result in engine.ExecuteAsync(Input(), Token))
                result.Success.Should().BeTrue();
        }

        /// <summary>An engine written before lists were possible.</summary>
        private sealed class OldEngine : IRuleEngine
        {
            public string? Seen { get; private set; }
            public void Validate() { }
            public ValidationError[] ValidateAll() => [];
            public void Compile(RuleParameter parameter, string[]? additionalNamespaces = null, AssemblyReferenceProvider? referenceProvider = null) => Seen = parameter.Name;
            public IEnumerable<RuleResult> Execute(RuleParameter parameter) { Seen = parameter.Name; return []; }
            public IAsyncEnumerable<RuleResult> ExecuteAsync(RuleParameter parameter, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
            public RuleResult[] ExecuteParallel(RuleParameter parameter) => [];
            public Task<RuleResult[]> ExecuteParallelAsync(RuleParameter parameter, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
        }

        [Fact]
        public void OlderEngine_AcceptsAListWithOneParameter()
        {
            var old = new OldEngine();
            IRuleEngine engine = old;

            engine.Execute([Total(1)]).Should().BeEmpty();
            old.Seen.Should().Be("total");
            ((Action)(() => engine.Execute(Input()))).Should().Throw<NotSupportedException>().WithMessage("*OldEngine*one parameter*");
        }
    }
}
