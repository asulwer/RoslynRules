using FluentAssertions;
using RoslynRules.Aot;
using RoslynRules.Compiler;
using RoslynRules.EntityFrameworkCore.Entities;
using RoslynRules.Exceptions;
using RoslynRules.Json;
using RoslynRules.Models;
using RoslynRules.Profiling;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Workflow = global::RoslynRules.Models.Workflow;

namespace RoslynRules.Tests.WorkflowTests
{
    /// <summary>
    /// Rules only run inside a workflow: running one rule by its id, compiling when needed, editing rules
    /// between runs, and combining build-time code with compiled rules.
    /// </summary>
    public class RunRulesInWorkflowTests
    {
        private static RuleParameter X(int value) => new("x", typeof(int), value);

        private static Workflow Create(params Rule[] rules) => new() { Description = "Test", Rules = rules.ToList() };

        /// <summary>Counts how often a rule is evaluated.</summary>
        private static Func<int> CountRuns(Rule rule)
        {
            var count = 0;
            rule.OnRuleExecuting += (_, _) => Interlocked.Increment(ref count);
            return () => count;
        }

        // ==================== RUNNING ONE RULE ====================

        [Fact]
        public async Task ById_RunsOnlyThatRule()
        {
            var wanted = new Rule { Description = "Wanted", Expression = "x > 1" };
            var other = new Rule { Description = "Other", Expression = "x > 2" };
            var workflow = Create(other, wanted);
            var otherRuns = CountRuns(other);

            workflow.Execute(wanted.Id, X(2)).Should().Match<RuleResult>(r => r.Success && r.RuleId == wanted.Id);
            workflow.Execute(wanted.Id, X(1)).Success.Should().BeFalse();
            (await workflow.ExecuteAsync(wanted.Id, X(2), TestContext.Current.CancellationToken)).Success.Should().BeTrue();

            otherRuns().Should().Be(0);
        }

        [Fact]
        public async Task ById_UnknownId_Throws()
        {
            var workflow = Create(new Rule { Expression = "true" });
            var id = Guid.NewGuid();

            var run = () => workflow.Execute(id, X(1));
            var runAsync = () => workflow.ExecuteAsync(id, X(1), TestContext.Current.CancellationToken);

            run.Should().Throw<RuleNotFoundException>().Which.RuleId.Should().Be(id);
            await runAsync.Should().ThrowAsync<RuleNotFoundException>();

            workflow.IsActive = false;
            run.Should().Throw<RuleNotFoundException>("a wrong id is a mistake even when the workflow is switched off");
        }

        [Fact]
        public async Task ById_RunsTheRulesItDependsOnFirst()
        {
            var order = new List<string>();
            var first = new Rule { Description = "First", Expression = "x > 0" };
            var second = new Rule { Description = "Second", Expression = "true", DependsOnRuleId = first.Id };
            var third = new Rule { Description = "Third", Expression = "true", DependsOnRuleId = second.Id };
            var unrelated = new Rule { Description = "Unrelated", Expression = "true" };
            var workflow = Create(third, unrelated, second, first);
            foreach (var rule in workflow.Rules)
                rule.OnRuleExecuting += (sender, _) => order.Add(((Rule)sender!).Description);

            workflow.Execute(third.Id, X(1)).Success.Should().BeTrue();
            order.Should().Equal("First", "Second", "Third");

            order.Clear();
            (await workflow.ExecuteAsync(third.Id, X(1), TestContext.Current.CancellationToken)).Success.Should().BeTrue();
            order.Should().Equal("First", "Second", "Third");
        }

        [Fact]
        public async Task ById_DependencyFails_RuleIsSkipped()
        {
            var first = new Rule { Expression = "x > 0" };
            var second = new Rule { Expression = "true", DependsOnRuleId = first.Id };
            var workflow = Create(first, second);
            var runs = CountRuns(second);

            var result = workflow.Execute(second.Id, X(0));
            var asyncResult = await workflow.ExecuteAsync(second.Id, X(0), TestContext.Current.CancellationToken);

            result.Success.Should().BeFalse();
            result.SkippedByRuleId.Should().Be(first.Id);
            asyncResult.SkippedByRuleId.Should().Be(first.Id);
            runs().Should().Be(0);
        }

        [Fact]
        public void ById_ChildRule_RunsWithoutItsParent()
        {
            var child = new Rule { Description = "Child", Expression = "x > 1" };
            var parent = new Rule { Description = "Parent", Expression = "false", ChildRules = { child } };
            var workflow = Create(parent);
            var parentRuns = CountRuns(parent);

            workflow.Execute(child.Id, X(2)).Success.Should().BeTrue();
            parentRuns().Should().Be(0);
            workflow.Execute(parent.Id, X(2)).ChildResults.Should().ContainSingle();
        }

        [Fact]
        public void ById_ChildDependsOnItsParent_ParentIsNotRunForIt()
        {
            var parent = new Rule { Expression = "true" };
            var child = new Rule { Expression = "true", DependsOnRuleId = parent.Id };
            parent.ChildRules.Add(child);
            var workflow = Create(parent);
            var childRuns = CountRuns(child);

            workflow.Execute(child.Id, X(1)).Success.Should().BeTrue();
            childRuns().Should().Be(1, "the parent would run the child a second time");
        }

        [Fact]
        public void DependenciesInACircle_AreReported()
        {
            Guid a = Guid.NewGuid(), b = Guid.NewGuid();
            var topLevel = Create(
                new Rule { Id = a, Expression = "true", DependsOnRuleId = b },
                new Rule { Id = b, Expression = "true", DependsOnRuleId = a });
            var children = Create(new Rule
            {
                ChildRules =
                {
                    new Rule { Id = a, Expression = "true", DependsOnRuleId = b },
                    new Rule { Id = b, Expression = "true", DependsOnRuleId = a }
                }
            });

            topLevel.Invoking(w => w.Compile(X(1))).Should().Throw<CircularReferenceException>();
            children.Invoking(w => w.Execute(a, X(1))).Should().Throw<CircularReferenceException>();
        }

        [Theory]
        [InlineData("rule")]
        [InlineData("parent")]
        [InlineData("workflow")]
        public async Task ById_SwitchedOff_NothingRunsAndResultSaysSo(string switchedOff)
        {
            var child = new Rule { Description = "Child", Expression = "true" };
            var parent = new Rule { ChildRules = { child }, IsActive = switchedOff != "parent" };
            child.IsActive = switchedOff != "rule";
            var workflow = Create(parent, new Rule { Expression = "true" });
            workflow.IsActive = switchedOff != "workflow";
            var runs = CountRuns(child);

            foreach (var result in new[]
            {
                workflow.Execute(child.Id, X(1)),
                await workflow.ExecuteAsync(child.Id, X(1), TestContext.Current.CancellationToken)
            })
            {
                result.Success.Should().BeFalse();
                result.IsActive.Should().BeFalse();
                result.RuleId.Should().Be(child.Id);
                result.RuleDescription.Should().Be("Child");
            }
            runs().Should().Be(0);
        }

        [Fact]
        public void ById_IsProfiled()
        {
            var first = new Rule { Description = "First", Expression = "true" };
            var second = new Rule { Description = "Second", Expression = "true", DependsOnRuleId = first.Id };
            var workflow = Create(first, second);

            using var session = ProfilerSession.Start(workflow);
            workflow.Execute(second.Id, X(1));

            session.Report().Roots.Select(r => r.Description).Should().Equal("First", "Second");
        }

        [Fact]
        public async Task ById_Cancelled_Throws()
        {
            var rule = new Rule { Expression = "true" };
            var run = () => Create(rule).ExecuteAsync(rule.Id, X(1), new CancellationToken(canceled: true));

            await run.Should().ThrowAsync<OperationCanceledException>();
        }

        // ==================== COMPILING WHEN NEEDED ====================

        [Fact]
        public async Task AllRunMethods_CompileWhenNeeded()
        {
            var token = TestContext.Current.CancellationToken;
            Workflow New() => Create(new Rule { Expression = "x > 1" });

            New().Execute(X(2)).Single().Success.Should().BeTrue();
            New().ExecuteParallel(X(2)).Single().Success.Should().BeTrue();
            (await New().ExecuteParallelAsync(X(2), token)).Single().Success.Should().BeTrue();
            await foreach (var result in New().ExecuteAsync(X(2), token))
                result.Success.Should().BeTrue();
            await foreach (var results in New().ExecuteBufferedAsync(X(2), cancellationToken: token))
                results.Single().Success.Should().BeTrue();
        }

        [Fact]
        public void ManyThreads_CompileOnce()
        {
            var compiler = new ExpressionCompiler();
            var rules = Enumerable.Range(0, 5).Select(i => new Rule { Expression = $"x > {i}" }).ToArray();
            var workflow = Create(rules);
            workflow.Compile(X(0), compiler: compiler);
            rules[0].Expression = "x > 100";

            Parallel.For(0, 64, i => workflow.Execute(rules[i % 5].Id, X(50)).Success.Should().Be(i % 5 != 0));

            compiler.CompileCount.Should().Be(6, "five rules, and one edited rule");
        }

        [Fact]
        public void Compile_RuleDoesNotCompile_NamesTheRule()
        {
            var rule = new Rule { Description = "Broken", Expression = "x.Nope()" };
            var workflow = Create(new Rule { Expression = "true" }, rule);

            var error = workflow.Invoking(w => w.Compile(X(1))).Should().Throw<RuleCompilationException>().Which;

            error.RuleId.Should().Be(rule.Id);
            error.Message.Should().Contain("Broken").And.Contain("Nope");
        }

        [Fact]
        public void Compile_ActionDoesNotCompile_RuleDoesNotRun()
        {
            var workflow = Create(new Rule { Expression = "true", Action = "x.Nope()" });

            workflow.Invoking(w => w.Compile(X(1))).Should().Throw<RuleCompilationException>();
            workflow.Invoking(w => w.Execute(X(1)).ToList()).Should().Throw<RuleCompilationException>();
        }

        [Fact]
        public void Compile_SwitchedOffRuleIsNotCompiled()
        {
            var rule = new Rule { Expression = "x.Nope()", IsActive = false, ChildRules = { new Rule { Expression = "x.Nope()" } } };
            var workflow = Create(new Rule { Expression = "true" }, rule);

            workflow.Compile(X(1));
            workflow.Execute(X(1)).Should().ContainSingle();

            rule.IsActive = true;
            workflow.Invoking(w => w.Execute(X(1)).ToList()).Should().Throw<RuleCompilationException>();
        }

        [Fact]
        public void FirstRunFails_DoesNotDecideTheParameter()
        {
            var workflow = Create(new Rule { Expression = "x > 1" });

            workflow.Invoking(w => w.Execute(new RuleParameter("y", typeof(int), 2)).ToList())
                .Should().Throw<RuleCompilationException>();
            workflow.Execute(X(2)).Single().Success.Should().BeTrue();
        }

        [Fact]
        public void OtherParameter_NeedsCompile()
        {
            var workflow = Create(new Rule { Expression = "x.ToString() == \"2\"" });
            workflow.Execute(X(2)).Single().Success.Should().BeTrue();
            var text = new RuleParameter("x", typeof(string), "2");

            workflow.Invoking(w => w.Execute(text).ToList()).Should().Throw<RuleValidationException>().WithMessage("*Compile()*");

            workflow.Compile(text);
            workflow.Execute(text).Single().Success.Should().BeTrue();
        }

        [Fact]
        public void DuplicateIds_AreFoundAtEveryLevel()
        {
            var id = Guid.NewGuid();
            var workflow = Create(
                new Rule { Id = id, Expression = "true" },
                new Rule { ChildRules = { new Rule { Id = id, Expression = "true" } } });

            workflow.ValidateAll().Should().ContainSingle(e => e.ErrorType == ValidationErrorType.DuplicateRuleId);
            workflow.Invoking(w => w.Compile(X(1))).Should().Throw<DuplicateRuleIdException>();
        }

        // ==================== EDITING ====================

        [Fact]
        public void Edits_TakeEffectOnTheNextRun()
        {
            var rule = new Rule { Description = "A", Expression = "x > 1" };
            var workflow = Create(rule);
            workflow.Compile(X(1));

            rule.Expression = "x > 5";
            workflow.Execute(rule.Id, X(3)).Success.Should().BeFalse();

            var added = new Rule { Description = "B", Expression = "x > 0", Priority = 1 };
            workflow.Rules.Add(added);
            workflow.Execute(X(3)).Select(r => r.RuleDescription).Should().Equal("B", "A");

            rule.Priority = 2;
            workflow.Execute(X(3)).Select(r => r.RuleDescription).Should().Equal("A", "B");

            rule.ChildRules.Add(new Rule { Expression = "x > 1" });
            workflow.Execute(rule.Id, X(3)).ChildResults.Should().ContainSingle();

            rule.IsActive = false;
            workflow.Execute(X(3)).Select(r => r.RuleDescription).Should().Equal("B");

            workflow.Rules.Remove(added);
            workflow.Execute(X(3)).Should().BeEmpty();
            workflow.Invoking(w => w.Execute(added.Id, X(3))).Should().Throw<RuleNotFoundException>();
        }

        [Fact]
        public void Edits_CompileOnlyWhatChanged()
        {
            var compiler = new ExpressionCompiler();
            var rules = Enumerable.Range(0, 10).Select(i => new Rule { Expression = $"x > {i}", Action = $"x.ToString(\"{i}\")" }).ToArray();
            var workflow = Create(rules);
            workflow.Compile(X(1), compiler: compiler);
            compiler.CompileCount.Should().Be(20);

            // Without this, the compiler's own cache would hide that a rule is compiled again.
            compiler.Unload();
            rules[3].Expression = "x > 33";
            rules[4].Priority = 5;
            workflow.Execute(X(1)).Should().HaveCount(10);

            compiler.CompileCount.Should().Be(2, "only the expression and action of the edited rule");
        }

        [Fact]
        public void BrokenEdit_NoRuleRunsUntilItIsFixed()
        {
            var good = new Rule { Expression = "true" };
            var edited = new Rule { Description = "Edited", Expression = "x > 1" };
            var workflow = Create(good, edited);
            workflow.Compile(X(1));
            var goodRuns = CountRuns(good);

            edited.Expression = "x.Nope()";
            for (var i = 0; i < 2; i++)
            {
                workflow.Invoking(w => w.Execute(good.Id, X(2))).Should().Throw<RuleCompilationException>().WithMessage("*Edited*");
                workflow.Invoking(w => w.ExecuteParallel(X(2))).Should().Throw<RuleCompilationException>();
            }
            goodRuns().Should().Be(0);

            edited.Expression = "x > 1";
            workflow.Execute(X(2)).Should().OnlyContain(r => r.Success);
        }

        [Fact]
        public void EditDuringARun_RunKeepsItsVersion()
        {
            var first = new Rule { Description = "First", Expression = "true", Priority = 2 };
            var second = new Rule { Description = "Second", Expression = "x > 1", Priority = 1 };
            var workflow = Create(first, second);
            first.OnRuleExecuted += (_, _) =>
            {
                second.Expression = "x > 100";
                second.IsActive = true;
                if (workflow.Rules.Count == 2)
                    workflow.Rules.Add(new Rule { Description = "Third", Expression = "true" });
            };

            workflow.Execute(X(5)).Select(r => (r.RuleDescription, r.Success)).Should().Equal(("First", true), ("Second", true));
            workflow.Execute(X(5)).Select(r => (r.RuleDescription, r.Success)).Should().Equal(("First", true), ("Second", false), ("Third", true));
        }

        [Fact]
        public async Task EditsWhileOtherThreadsRun_KeepWorking()
        {
            var parent = new Rule { Expression = "x == 0" };
            parent.ChildRules.Add(new Rule { Expression = "true" });
            var workflow = Create(parent);
            workflow.Compile(X(0));
            using var stop = new CancellationTokenSource();

            var runners = Enumerable.Range(0, 4).Select(_ => Task.Factory.StartNew(() =>
            {
                var runs = 0;
                do
                {
                    workflow.Execute(X(0)).Count().Should().BeInRange(1, 21);
                    workflow.Execute(parent.Id, X(0)).RuleId.Should().Be(parent.Id);
                    runs++;
                } while (!stop.IsCancellationRequested);
                return runs;
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();

            for (var i = 0; i < 20; i++)
            {
                workflow.Rules.Add(new Rule { Expression = $"x == {i % 3}" });
                parent.Expression = $"x == {i % 2}";
                parent.ChildRules[0] = new Rule { Expression = "true" };
            }

            stop.Cancel();
            (await Task.WhenAll(runners)).Should().OnlyContain(r => r > 0);
            workflow.Execute(X(0)).Should().HaveCount(21);
        }

        [Fact]
        public void Edit_ClearsCachedResults()
        {
            var child = new Rule { Expression = "x > 1" };
            var parent = new Rule { Expression = "true", CacheDuration = TimeSpan.FromMinutes(5), ChildRules = { child } };
            var other = new Rule { Expression = "true" };
            var workflow = Create(parent, other);
            var runs = CountRuns(parent);

            workflow.Execute(parent.Id, X(3)).Success.Should().BeTrue();
            other.Expression = "false";
            workflow.Execute(parent.Id, X(3)).Success.Should().BeTrue();
            runs().Should().Be(1, "editing another rule keeps the cached result");

            child.Expression = "x > 100";
            workflow.Execute(parent.Id, X(3)).Success.Should().BeFalse("the cached result came from the old child rule");
        }

        [Fact]
        public void ShorterCacheDuration_AppliesToTheNextRun()
        {
            var rule = new Rule { Expression = "true", CacheDuration = TimeSpan.FromHours(1) };
            var workflow = Create(rule);
            var runs = CountRuns(rule);
            workflow.Execute(X(1)).ToList();
            workflow.Execute(X(1)).ToList();
            runs().Should().Be(1);

            rule.CacheDuration = TimeSpan.FromMinutes(1);
            workflow.Execute(X(1)).ToList();
            runs().Should().Be(2, "results kept for the old duration could be too old");
        }

        // ==================== ONE PLACE FOR EACH RULE ====================

        [Fact]
        public void Links_FollowTheRule()
        {
            var child = new Rule { Expression = "true" };
            var parent = new Rule { ChildRules = { child } };
            child.ParentRule.Should().Be(parent);
            child.Workflow.Should().BeNull();

            var workflow = new Workflow { Rules = { parent }, Id = Guid.NewGuid() };
            foreach (var rule in new[] { parent, child })
            {
                rule.Workflow.Should().Be(workflow);
                rule.WorkflowId.Should().Be(workflow.Id);
            }
            child.ParentRuleId.Should().Be(parent.Id);

            workflow.Rules.Remove(parent);
            parent.Workflow.Should().BeNull();
            child.Workflow.Should().BeNull();
            child.ParentRule.Should().Be(parent);
        }

        [Fact]
        public void RuleInAnotherPlace_CannotBeAdded()
        {
            var child = new Rule { Description = "Child", Expression = "true" };
            var rule = new Rule { Description = "Rule", Expression = "true", ChildRules = { child } };
            var workflow = Create(rule);
            var other = new Workflow { Rules = { new Rule { Expression = "true" } } };
            var kept = other.Rules[0];

            other.Invoking(w => w.Rules.Add(rule)).Should().Throw<InvalidOperationException>().WithMessage("*already belongs to workflow 'Test'*");
            other.Invoking(w => w.Rules.Add(child)).Should().Throw<InvalidOperationException>().WithMessage("*child of rule 'Rule'*");
            workflow.Invoking(w => w.Rules.Add(rule)).Should().Throw<InvalidOperationException>("not even twice in the same one");
            other.Invoking(w => w.Rules = new List<Rule> { new(), rule }).Should().Throw<InvalidOperationException>();

            other.Rules.Should().Equal(kept);
            kept.Workflow.Should().Be(other);
            rule.Workflow.Should().Be(workflow);

            workflow.Rules.Remove(rule);
            other.Rules.Add(rule);
            rule.Workflow.Should().Be(other);
        }

        [Fact]
        public void ReplacingTheRules_CanKeepSome()
        {
            Rule a = new() { Expression = "true" }, b = new() { Expression = "true" }, c = new() { Expression = "true" };
            var workflow = Create(a, b);

            workflow.Rules = workflow.Rules.Where(r => r == b).Append(c).ToList();

            workflow.Rules.Should().Equal(b, c);
            a.Workflow.Should().BeNull();
            b.Workflow.Should().Be(workflow);

            workflow.Rules[0] = a;
            workflow.Rules.Insert(1, b);
            workflow.Rules.RemoveAt(2);
            workflow.Rules.Should().Equal(a, b);
            c.Workflow.Should().BeNull();

            workflow.Rules.Clear();
            a.Workflow.Should().BeNull();
        }

        [Fact]
        public void FailedReplacement_ChangesNothing()
        {
            Rule a = new() { Expression = "true" }, b = new() { Expression = "true" };
            var workflow = Create(a);

            workflow.Invoking(w => w.Rules = [b, a, b]).Should().Throw<InvalidOperationException>("a rule cannot be in a list twice");
            workflow.Invoking(w => w.Rules = [a, a]).Should().Throw<InvalidOperationException>();

            workflow.Rules.Should().Equal(a);
            a.Workflow.Should().Be(workflow);
            b.Workflow.Should().BeNull();
            Create(b).Rules.Should().ContainSingle();
        }

        [Fact]
        public void RulesMovedByTwoThreads_AlwaysKnowTheirWorkflow()
        {
            for (var round = 0; round < 3000; round++)
            {
                var rule = new Rule { Expression = "true" };
                Workflow from = Create(rule), to = Create();
                using var start = new Barrier(2);
                var adding = new Thread(() =>
                {
                    start.SignalAndWait(TestContext.Current.CancellationToken);
                    while (rule.Workflow != to)
                    {
                        try { to.Rules.Add(rule); break; }
                        catch (InvalidOperationException) { }
                    }
                });
                adding.Start();
                start.SignalAndWait(TestContext.Current.CancellationToken);
                if (round % 2 == 0)
                    from.Rules.Remove(rule);
                else
                    from.Rules.Clear();
                adding.Join();

                rule.Workflow.Should().BeSameAs(to, "round {0}", round);
            }
        }

        [Fact]
        public void RulesFromTheDatabase_AreLinked()
        {
            var entity = new WorkflowEntity();
            var parent = new RuleEntity { Expression = "true", WorkflowId = entity.Id };
            parent.ChildRules.Add(new RuleEntity { Expression = "true", ParentRuleId = parent.Id });
            entity.Rules.Add(parent);

            var workflow = entity.ToDomainModel();

            workflow.Rules[0].Workflow.Should().Be(workflow);
            workflow.Rules[0].ChildRules[0].Workflow.Should().Be(workflow);
            workflow.Rules[0].ChildRules[0].ParentRule.Should().Be(workflow.Rules[0]);
        }

        [Fact]
        public void LinkedRules_CanBeSavedAndLoadedAsJson()
        {
            var workflow = Create(new Rule
            {
                Expression = "x > 1",
                Logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
                ChildRules = { new Rule { Expression = "x > 0" } }
            });

            foreach (var loaded in new[]
            {
                JsonRuleLoader.DeserializeWorkflow(JsonRuleLoader.Serialize(workflow)),
                JsonRuleLoader.DeserializeWorkflowAot(JsonRuleLoader.SerializeAot(workflow))
            })
            {
                loaded.Rules[0].ChildRules[0].Workflow.Should().Be(loaded);
                loaded.Execute(X(2)).Single().Success.Should().BeTrue();
            }
        }

        // ==================== BUILD-TIME CODE ====================

        private sealed class Provider : Dictionary<Guid, CompiledRuleBinding>, ICompiledRuleProvider
        {
            public bool TryGetBinding(Guid ruleId, [NotNullWhen(true)] out CompiledRuleBinding? binding) => TryGetValue(ruleId, out binding);
        }

        // Always succeeds, unlike the rules it stands for, so that a test can see which code ran.
        private static CompiledRuleBinding Bound(string? expression = null, string? action = null) => new()
        {
            Parameter = new RuleParameter("x", typeof(int)),
            Expression = _ => true,
            ExpressionText = expression,
            ActionText = action
        };

        [Fact]
        public void Provider_BindsWhatItHasAndCompilesTheRest()
        {
            var compiler = new ExpressionCompiler();
            var bound = new Rule { Expression = "x > 100" };
            var compiled = new Rule { Expression = "x > 1" };
            var workflow = Create(bound, compiled);

            workflow.Compile(X(0), ruleProvider: new Provider { [bound.Id] = Bound("x > 100") }, compiler: compiler);

            compiler.CompileCount.Should().Be(1);
            workflow.Execute(X(2)).Should().OnlyContain(r => r.Success);
        }

        [Fact]
        public void BindCompiled_RulesWithoutCode_AreCompiledOnTheFirstRun()
        {
            var bound = new Rule { Expression = "x > 100" };
            var compiled = new Rule { Expression = "x > 1", ChildRules = { new Rule { Expression = "x > 0" } } };
            var workflow = Create(bound, compiled);

            workflow.BindCompiled(new Provider { [bound.Id] = Bound("x > 100") });

            workflow.Execute(X(2)).Should().OnlyContain(r => r.Success);
            workflow.Execute(compiled.Id, X(1)).Success.Should().BeFalse();
        }

        [Theory]
        [InlineData("x > 1", null, "x > 1", "", true)]
        [InlineData("x > 1", " ", "x > 1", null, true)]
        [InlineData("x > 1", null, "x > 100", "", false)]
        [InlineData("x > 1", null, "x  > 1", "", false)]
        [InlineData("x > 1", null, "x > 1", "x.ToString()", false)]
        [InlineData("x > 1", "x.ToString()", "x > 1", "", false)]
        public void Provider_IsOnlyUsedForTheTextItWasBuiltFrom(
            string builtExpression, string? builtAction, string expression, string? action, bool isUsed)
        {
            var rule = new Rule { Expression = expression, Action = action! };
            var workflow = Create(rule);

            workflow.Compile(X(0), ruleProvider: new Provider { [rule.Id] = Bound(builtExpression, builtAction) });

            workflow.Execute(rule.Id, X(0)).Success.Should().Be(isUsed, "the rule itself fails for 0");
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Provider_EditedRule_NeverRunsItsOldCode(bool bindingHasText)
        {
            var rule = new Rule { Expression = "x > 100" };
            var toCompile = new Rule { Expression = "true" };
            var provider = new Provider { [rule.Id] = Bound(bindingHasText ? "x > 100" : null) };

            var workflow = Create(rule);
            workflow.Compile(X(0), ruleProvider: provider);
            workflow.Execute(rule.Id, X(0)).Success.Should().BeTrue("a provider without text is trusted");

            rule.Expression = "x > 1";
            workflow.Execute(rule.Id, X(0)).Success.Should().BeFalse();
            rule.Expression = "x > 2";
            workflow.Execute(rule.Id, X(0)).Success.Should().BeFalse();
            workflow.Compile(X(0), ruleProvider: provider);
            workflow.Execute(rule.Id, X(0)).Success.Should().BeFalse();

            // The same when the edit comes before the first run.
            workflow.Rules.Remove(rule);
            rule.Expression = "x > 100";
            workflow = Create(rule, toCompile);
            workflow.BindCompiled(provider);
            rule.Expression = "x > 1";
            workflow.Execute(rule.Id, X(0)).Success.Should().BeFalse();
        }

        [Fact]
        public void Provider_WithoutText_NoticesEditsMadeWhileTheRuleDidNotRun()
        {
            var rule = new Rule { Expression = "x > 100" };
            var workflow = Create(rule, new Rule { Expression = "true" });
            var provider = new Provider { [rule.Id] = Bound() };
            workflow.BindCompiled(provider);
            workflow.Execute(X(0)).First().Success.Should().BeTrue();

            rule.IsActive = false;
            rule.Expression = "x > 1";
            workflow.Execute(X(0)).Should().ContainSingle();
            rule.IsActive = true;
            workflow.Execute(X(0)).First().Success.Should().BeFalse("the binding belongs to the text before the edit");

            workflow.Compile(X(0), additionalNamespaces: ["System.IO"], ruleProvider: provider);
            workflow.Execute(X(0)).First().Success.Should().BeFalse();

            workflow.Rules.Remove(rule);
            workflow.Execute(X(0)).Should().ContainSingle();
            workflow.Rules.Add(rule);
            workflow.Execute(rule.Id, X(0)).Success.Should().BeFalse();

            rule.Expression = "x > 100";
            workflow.Execute(rule.Id, X(0)).Success.Should().BeTrue("the text is the original one again");
        }

        [Fact]
        public void Provider_CodeForOnlyPartOfARule_IsNotUsed()
        {
            var rule = new Rule { Expression = "x > 1", Action = "x.ToString()" };
            var workflow = Create(rule);

            workflow.Compile(X(0), ruleProvider: new Provider { [rule.Id] = Bound() });

            workflow.Execute(rule.Id, X(0)).Success.Should().BeFalse("the binding has no code for the action");
        }

        [Fact]
        public void SharedCompiler_IsUsedAgainAndNeverCleared()
        {
            var compiler = new ExpressionCompiler(maxCompilesBeforeRecycle: 0);
            var context = compiler.CurrentContextName;

            for (var i = 0; i < 3; i++)
            {
                var workflow = Create(new Rule { Expression = "x > 1" }, new Rule { Expression = $"x > {i + 10}" });
                workflow.Compile(X(0), compiler: compiler);
                workflow.Rules[1].Expression = $"x > {i + 20}";
                workflow.Execute(X(2)).First().Success.Should().BeTrue();
            }

            compiler.CompileCount.Should().Be(7, "the rule they share, and two versions of the other one in each");
            compiler.CurrentContextName.Should().Be(context);
        }
    }
}
