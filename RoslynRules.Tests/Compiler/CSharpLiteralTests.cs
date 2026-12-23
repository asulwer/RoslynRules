using FluentAssertions;
using RoslynRules.Compiler;
using RoslynRules.Models;
using RoslynRules.Predicates;
using RoslynRules.Templates;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Xunit;
using Workflow = global::RoslynRules.Models.Workflow;

namespace RoslynRules.Tests.Compiler
{
    /// <summary>
    /// Values written into expressions must come back unchanged, on every machine.
    /// </summary>
    public class CSharpLiteralTests
    {
        [Flags]
        public enum Options { None = 0, A = 1, B = 2 }

        public static TheoryData<object> Values => new()
        {
            "Alice", "O\"Connor \\ 'x'", "two\r\nlines\t\0\u2028 \U0001F600", 'a', '\'', '"', '\\', '\n', true, false,
            (byte)5, (sbyte)-5, (short)-300, (ushort)60000, int.MinValue, uint.MaxValue, long.MinValue, long.MaxValue, ulong.MaxValue,
            1.5f, float.MaxValue, float.NaN, float.NegativeInfinity, 1.5, -0.1, 1e300, double.Epsilon, double.NaN, double.PositiveInfinity,
            1.50m, decimal.MinValue, DayOfWeek.Friday, Options.A, Options.A | Options.B, (Options)(-8),
            Guid.Parse("550e8400-e29b-41d4-a716-446655440000"),
            new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Local).AddTicks(1234567),
            new DateTime(2026, 7, 2), DateTime.MinValue, DateTime.MaxValue,
            new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromMinutes(-210)), DateTimeOffset.MaxValue,
            TimeSpan.FromMinutes(5), TimeSpan.FromDays(-3), TimeSpan.FromTicks(-1), TimeSpan.MaxValue, TimeSpan.MinValue,
            new DateOnly(2026, 1, 2), new TimeOnly(3, 4, 5, 6)
        };

        [Theory]
        [MemberData(nameof(Values), DisableDiscoveryEnumeration = true)]
        public void Value_ComesBackUnchanged(object value)
        {
            var previous = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = new CultureInfo("de-DE"); // decimal comma
            string code;
            try
            {
                code = CSharpLiteral.TryFormat(value)!;
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
            }

            // Small integers are written without a type, like in ordinary C#.
            var type = value.GetType();
            var result = TestCompiler.Instance.Compile<Func<int, object>>(
                $"({TypeNameResolver.GetTypeName(type)})({code})", ["x"]).Invoke(0);

            result.Should().BeOfType(type).And.Be(value, "the code was {0}", code);
            if (value is DateTime date)
                ((DateTime)result).Kind.Should().Be(date.Kind);
            if (value is DateTimeOffset offset)
                ((DateTimeOffset)result).Offset.Should().Be(offset.Offset);
        }

        private static bool Run<T>(Rule rule, T value)
        {
            var workflow = new Workflow { Rules = { rule } };
            var result = workflow.Execute(new RuleParameter("x", typeof(T), value)).Single();
            result.Exception.Should().BeNull();
            return result.Success;
        }

        [Fact]
        public void Predicates_CompareWithTheExactValue()
        {
            var limit = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            Run(RulePredicates.GreaterThan("x", limit), limit.AddTicks(1)).Should().BeTrue();
            Run(RulePredicates.GreaterThan("x", limit), limit.AddTicks(-1)).Should().BeFalse();

            Run(RulePredicates.GreaterThan("x", TimeSpan.FromMinutes(5)), TimeSpan.FromMinutes(6)).Should().BeTrue();
            Run(RulePredicates.LessThan("x", DateTimeOffset.UnixEpoch), DateTimeOffset.UnixEpoch.AddTicks(-1)).Should().BeTrue();
            Run(RulePredicates.GreaterThan("x", new DateOnly(2026, 1, 1)), new DateOnly(2026, 1, 2)).Should().BeTrue();
            Run(RulePredicates.InRange("x", -1.5, 1.5), 0.0).Should().BeTrue();
        }

        [Fact]
        public void Predicate_UnsupportedType_SaysSo()
        {
            var create = () => RulePredicates.GreaterThan("x", new KeyValuePair<int, int>(1, 2));

            create.Should().Throw<ArgumentException>().WithMessage("*KeyValuePair*cannot be written*");
        }

        [Fact]
        public void Template_WritesTheExactValue()
        {
            var template = new RuleTemplate { Expression = "x > {limit}", Placeholders = { ["limit"] = PlaceholderKind.Value } };
            var limit = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            Run(template.Instantiate(new() { ["limit"] = limit }), limit.AddTicks(1)).Should().BeTrue();
            Run(template.Instantiate(new() { ["limit"] = limit }), limit).Should().BeFalse();
        }
    }
}
