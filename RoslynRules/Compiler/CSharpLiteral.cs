using System;
using System.Globalization;
using System.Text;

namespace RoslynRules.Compiler
{
    /// <summary>
    /// Writes values as C# source code. The result means the same on every machine: it does not depend on
    /// the culture or the time zone.
    /// </summary>
    internal static class CSharpLiteral
    {
        /// <summary>
        /// Returns the code for a value, or null when there is none for its type.
        /// </summary>
        public static string? TryFormat(object? value) => value switch
        {
            null => "null",
            string text => Quote(text, '"'),
            char character => Quote(character.ToString(), '\''),
            bool boolean => boolean ? "true" : "false",
            float.NaN => "float.NaN",
            float.PositiveInfinity => "float.PositiveInfinity",
            float.NegativeInfinity => "float.NegativeInfinity",
            float number => Invariant(number) + "f",
            double.NaN => "double.NaN",
            double.PositiveInfinity => "double.PositiveInfinity",
            double.NegativeInfinity => "double.NegativeInfinity",
            double number => Invariant(number) + "d",
            decimal number => Invariant(number) + "m",
            byte or sbyte or short or ushort or int or uint or long or ulong => Invariant((IFormattable)value),
            Enum member => Format(member),
            Guid guid => $"Guid.Parse(\"{guid:D}\")",
            DateTime date => Format(date),
            DateTimeOffset date => $"new System.DateTimeOffset({Format(date.DateTime)}, {Format(date.Offset)})",
            TimeSpan time => Format(time),
            DateOnly date => $"new System.DateOnly({date.Year}, {date.Month}, {date.Day})",
            TimeOnly time => $"new System.TimeOnly({Invariant(time.Ticks)}L)",
            _ => null
        };

        private static string Invariant(IFormattable value) => value.ToString(null, CultureInfo.InvariantCulture);

        private static string Format(DateTime date)
        {
            var kind = date.Kind == DateTimeKind.Unspecified ? "" : $", System.DateTimeKind.{date.Kind}";
            var fraction = date.Ticks % TimeSpan.TicksPerSecond;
            return $"new System.DateTime({date.Year}, {date.Month}, {date.Day}, {date.Hour}, {date.Minute}, {date.Second}{kind})" +
                (fraction == 0 ? "" : $".AddTicks({fraction})");
        }

        private static string Format(TimeSpan time) => time.Ticks % TimeSpan.TicksPerSecond == 0
            ? $"new System.TimeSpan({Invariant(time.Days)}, {Invariant(time.Hours)}, {Invariant(time.Minutes)}, {Invariant(time.Seconds)})"
            : $"new System.TimeSpan({Invariant(time.Ticks)}L)";

        private static string Format(Enum member)
        {
            var type = TypeNameResolver.GetTypeName(member.GetType());

            // Combined flags and values without a name are written as a number.
            return Enum.IsDefined(member.GetType(), member) ? $"{type}.{member}" : $"({type})({member:D})";
        }

        private static string Quote(string text, char quote)
        {
            var code = new StringBuilder(text.Length + 2).Append(quote);
            foreach (var character in text)
            {
                if (character == '\\' || character == quote)
                    code.Append('\\').Append(character);
                else if (character is '\u2028' or '\u2029' || char.IsControl(character) || char.IsSurrogate(character))
                    code.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture)); // line breaks would end the literal
                else
                    code.Append(character);
            }
            return code.Append(quote).ToString();
        }
    }
}
