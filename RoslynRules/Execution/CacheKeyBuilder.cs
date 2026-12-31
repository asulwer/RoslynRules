using RoslynRules.Compiler;
using RoslynRules.Models;
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Dynamic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RoslynRules.Execution
{
    /// <summary>
    /// Builds the key under which a rule caches its result. Two values only get the same key when they
    /// hold exactly the same data, so a rule never returns the result of another input. A value that cannot
    /// be told apart from others that way gets no key, and the rule runs without caching.
    /// </summary>
    internal sealed class CacheKeyBuilder
    {
        // Deeper than any sensible parameter; stops long linked lists from using up the stack.
        private const int MaxDepth = 100;

        // Longer keys are replaced by a hash, because they stay in memory as long as the result.
        private const int MaxLength = 200;

        private readonly StringBuilder _key = new();
        private Dictionary<object, int>? _seen;

        /// <summary>
        /// Returns the key for a value, or null when the result must not be cached.
        /// </summary>
        public static string? Build(RuleInput input)
        {
            try
            {
                var builder = new CacheKeyBuilder();
                if (input.Count == 1)
                    return builder.TryAppend(input.First.Value, null, 0) ? builder.ToKey() : null;

                // The order of a list makes no difference to a rule.
                foreach (var parameter in input.ToArray().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    builder._key.Append(parameter.Name).Append('=');
                    if (!builder.TryAppend(parameter.Value, null, 0))
                        return null;
                }
                return builder.ToKey();
            }
            catch (Exception)
            {
                // For example a list that another thread is changing.
                return null;
            }
        }

        private string ToKey()
        {
            var key = _key.ToString();
            return key.Length <= MaxLength ? key : Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(key)));
        }

        /// <param name="value">The value to add.</param>
        /// <param name="declaredType">The type of the field or item the value is in. Its name is part of the key already.</param>
        /// <param name="depth">How many objects the value is inside of.</param>
        private bool TryAppend(object? value, Type? declaredType, int depth)
        {
            if (value is null)
            {
                _key.Append("null;");
                return true;
            }

            var type = value.GetType();
            if (TryGetText(value, type) is { } text)
            {
                // The type tells 1 and 1L apart, and the length shows where the text ends.
                AppendType(type, declaredType);
                _key.Append(':').Append(text.Length).Append(':').Append(text).Append(';');
                return true;
            }

            if (depth >= MaxDepth)
                return false;

            if (!type.IsValueType)
            {
                // Handles objects that refer to each other, and tells one object used twice from two equal ones.
                _seen ??= new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
                if (_seen.TryGetValue(value, out var number))
                {
                    _key.Append('#').Append(number).Append(';');
                    return true;
                }
                _seen.Add(value, _seen.Count);
            }

            var contents = Contents.Of(type);
            if (!contents.IsKnown)
                return false;

            AppendType(type, declaredType);
            _key.Append('{');
            foreach (var field in contents.Fields)
            {
                if (!TryAppend(field.GetValue(value), field.FieldType, depth + 1))
                    return false;
            }
            if (contents.IsCollection && !TryAppendItems(value, contents, depth))
                return false;
            _key.Append('}');
            return true;
        }

        private void AppendType(Type type, Type? declaredType) => _key.Append(type == declaredType ? "=" : type.FullName);

        private bool TryAppendItems(object collection, Contents contents, int depth)
        {
            // An array with several dimensions, or a dictionary that ignores case, is more than its items.
            if (collection is Array { Rank: > 1 } array)
            {
                for (var i = 0; i < array.Rank; i++)
                    _key.Append(array.GetLowerBound(i)).Append('+').Append(array.GetLength(i)).Append(',');
            }
            foreach (var comparer in contents.Comparers)
                _key.Append(IdOf(comparer.GetValue(collection))).Append(',');

            _key.Append('[');
            foreach (var item in (IEnumerable)collection)
            {
                if (!TryAppend(item, contents.ItemType, depth + 1))
                    return false;
            }
            _key.Append(']');
            return true;
        }

        private static string? TryGetText(object value, Type type)
        {
            if (type.IsEnum)
                return ((Enum)value).ToString("D");

            return value switch
            {
                string text => text,
                char character => character.ToString(),
                DateTime date => Invariant(date.Ticks) + date.Kind,
                DateTimeOffset date => Invariant(date.Ticks) + "/" + Invariant(date.Offset.Ticks),
                TimeSpan time => Invariant(time.Ticks),
                DateOnly date => Invariant(date.DayNumber),
                TimeOnly time => Invariant(time.Ticks),
                Guid guid => guid.ToString("N"),
                decimal number => Invariant(number),
                Uri uri => uri.IsAbsoluteUri + uri.OriginalString,
                Version version => version.ToString(),
                Type of => of.AssemblyQualifiedName,
                JsonElement json => json.GetRawText(),
                JsonDocument json => json.RootElement.GetRawText(),
                JsonNode json => json.ToJsonString(),
                bool boolean => boolean ? "1" : "0",
                IFormattable number when type.IsPrimitive => Invariant(number),
                _ => null
            };
        }

        private static string Invariant(IFormattable value) => value.ToString(null, CultureInfo.InvariantCulture);

        // Unlike a hash code, this number is never used for another object.
        private static long IdOf(object? value) => value is null ? 0 : Ids.GetValue(value, _ => new Id()).Value;

        private static readonly ConditionalWeakTable<object, Id> Ids = new();

        private sealed class Id
        {
            private static long _last;
            public long Value { get; } = System.Threading.Interlocked.Increment(ref _last);
        }

        /// <summary>What there is to compare in the values of a type.</summary>
        private sealed class Contents
        {
            private static readonly ConditionalWeakTable<Type, Contents> Cache = new();

            public bool IsKnown { get; private init; } = true;
            public bool IsCollection { get; private init; }
            public Type? ItemType { get; private init; }
            public FieldInfo[] Fields { get; private init; } = Array.Empty<FieldInfo>();
            public PropertyInfo[] Comparers { get; private init; } = Array.Empty<PropertyInfo>();

            public static Contents Of(Type type) => Cache.GetValue(type, Read);

            [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Not used under Native AOT, see below.")]
            [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Not used under Native AOT, see below.")]
            private static Contents Read(Type type)
            {
                var unknown = new Contents { IsKnown = false };
                var fields = new List<FieldInfo>();

                // All fields, also private ones: a property can return anything, but what it returns
                // depends on them. For a type of the app, down to where it becomes a framework type.
                var current = type;
                for (; current is not null && current != typeof(object) && current != typeof(ValueType); current = current.BaseType)
                {
                    var isFramework = current.IsArray || FrameworkAssembly.Matches(current.Assembly.GetName().Name);
                    if (isFramework && IsKnownCollection(current))
                    {
                        return new Contents
                        {
                            IsCollection = true,
                            ItemType = current.IsArray ? current.GetElementType()
                                : current.GenericTypeArguments is [var itemType] ? itemType : null,
                            Fields = fields.ToArray(),
                            Comparers = current.GetProperties().Where(p => p.Name is "Comparer" or "KeyComparer" or "ValueComparer").ToArray()
                        };
                    }

                    // Some known collections are internal classes that derive from the public one.
                    if (isFramework && DerivesFromKnownCollection(current))
                        continue;

                    // The internals of framework classes include things like locks and cached values. Structs
                    // and tuples are just their fields.
                    if (isFramework && !current.IsValueType && !typeof(ITuple).IsAssignableFrom(current))
                        return unknown;

                    // Native AOT can leave out fields without saying so.
                    if (!RuntimeFeature.IsDynamicCodeSupported)
                        return unknown;

                    fields.AddRange(current.GetFields(
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly));
                }
                return new Contents { Fields = fields.ToArray() };
            }

            // Collections that are nothing more than their items and how they compare them. Others can hold
            // more, like the key of a group or the values of a NameValueCollection, or run a query when read.
            private static readonly HashSet<Type> KnownCollections = new()
            {
                typeof(List<>), typeof(Dictionary<,>), typeof(HashSet<>), typeof(Queue<>), typeof(Stack<>), typeof(LinkedList<>),
                typeof(SortedSet<>), typeof(SortedDictionary<,>), typeof(SortedList<,>), typeof(ArraySegment<>),
                typeof(Collection<>), typeof(ObservableCollection<>), typeof(ReadOnlyCollection<>), typeof(ArrayList), typeof(ExpandoObject),
                typeof(ConcurrentDictionary<,>), typeof(ConcurrentQueue<>), typeof(ConcurrentStack<>), typeof(ConcurrentBag<>),
                typeof(ImmutableArray<>), typeof(ImmutableList<>), typeof(ImmutableDictionary<,>), typeof(ImmutableHashSet<>),
                typeof(ImmutableSortedSet<>), typeof(ImmutableSortedDictionary<,>), typeof(ImmutableQueue<>), typeof(ImmutableStack<>),
                typeof(FrozenDictionary<,>), typeof(FrozenSet<>)
            };

            private static bool DerivesFromKnownCollection(Type type)
            {
                for (var baseType = type.BaseType; baseType is not null; baseType = baseType.BaseType)
                {
                    if (IsKnownCollection(baseType))
                        return true;
                }
                return false;
            }

            private static bool IsKnownCollection(Type type) =>
                type.IsArray || KnownCollections.Contains(type.IsConstructedGenericType ? type.GetGenericTypeDefinition() : type);
        }
    }
}
