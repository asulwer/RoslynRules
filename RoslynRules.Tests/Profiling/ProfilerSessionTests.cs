using FluentAssertions;
using RoslynRules.Aot;
using RoslynRules.Exceptions;
using RoslynRules.Models;
using RoslynRules.Profiling;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace RoslynRules.Tests.Profiling
{
    public class ProfilerSessionTests
    {
        private const string Sleep20 = "new System.Func<bool>(() => { System.Threading.Thread.Sleep(20); return true; })()";
        private static readonly RuleParameter X = new("x", typeof(int), 1);

        private static Workflow Compiled(params Rule[] rules)
        {
            var workflow = new Workflow { Rules = rules.ToList() };
            workflow.Compile(X);
            return workflow;
        }

        public enum Mode { Sequential, Parallel, Async, ParallelAsync, Buffered }

        private static async Task Run(Workflow workflow, Mode mode)
        {
            switch (mode)
            {
                case Mode.Sequential: workflow.Execute(X).ToList(); break;
                case Mode.Parallel: workflow.ExecuteParallel(X); break;
                case Mode.Async: await foreach (var _ in workflow.ExecuteAsync(X)) { } break;
                case Mode.ParallelAsync: await workflow.ExecuteParallelAsync(X); break;
                case Mode.Buffered: await foreach (var _ in workflow.ExecuteBufferedAsync(X)) { } break;
            }
        }

        [Theory]
        [InlineData(Mode.Sequential)]
        [InlineData(Mode.Parallel)]
        [InlineData(Mode.Async)]
        [InlineData(Mode.ParallelAsync)]
        [InlineData(Mode.Buffered)]
        public async Task ChildrenNest_DependentsAreSiblings_InEveryMode(Mode mode)
        {
            var parent = new Rule { Description = "Parent", Expression = "true" };
            var child = new Rule { Description = "Child", Expression = "true" };
            child.ChildRules.Add(new Rule { Description = "Grandchild", Expression = "true" });
            parent.ChildRules.Add(child);
            parent.ChildRules.Add(new Rule { Description = "Child 2", Expression = "true" });
            var dependent = new Rule { Description = "Dependent", Expression = "true", DependsOnRuleId = parent.Id };
            var others = Enumerable.Range(0, 6).Select(i => new Rule { Description = $"Other {i}", Expression = "true" });
            var workflow = Compiled(others.Append(parent).Append(dependent).ToArray());

            using var session = ProfilerSession.Start(workflow);
            await Run(workflow, mode);
            await Run(workflow, mode);
            var report = session.Report();

            report.Roots.Should().HaveCount(16);
            foreach (var node in report.Roots.Where(r => r.Description == "Parent"))
            {
                node.Children.Select(c => c.Description).Should().Equal("Child", "Child 2");
                node.Children[0].Children.Should().ContainSingle().Which.Description.Should().Be("Grandchild");
            }
            report.Roots.Where(r => r.Description != "Parent").Should().OnlyContain(r => r.Children.Count == 0);
            report.Roots.Where(r => r.Description == "Dependent").Should().HaveCount(2)
                .And.OnlyContain(r => r.DependsOnRuleId == parent.Id);
            report.Rules.Should().HaveCount(11).And.OnlyContain(r => r.Calls == 2);
            AssertValidSpeedscope(report);
        }

        [Fact]
        public void SelfTime_ExcludesChildren_AndDependents()
        {
            var parent = new Rule { Description = "Parent", Expression = Sleep20 };
            parent.ChildRules.Add(new Rule { Description = "Child", Expression = Sleep20 });
            var dependent = new Rule { Description = "Dependent", Expression = Sleep20, DependsOnRuleId = parent.Id };
            var workflow = Compiled(parent, dependent);

            using var session = ProfilerSession.Start(workflow);
            workflow.Execute(X).ToList();
            var rules = session.Report().Rules.ToDictionary(r => r.Description);

            rules["Child"].SelfMs.Should().Be(rules["Child"].TotalMs).And.BeGreaterThan(15);
            rules["Parent"].SelfMs.Should().BeGreaterThan(15);
            rules["Parent"].TotalMs.Should().BeApproximately(rules["Parent"].SelfMs + rules["Child"].TotalMs, 0.01);
            rules["Dependent"].TotalMs.Should().BeGreaterThan(15);
        }

        [Theory]
        [InlineData(Mode.Sequential)]
        [InlineData(Mode.Async)]
        public async Task Outcomes_AreRecorded(Mode mode)
        {
            var failed = new Rule { Description = "Failed", Expression = "x > 100", Priority = 9 };
            var cancelled = new Rule { Description = "Cancelled", Expression = "false", Priority = 5 };
            cancelled.OnRuleExecuting += (_, e) => e.Cancel = true;
            var workflow = Compiled(
                failed,
                new Rule { Description = "Skipped", Expression = "true", DependsOnRuleId = failed.Id, Priority = 8 },
                new Rule { Description = "Threw", Expression = "1 / (x - 1) == 1", Priority = 7 },
                new Rule { Description = "Cached", Expression = "x > 100", CacheDuration = TimeSpan.FromMinutes(1), Priority = 6 },
                cancelled,
                new Rule { Description = "Passed", Expression = "true" });
            await Run(workflow, mode); // fills the cache

            using var session = ProfilerSession.Start(workflow);
            await Run(workflow, mode);
            var report = session.Report();

            report.Roots.Select(r => (r.Description, r.Outcome, r.Success)).Should().Equal(
                ("Failed", RuleOutcome.Failed, false),
                ("Skipped", RuleOutcome.SkippedByDependency, false),
                ("Threw", RuleOutcome.Threw, false),
                ("Cached", RuleOutcome.Cached, false),
                ("Cancelled", RuleOutcome.Cancelled, true),
                ("Passed", RuleOutcome.Passed, true));
            FrameNames(report).Should().BeEquivalentTo(
                "Failed [failed]", "Skipped (after Failed) [skipped]", "Threw [threw]", "Cached [cached]", "Cancelled [cancelled]", "Passed");
        }

        [Theory]
        [InlineData(Mode.Sequential)]
        [InlineData(Mode.Async)]
        public async Task TimedOutChild_IsRecorded_AndLeftoverWorkIsCutOff(Mode mode)
        {
            var slow = new Rule { Description = "Slow", Expression = "true", Timeout = TimeSpan.FromMilliseconds(150) };
            var expression = mode == Mode.Async
                ? "await System.Threading.Tasks.Task.Delay(600).ContinueWith(_ => true)"
                : "new System.Func<bool>(() => { System.Threading.Thread.Sleep(600); return true; })()";
            slow.ChildRules.Add(new Rule { Description = "Leftover", Expression = expression });
            var parent = new Rule { Description = "Parent", Expression = "true" };
            parent.ChildRules.Add(slow);
            var workflow = new Workflow { Rules = { parent } };
            workflow.Compile(X, new[] { "System.Threading.Tasks" });

            using var session = ProfilerSession.Start(workflow);
            await FluentActions.Awaiting(() => Run(workflow, mode)).Should().ThrowAsync<RuleTimeoutException>();
            await Task.Delay(1000, TestContext.Current.CancellationToken);
            var report = session.Report();

            var root = report.Roots.Should().ContainSingle().Which;
            root.Outcome.Should().Be(RuleOutcome.Threw);
            var timedOut = root.Children.Should().ContainSingle().Which;
            timedOut.Outcome.Should().Be(RuleOutcome.TimedOut);
            timedOut.Children.Should().OnlyContain(c => c.DurationMs <= timedOut.DurationMs);
            timedOut.SelfMs.Should().BeGreaterThanOrEqualTo(0);
            AssertValidSpeedscope(report);
        }

        [Fact]
        public async Task OverlappingAsyncRules_GetTheirOwnLanes_AndLanesAreReused()
        {
            Rule Delay(string name, Guid? after = null) => new()
            {
                Description = name,
                Expression = "await System.Threading.Tasks.Task.Delay(100).ContinueWith(_ => true)",
                DependsOnRuleId = after
            };
            var a = Delay("A");
            var workflow = Compiled(a, Delay("B"), Delay("C"), Delay("D", after: a.Id));

            using var session = ProfilerSession.Start(workflow);
            await workflow.ExecuteParallelAsync(X, TestContext.Current.CancellationToken);

            AssertValidSpeedscope(session.Report()).Should().Be(3, "A, B and C overlap, and D can follow on a free lane");
        }

        [Fact]
        public void NothingIsRecorded_OutsideTheSession()
        {
            var workflow = Compiled(new Rule { Expression = "true" });
            workflow.Execute(X).ToList();

            var session = ProfilerSession.Start(workflow);
            workflow.Execute(X).ToList();
            session.Dispose();
            workflow.Execute(X).ToList();

            session.Report().Roots.Should().ContainSingle();
        }

        [Fact]
        public void OneSessionPerWorkflow()
        {
            var workflow = Compiled(new Rule { Expression = "true" });
            var first = ProfilerSession.Start(workflow);

            FluentActions.Invoking(() => ProfilerSession.Start(workflow)).Should().Throw<InvalidOperationException>();

            first.Dispose();
            using var second = ProfilerSession.Start(workflow);
            first.Dispose(); // must not detach the second session
            workflow.Execute(X).ToList();
            second.Report().Roots.Should().ContainSingle();
        }

        [Fact]
        public void EmptyReport_IsStillAValidFile()
        {
            using var session = ProfilerSession.Start(Compiled(new Rule { Expression = "true" }));
            var report = session.Report();

            report.Roots.Should().BeEmpty();
            AssertValidSpeedscope(report).Should().Be(0);
        }

        [Fact]
        public void BoundWorkflow_CanBeProfiled()
        {
            var rule = new Rule { Description = "Bound", Expression = "x > 0" };
            var workflow = new Workflow { Rules = { rule } };
            workflow.BindCompiled(new SingleProvider(new CompiledRuleBinding { Parameter = X, Expression = v => (int)v! > 0 }));

            using var session = ProfilerSession.Start(workflow);
            workflow.Execute(X).ToList();

            session.Report().Roots.Should().ContainSingle().Which.Outcome.Should().Be(RuleOutcome.Passed);
        }

        [Fact]
        public void WriteSpeedscope_WritesTheJson()
        {
            var workflow = Compiled(new Rule { Description = "Größe \"quoted\"", Expression = "true" });
            using var session = ProfilerSession.Start(workflow);
            workflow.Execute(X).ToList();
            var report = session.Report();
            var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

            try
            {
                report.WriteSpeedscope(path);
                File.ReadAllText(path).Should().Be(report.ToSpeedscopeJson());
            }
            finally
            {
                File.Delete(path);
            }

            FrameNames(report).Should().Equal("Größe \"quoted\"");
        }

        private sealed class SingleProvider(CompiledRuleBinding single) : ICompiledRuleProvider
        {
            public bool TryGetBinding(Guid ruleId, [NotNullWhen(true)] out CompiledRuleBinding? binding)
            {
                binding = single;
                return true;
            }
        }

        private static IEnumerable<string> FrameNames(ProfileReport report)
        {
            using var doc = JsonDocument.Parse(report.ToSpeedscopeJson());
            return doc.RootElement.GetProperty("shared").GetProperty("frames").EnumerateArray()
                .Select(f => f.GetProperty("name").GetString()!).ToList();
        }

        /// <summary>
        /// Checks what speedscope requires of evented profiles: ordered timestamps inside the profile's
        /// range, and every frame closed in reverse order of opening. Returns the number of lanes.
        /// </summary>
        private static int AssertValidSpeedscope(ProfileReport report)
        {
            using var doc = JsonDocument.Parse(report.ToSpeedscopeJson());
            var frames = doc.RootElement.GetProperty("shared").GetProperty("frames").GetArrayLength();
            var profiles = doc.RootElement.GetProperty("profiles").EnumerateArray().ToList();
            var opened = 0;

            foreach (var profile in profiles)
            {
                var open = new Stack<int>();
                var last = profile.GetProperty("startValue").GetDouble();
                foreach (var e in profile.GetProperty("events").EnumerateArray())
                {
                    var at = e.GetProperty("at").GetDouble();
                    at.Should().BeGreaterThanOrEqualTo(last);
                    last = at;
                    var frame = e.GetProperty("frame").GetInt32();
                    frame.Should().BeInRange(0, frames - 1);
                    if (e.GetProperty("type").GetString() == "O") { open.Push(frame); opened++; }
                    else open.Pop().Should().Be(frame);
                }
                open.Should().BeEmpty();
                last.Should().BeLessThanOrEqualTo(profile.GetProperty("endValue").GetDouble());
            }

            int Count(ProfileNode n) => 1 + n.Children.Sum(Count);
            opened.Should().Be(report.Roots.Sum(Count));
            return profiles.Count;
        }
    }
}
