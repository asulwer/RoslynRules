using FluentAssertions;
using RoslynRules.Compiler;
using RoslynRules.Exceptions;
using RoslynRules.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using Workflow = global::RoslynRules.Models.Workflow;

namespace RoslynRules.Tests.Core
{
    /// <summary>
    /// An expression decides whether a rule succeeds. Only an action can change something.
    /// </summary>
    public class ExpressionChangesValueTests
    {
        public class Customer
        {
            public bool IsVip { get; set; }
            public int Age { get; set; } = 30;
            public int Points = 1;
            public string? Name { get; set; }
            public List<int> Scores { get; } = new() { 1, 5, 9 };
        }

        public class Point
        {
            public int X { get; set; }
            public Point? Next { get; set; }
        }

        private static RuleParameter[] Input(Customer customer) => [new("c", typeof(Customer), customer), new("total", typeof(int), 5)];

        [Theory]
        [InlineData("c.IsVip = true", "c.IsVip = true")]
        [InlineData("(c.Age = 5) > 1", "c.Age = 5")]
        [InlineData("(c.Age += 5) > 1", "c.Age += 5")]
        [InlineData("(c.Name ??= \"x\") == \"x\"", "c.Name ??= \"x\"")]
        [InlineData("c.Age++ > 1", "c.Age++")]
        [InlineData("--c.Age > 1", "--c.Age")]
        [InlineData("(c.Scores[0] = 2) > 1", "c.Scores[0] = 2")]
        [InlineData("total++ > 1", "total++")]
        [InlineData("c.Age > 18 && (total = 3) > 1", "total = 3")]
        [InlineData("c.Scores.All(s => (c.Age = s) > 0)", "c.Age = s")]
        [InlineData("int.TryParse(\"7\", out c.Points)", "out c.Points")]
        [InlineData("System.Threading.Interlocked.Increment(ref c.Points) > 0", "ref c.Points")]
        [InlineData("new System.Func<bool>(() => { (c.Age, var x) = (1, 2); return x > 0; })()", "(c.Age, var x) = (1, 2)")]
        [InlineData("(await Task.FromResult(c.Age = 5)) > 1", "c.Age = 5")]
        [InlineData("true; c.Age = 5", "c.Age = 5")]
        [InlineData("new[] { c.Age = 5 }.Length > 0", "c.Age = 5")]
        [InlineData("new[] { total = 5 }.Length > 0", "total = 5")]
        [InlineData("new ExpressionChangesValueTests.Point { X = c.Age = 5 }.X > 0", "c.Age = 5")]
        public void Change_IsRefused(string expression, string change)
        {
            var customer = new Customer();
            var rule = new Rule { Description = "VIP", Expression = expression };
            var workflow = new Workflow { Rules = { rule } };

            ((Action)(() => rule.Validate())).Should().Throw<RuleValidationException>().WithMessage($"*'VIP'*'{change.Replace("*", "\\*")}'*==*action*");
            ((Action)workflow.Validate).Should().Throw<RuleValidationException>().WithMessage($"*'{change}'*");
            var error = workflow.ValidateAll().Should().ContainSingle().Which;
            error.ErrorType.Should().Be(ValidationErrorType.ExpressionChangesValue);
            error.EntityId.Should().Be(rule.Id);

            ((Action)(() => workflow.Execute(Input(customer)).ToList())).Should().Throw<RuleCompilationException>()
                .Which.Should().Match<RuleCompilationException>(e => e.RuleId == rule.Id && e.Message.Contains($"'{change}'"));
            ((Action)(() => rule.ValidateSemantics(new ExpressionCompiler(), Input(customer)))).Should().Throw<RuleCompilationException>();
            customer.Should().BeEquivalentTo(new Customer());
        }

        [Theory]
        [InlineData("c.IsVip == false && c.Age >= 18 && c.Age <= 65 && c.Age != 5")]
        [InlineData("new ExpressionChangesValueTests.Point { X = c.Age, Next = new() { X = 2 } }.X == 30")]
        [InlineData("new Dictionary<string, int> { [\"a = b\"] = 1 }.Count == 1")]
        [InlineData("(new { Value = c.Age }).Value == 30")]
        [InlineData("int.TryParse(\"7\", out var n) && n == 7")]
        [InlineData("int.TryParse(\"7\", out _)")]
        [InlineData("c is { Age: var age } && age == 30")]
        [InlineData("c.Scores.Aggregate(0, (sum, s) => sum += s) == 15")]
        [InlineData("new System.Func<bool>(() => { var n = 0; for (var i = 0; i < 3; i++) n += i; foreach (var s in c.Scores) n++; (n, var x) = (n + 1, 2); return n == 7; })()")]
        [InlineData("$\"{c.Age}=30\" == \"30=30\"")]
        [InlineData("-c.Age < 0 && !c.IsVip && - -c.Age == 30")]
        [InlineData("string.Join(separator: \"=\", values: new[] { \"a\", \"b\" }) == \"a=b\"")]
        public void WhatDoesNotChangeData_IsAllowed(string expression)
        {
            var workflow = new Workflow { Rules = { new Rule { Expression = expression } } };
            workflow.Compile(Input(new Customer()), ["RoslynRules.Tests.Core"]);

            workflow.Validate();
            workflow.Execute(Input(new Customer())).Single().Should().Match<RuleResult>(r => r.Success && r.Exception == null);
        }

        [Fact]
        public void Action_CanChangeValues()
        {
            var customer = new Customer();
            var workflow = new Workflow { Rules = { new Rule { Expression = "c.Age >= 18", Action = "c.IsVip = true; c.Age++" } } };

            workflow.Validate();
            workflow.Execute(Input(customer)).Single().Success.Should().BeTrue();
            customer.Should().BeEquivalentTo(new Customer { IsVip = true, Age = 31 });
        }

        [Fact]
        public void ChildRule_IsCheckedToo()
        {
            var child = new Rule { Description = "Child", Expression = "c.IsVip = true" };
            var workflow = new Workflow { Rules = { new Rule { Expression = "true", ChildRules = { child } } } };

            workflow.ValidateAll().Should().ContainSingle().Which.EntityId.Should().Be(child.Id);
        }

        [Fact]
        public void SyntaxError_IsReportedOnlyOnce()
            => new Workflow { Rules = { new Rule { Expression = "c.IsVip = = true" } } }.ValidateAll()
                .Should().ContainSingle().Which.ErrorType.Should().Be(ValidationErrorType.SyntaxError);
    }
}
