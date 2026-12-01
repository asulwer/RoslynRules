using FluentAssertions;
using RoslynRules.Aot;
using RoslynRules.Exceptions;
using RoslynRules.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace RoslynRules.Tests.Aot
{
    /// <summary>
    /// Validates the AOT binding path (<see cref="Rule.BindCompiled"/> /
    /// <see cref="Workflow.BindCompiled"/>): rules execute from pre-built, reflection-free
    /// invokers without any Roslyn compilation. The invokers here are hand-written to stand in
    /// for what the source generator will emit.
    /// </summary>
    public class BindCompiledTests
    {
        private sealed class DictionaryProvider : ICompiledRuleProvider
        {
            private readonly Dictionary<Guid, CompiledRuleBinding> _map = new();

            public DictionaryProvider Add(Guid id, CompiledRuleBinding binding)
            {
                _map[id] = binding;
                return this;
            }

            public bool TryGetBinding(Guid ruleId, [NotNullWhen(true)] out CompiledRuleBinding? binding)
                => _map.TryGetValue(ruleId, out binding);
        }

        [Fact]
        public void BindCompiled_SyncExpression_ExecutesWithoutRoslyn()
        {
            var rule = new Rule { Description = "positive", Expression = "x > 0" };
            var provider = new DictionaryProvider().Add(rule.Id, new CompiledRuleBinding
            {
                Parameter = new RuleParameter("x", typeof(int)),
                Expression = v => (int)v! > 0
            });

            rule.BindCompiled(provider);

            rule.Execute(new RuleParameter("x", typeof(int), 5)).Success.Should().BeTrue();
            rule.Execute(new RuleParameter("x", typeof(int), -3)).Success.Should().BeFalse();
        }

        [Fact]
        public void BindCompiled_SyncAction_ReturnsValue()
        {
            var rule = new Rule { Description = "double", Action = "x * 2" };
            var provider = new DictionaryProvider().Add(rule.Id, new CompiledRuleBinding
            {
                Parameter = new RuleParameter("x", typeof(int)),
                Action = v => (object)((int)v! * 2)
            });

            rule.BindCompiled(provider);

            var result = rule.Execute(new RuleParameter("x", typeof(int), 21));
            result.Success.Should().BeTrue();
            result.Value.Should().Be(42);
        }

        [Fact]
        public async Task BindCompiled_AsyncExpression_IsAwaited()
        {
            var rule = new Rule { Description = "async positive", Expression = "await Task.FromResult(x > 0)" };
            var provider = new DictionaryProvider().Add(rule.Id, new CompiledRuleBinding
            {
                Parameter = new RuleParameter("x", typeof(int)),
                ExpressionAsync = async v =>
                {
                    await Task.Yield();
                    return (object)((int)v! > 0);
                }
            });

            rule.BindCompiled(provider);

            (await rule.ExecuteAsync(new RuleParameter("x", typeof(int), 7))).Success.Should().BeTrue();
            (await rule.ExecuteAsync(new RuleParameter("x", typeof(int), 0))).Success.Should().BeFalse();
        }

        [Fact]
        public void BindCompiled_ChildRules_AreBoundAndExecuted()
        {
            var parent = new Rule { Description = "parent", Expression = "x > 0" };
            var child = new Rule { Description = "child", Expression = "x < 100" };
            parent.ChildRules.Add(child);

            var provider = new DictionaryProvider()
                .Add(parent.Id, new CompiledRuleBinding
                {
                    Parameter = new RuleParameter("x", typeof(int)),
                    Expression = v => (int)v! > 0
                })
                .Add(child.Id, new CompiledRuleBinding
                {
                    Parameter = new RuleParameter("x", typeof(int)),
                    Expression = v => (int)v! < 100
                });

            parent.BindCompiled(provider);

            parent.Execute(new RuleParameter("x", typeof(int), 50)).Success.Should().BeTrue();
            // Child fails (>= 100) → parent fails.
            parent.Execute(new RuleParameter("x", typeof(int), 150)).Success.Should().BeFalse();
        }

        [Fact]
        public void Workflow_BindCompiled_BindsAllActiveRules()
        {
            var r1 = new Rule { Description = "r1", Expression = "x >= 18" };
            var r2 = new Rule { Description = "r2", Expression = "x < 65" };
            var workflow = new Workflow { Description = "age range", Rules = { r1, r2 } };

            var provider = new DictionaryProvider()
                .Add(r1.Id, new CompiledRuleBinding { Parameter = new RuleParameter("x", typeof(int)), Expression = v => (int)v! >= 18 })
                .Add(r2.Id, new CompiledRuleBinding { Parameter = new RuleParameter("x", typeof(int)), Expression = v => (int)v! < 65 });

            workflow.BindCompiled(provider);

            var results = workflow.Execute(new RuleParameter("x", typeof(int), 40)).ToList();
            results.Should().HaveCount(2);
            results.All(r => r.Success).Should().BeTrue();
        }

        [Fact]
        public void BindCompiled_WrapperTypeParameter_Executes()
        {
            var rule = new Rule { Description = "point", Expression = "p.X + p.Y > 5" };
            var provider = new DictionaryProvider().Add(rule.Id, new CompiledRuleBinding
            {
                Parameter = new RuleParameter("p", typeof(Point)),
                Expression = v => { var p = (Point)v!; return p.X + p.Y > 5; }
            });

            rule.BindCompiled(provider);

            rule.Execute(new RuleParameter("p", typeof(Point), new Point { X = 3, Y = 4 })).Success.Should().BeTrue();
            rule.Execute(new RuleParameter("p", typeof(Point), new Point { X = 1, Y = 1 })).Success.Should().BeFalse();
        }

        [Fact]
        public void BindCompiled_LocksRuleAfterBinding()
        {
            var rule = new Rule { Description = "locked", Expression = "x > 0" };
            var provider = new DictionaryProvider().Add(rule.Id, new CompiledRuleBinding
            {
                Parameter = new RuleParameter("x", typeof(int)),
                Expression = v => (int)v! > 0
            });

            rule.BindCompiled(provider);

            // Mutating after binding must throw, exactly as after Compile().
            var act = () => rule.Expression = "x < 0";
            act.Should().Throw<RuleCompilationException>();
        }

        [Fact]
        public void BindCompiled_NullProvider_Throws()
        {
            var rule = new Rule { Description = "r", Expression = "x > 0" };
            var act = () => rule.BindCompiled(null!);
            act.Should().Throw<ArgumentNullException>();
        }

        private sealed class Point
        {
            public int X { get; set; }
            public int Y { get; set; }
        }
    }
}
