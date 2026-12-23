using FluentAssertions;
using RoslynRules.Compiler;
using RoslynRules.Exceptions;
using RoslynRules.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Workflow = global::RoslynRules.Models.Workflow;

namespace RoslynRules.Tests.WorkflowTests
{
    /// <summary>
    /// DependsOnRuleId works the same at every level: on siblings, on top-level rules and on rules inside
    /// another parent.
    /// </summary>
    public class RuleDependencyTests
    {
        private static readonly RuleParameter X = new("x", typeof(int), 1);

        private static Rule New(string name, string expression = "true", params Rule[] children)
            => new() { Description = name, Expression = expression, ChildRules = children.ToList() };

        private static Workflow Create(params Rule[] rules) => new() { Rules = rules.ToList() };

        private static IEnumerable<Rule> All(IEnumerable<Rule> rules) => rules.SelectMany(r => All(r.ChildRules).Prepend(r));

        private static IEnumerable<RuleResult> All(IEnumerable<RuleResult> results) => results.SelectMany(r => All(r.ChildResults).Prepend(r));

        /// <summary>Records which rules are evaluated, in order.</summary>
        private static List<string> Record(Workflow workflow)
        {
            var order = new List<string>();
            foreach (var rule in All(workflow.Rules))
                rule.OnRuleExecuted += (_, e) => { lock (order) order.Add(e.Rule.Description); };
            return order;
        }

        [Fact]
        public void ChildDependsOnLaterTopLevelRule_ThatRunsFirst()
        {
            Rule pay = New("Pay", "true", New("Allowed")), authorized = New("Authorized", "x > 0");
            pay.Priority = 10;
            pay.ChildRules[0].DependsOnRuleId = authorized.Id;
            var workflow = Create(pay, authorized);
            var order = Record(workflow);

            workflow.ValidateAll().Should().BeEmpty();
            workflow.Execute(X).Should().OnlyContain(r => r.Success);
            order.Should().Equal("Authorized", "Allowed", "Pay");

            authorized.Expression = "x > 100";
            order.Clear();
            var result = workflow.Execute(X).Last();
            order.Should().Equal("Authorized", "Pay");
            result.Success.Should().BeFalse();
            result.ChildResults.Single().SkippedByRuleId.Should().Be(authorized.Id);

            order.Clear();
            workflow.Execute(pay.Id, X).Success.Should().BeFalse("running it by id includes what its child rules depend on");
            order.Should().Equal("Authorized", "Pay");
        }

        [Fact]
        public void ChildDependsOnLaterSibling_ThatRunsFirst()
        {
            Rule first = New("First"), second = New("Second"), third = New("Third");
            first.DependsOnRuleId = third.Id;
            var workflow = Create(New("Parent", "true", first, second, third));
            var order = Record(workflow);

            workflow.ValidateAll().Should().BeEmpty();
            workflow.Execute(X).Single().Success.Should().BeTrue();
            order.Should().Equal("Second", "Third", "First", "Parent");

            order.Clear();
            workflow.Execute(first.Id, X).Success.Should().BeTrue();
            order.Should().Equal("Third", "First");
        }

        [Fact]
        public void DependsOnRuleInsideAnotherParent_ThatDidNotRun_IsSkipped()
        {
            Rule failing = New("Failing", "false"), inner = New("Inner"), dependent = New("Dependent");
            dependent.DependsOnRuleId = inner.Id;
            dependent.Priority = 10;
            var workflow = Create(dependent, New("Parent", "true", failing, inner));

            workflow.Execute(X).Last().SkippedByRuleId.Should().Be(inner.Id, "the parent stopped before it got there");
            workflow.Execute(dependent.Id, X).SkippedByRuleId.Should().Be(inner.Id, "running it by id gives the same answer");

            failing.Expression = "true";
            workflow.Execute(X).Should().OnlyContain(r => r.Success);
        }

        [Fact]
        public void ById_DependencyThatAFullRunWouldSkip_IsNotRunEither()
        {
            Rule gate = New("Gate", "false"), inner = New("Inner"), wanted = New("Wanted");
            var parent = New("Parent", "true", inner);
            parent.DependsOnRuleId = gate.Id;
            wanted.DependsOnRuleId = inner.Id;
            var workflow = Create(wanted, parent, gate);
            var order = Record(workflow);

            workflow.Execute(X).Single(r => r.RuleId == wanted.Id).Success.Should().BeFalse();
            order.Should().Equal("Gate");

            order.Clear();
            workflow.Execute(wanted.Id, X).Success.Should().BeFalse();
            order.Should().Equal("Gate");
        }

        [Fact]
        public void ById_RunsNothingTwice()
        {
            // Needs both "Outer" and the rule inside it.
            Rule inner = New("Inner"), a = New("A"), b = New("B");
            var outer = New("Outer", "true", inner);
            a.DependsOnRuleId = outer.Id;
            b.DependsOnRuleId = inner.Id;
            var wanted = New("Wanted", "true", a, b);
            var workflow = Create(wanted, outer);
            var order = Record(workflow);

            workflow.Execute(wanted.Id, X).Success.Should().BeTrue();

            order.Should().Equal("Inner", "Outer", "A", "B", "Wanted");
        }

        [Fact]
        public void SwitchedOffOrMissingDependency_DoesNotCountButIsReported()
        {
            Rule off = New("Off", "false"), child = New("Child");
            off.IsActive = false;
            child.DependsOnRuleId = off.Id;
            var workflow = Create(New("Parent", "true", child), off);

            workflow.Execute(X).Single().Success.Should().BeTrue();
            workflow.ValidateAll().Should().ContainSingle(e => e.ErrorType == ValidationErrorType.MissingDependency);

            child.DependsOnRuleId = Guid.NewGuid();
            var dependent = New("Dependent");
            dependent.DependsOnRuleId = child.Id;
            workflow.Rules.Add(dependent);
            workflow.ValidateAll().Should().ContainSingle("only the missing rule is wrong, not what depends on it")
                .Which.ErrorType.Should().Be(ValidationErrorType.MissingDependency);
        }

        [Theory]
        [InlineData("a", "a")]         // itself
        [InlineData("a", "b", "b", "a")]
        [InlineData("a1", "b", "b", "a")] // b waits for all of a, but a1 inside it waits for b
        [InlineData("a1", "b1", "b2", "a2")] // neither parent can run completely before the other
        [InlineData("a1", "a2", "a2", "a1")]
        public void NoPossibleOrder_IsReported(params string[] dependencies)
        {
            var workflow = Create(New("a", "true", New("a1"), New("a2")), New("b", "true", New("b1"), New("b2")));
            var rules = All(workflow.Rules).ToDictionary(r => r.Description);
            for (var i = 0; i < dependencies.Length; i += 2)
                rules[dependencies[i]].DependsOnRuleId = rules[dependencies[i + 1]].Id;

            workflow.ValidateAll().Should().ContainSingle().Which.ErrorType.Should().Be(ValidationErrorType.CircularReference);
            workflow.Invoking(w => w.Compile(X)).Should().Throw<CircularReferenceException>().WithMessage("*Circular dependency*");
        }

        [Fact]
        public void ChildDependsOnItsParent_IsReportedButHasNoEffect()
        {
            var child = New("Child");
            var workflow = Create(New("Parent", "true", child));
            child.DependsOnRuleId = workflow.Rules[0].Id;

            workflow.ValidateAll().Should().ContainSingle().Which.ErrorType.Should().Be(ValidationErrorType.CircularReference);
            workflow.Execute(X).Single().Success.Should().BeTrue();
        }

        [Fact]
        public void CachedParent_StillAnswersForItsChildRules()
        {
            Rule inner = New("Inner"), dependent = New("Dependent"), outside = New("Outside", "Flags.Value"), child = New("Child");
            dependent.DependsOnRuleId = inner.Id;
            child.DependsOnRuleId = outside.Id;
            var parent = New("Parent", "true", inner, child);
            parent.CacheDuration = TimeSpan.FromMinutes(5);
            var workflow = Create(parent, dependent, outside);
            workflow.Compile(X, additionalNamespaces: ["RoslynRules.Tests.WorkflowTests"]);
            var order = Record(workflow);

            foreach (var isOutsideFine in new[] { true, false, true })
            {
                Flags.Value = isOutsideFine;
                var results = workflow.Execute(X).ToDictionary(r => r.RuleDescription);
                results["Parent"].Success.Should().Be(isOutsideFine, "a cached result must not hide that its child would be skipped");
                results["Dependent"].Success.Should().BeTrue();
            }
            order.Count(name => name == "Parent").Should().Be(2, "the third run is the same as the first");
        }

        // ==================== RANDOM WORKFLOWS ====================

        [Fact]
        public async Task RandomWorkflows_RespectEveryDependency()
        {
            var token = TestContext.Current.CancellationToken;
            var compiler = new ExpressionCompiler();
            int possible = 0, impossible = 0, skipped = 0;

            for (var seed = 0; seed < 700; seed++)
            {
                var random = new Random(seed);
                var workflow = Create(Enumerable.Range(0, random.Next(1, 6)).Select(_ => RandomRule(random, 0)).ToArray());
                var rules = All(workflow.Rules).ToList();
                foreach (var rule in rules.Where(_ => random.Next(3) == 0))
                    rule.DependsOnRuleId = rules[random.Next(rules.Count)].Id;
                try
                {
                    workflow.Compile(X, compiler: compiler);
                }
                catch (CircularReferenceException)
                {
                    impossible++;
                    continue;
                }
                possible++;

                var events = new List<(bool Started, Rule Rule, bool Success)>();
                foreach (var rule in rules)
                {
                    rule.OnRuleExecuting += (_, e) => { lock (events) events.Add((true, e.Rule, false)); };
                    rule.OnRuleExecuted += (_, e) => { lock (events) events.Add((false, e.Rule, e.Result.Success)); };
                }

                var buffered = new List<RuleResult>();
                var streamed = new List<RuleResult>();
                var runs = new List<RuleResult[]> { Check(() => workflow.Execute(X).ToArray()), Check(() => workflow.ExecuteParallel(X)) };
                runs.Add(await CheckAsync(() => workflow.ExecuteParallelAsync(X, token)));
                runs.Add(await CheckAsync(async () => { await foreach (var r in workflow.ExecuteAsync(X, token)) streamed.Add(r); return streamed.ToArray(); }));
                runs.Add(await CheckAsync(async () => { await foreach (var c in workflow.ExecuteBufferedAsync(X, 2, token)) buffered.AddRange(c); return buffered.ToArray(); }));

                var outcomes = runs.Select(run => All(run).ToDictionary(r => r.RuleId, r => (r.Success, r.SkippedByRuleId))).ToList();
                foreach (var other in outcomes.Skip(1))
                    other.Should().BeEquivalentTo(outcomes[0], "every method gives the same results (seed {0})", seed);
                skipped += outcomes[0].Values.Count(o => o.SkippedByRuleId.HasValue);

                foreach (var rule in rules)
                {
                    var byId = Check(() => [workflow.Execute(rule.Id, X)])[0];
                    if (rule.ParentRule is null && rule.IsActive)
                        byId.Success.Should().Be(outcomes[0][rule.Id].Success, "by id gives the same result as a full run (seed {0})", seed);
                    await CheckAsync(async () => [await workflow.ExecuteAsync(rule.Id, X, token)]);
                }

                RuleResult[] Check(Func<RuleResult[]> run)
                {
                    events.Clear();
                    var results = run();
                    CheckEvents(results);
                    return results;
                }

                async Task<RuleResult[]> CheckAsync(Func<Task<RuleResult[]>> run)
                {
                    events.Clear();
                    var results = await run();
                    CheckEvents(results);
                    return results;
                }

                void CheckEvents(RuleResult[] results)
                {
                    events.Where(e => e.Started).Select(e => e.Rule).Should().OnlyHaveUniqueItems("no rule runs twice (seed {0})", seed);
                    var succeeded = new HashSet<Guid>();
                    foreach (var (started, rule, success) in events)
                    {
                        if (!started && success)
                            succeeded.Add(rule.Id);
                        if (started && DependencyOf(rule, rules) is { } dependency)
                            succeeded.Should().Contain(dependency.Id, "'{0}' runs after it succeeded (seed {1})", rule.Id, seed);
                    }
                    foreach (var result in All(results).Where(r => r.SkippedByRuleId.HasValue))
                        succeeded.Should().NotContain(result.SkippedByRuleId!.Value, "seed {0}", seed);
                }
            }

            // Otherwise the test would not say much.
            possible.Should().BeGreaterThan(200);
            impossible.Should().BeGreaterThan(20);
            skipped.Should().BeGreaterThan(50);
        }

        private static Rule RandomRule(Random random, int depth)
        {
            var children = depth < 3 ? Enumerable.Range(0, random.Next(0, 4 - depth)).Select(_ => RandomRule(random, depth + 1)).ToArray() : [];
            var rule = New("", random.Next(6) == 0 ? "false" : "true", children);
            rule.IsActive = random.Next(12) != 0;
            rule.Priority = random.Next(3);
            return rule;
        }

        // The rule it has to wait for, worked out separately from the engine.
        private static Rule? DependencyOf(Rule rule, List<Rule> rules)
        {
            static IEnumerable<Rule> SelfAndParents(Rule? r) { for (; r is not null; r = r.ParentRule) yield return r; }
            var dependency = rules.SingleOrDefault(r => r.Id == rule.DependsOnRuleId);
            return dependency is null || SelfAndParents(dependency).Any(r => !r.IsActive) ||
                SelfAndParents(dependency).Contains(rule) || SelfAndParents(rule).Contains(dependency) ? null : dependency;
        }
    }

    public static class Flags
    {
        public static bool Value { get; set; }
    }
}
