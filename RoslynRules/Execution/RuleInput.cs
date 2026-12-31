using RoslynRules.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace RoslynRules.Execution
{
    /// <summary>
    /// What a run gets as input: one parameter or several. One parameter needs no extra memory.
    /// </summary>
    internal readonly struct RuleInput
    {
        private readonly RuleParameter _first;
        private readonly RuleParameter[]? _several;

        private RuleInput(RuleParameter first, RuleParameter[]? several)
        {
            _first = first;
            _several = several;
        }

        public static implicit operator RuleInput(RuleParameter parameter) => new(parameter, null);

        /// <summary>Copies the list, so that changing it later has no effect on a run.</summary>
        /// <exception cref="ArgumentException">Thrown when the list is empty, or has an empty place or the same name twice.</exception>
        public static RuleInput From(IEnumerable<RuleParameter> parameters)
        {
            ArgumentNullException.ThrowIfNull(parameters);

            var list = parameters.ToArray();
            if (list.Length == 0)
                throw new ArgumentException("At least one parameter is needed.", nameof(parameters));

            var names = new HashSet<string>(list.Length, StringComparer.Ordinal);
            foreach (var parameter in list)
            {
                if (parameter is null)
                    throw new ArgumentException("The list contains null instead of a parameter.", nameof(parameters));
                if (!names.Add(parameter.Name))
                    throw new ArgumentException($"There is more than one parameter with the name '{parameter.Name}'.", nameof(parameters));
            }

            return new RuleInput(list[0], list.Length == 1 ? null : list);
        }

        public int Count => _several?.Length ?? 1;
        public RuleParameter First => _first;

        public RuleParameter[] ToArray() => _several ?? new[] { _first };

        public RuleParameter? Find(string name)
        {
            if (_several is null)
                return string.Equals(_first.Name, name, StringComparison.Ordinal) ? _first : null;
            foreach (var parameter in _several)
            {
                if (string.Equals(parameter.Name, name, StringComparison.Ordinal))
                    return parameter;
            }
            return null;
        }

        /// <summary>The names and types without the values, which must not be kept after a run.</summary>
        public RuleParameter[] ToSchema() => Array.ConvertAll(ToArray(), p => new RuleParameter(p.Name, p.Type));

        /// <summary>The values in the order in which the code of a rule expects them.</summary>
        /// <exception cref="ArgumentNullException">Thrown when a parameter has no value.</exception>
        public object?[] ValuesFor(RuleParameter[] expected)
        {
            var values = new object?[expected.Length];
            for (var i = 0; i < values.Length; i++)
            {
                var name = expected[i].Name;
                values[i] = Find(name)?.Value ?? throw new ArgumentNullException(name, $"The parameter '{name}' has no value.");
            }
            return values;
        }
    }
}
