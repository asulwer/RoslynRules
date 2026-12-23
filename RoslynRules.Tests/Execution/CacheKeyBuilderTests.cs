using FluentAssertions;
using RoslynRules.Execution;
using RoslynRules.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace RoslynRules.Tests.Execution
{
    /// <summary>
    /// Tests for CacheKeyBuilder reference type handling and structural vs identity hashing.
    /// </summary>
    public class CacheKeyBuilderTests
    {
        [Fact]
        public void Build_SameValueTypeParameters_SameKey()
        {
            var params1 = new RuleParameter("age", typeof(int), 30);
            var params2 = new RuleParameter("age", typeof(int), 30);

            var key1 = CacheKeyBuilder.Build(params1);
            var key2 = CacheKeyBuilder.Build(params2);

            key1.Should().Be(key2);
        }

        [Fact]
        public void Build_DifferentValueTypeParameters_DifferentKey()
        {
            var params1 = new RuleParameter("age", typeof(int), 30);
            var params2 = new RuleParameter("age", typeof(int), 25);

            var key1 = CacheKeyBuilder.Build(params1);
            var key2 = CacheKeyBuilder.Build(params2);

            key1.Should().NotBe(key2);
        }

        [Fact]
        public void Build_SameStringParameters_SameKey()
        {
            var params1 = new RuleParameter("name", typeof(string), "Alice");
            var params2 = new RuleParameter("name", typeof(string), "Alice");

            var key1 = CacheKeyBuilder.Build(params1);
            var key2 = CacheKeyBuilder.Build(params2);

            key1.Should().Be(key2);
        }

        [Fact]
        public void Build_DifferentStringParameters_DifferentKey()
        {
            var params1 = new RuleParameter("name", typeof(string), "Alice");
            var params2 = new RuleParameter("name", typeof(string), "Bob");

            var key1 = CacheKeyBuilder.Build(params1);
            var key2 = CacheKeyBuilder.Build(params2);

            key1.Should().NotBe(key2);
        }

        [Fact]
        public void Build_SameCollectionContents_SameKey()
        {
            var list1 = new List<string> { "A", "B" };
            var list2 = new List<string> { "A", "B" };

            var params1 = new RuleParameter("items", typeof(List<string>), list1);
            var params2 = new RuleParameter("items", typeof(List<string>), list2);

            var key1 = CacheKeyBuilder.Build(params1);
            var key2 = CacheKeyBuilder.Build(params2);

            key1.Should().Be(key2);
        }

        [Fact]
        public void Build_DifferentCollectionContents_DifferentKey()
        {
            var list1 = new List<string> { "A", "B" };
            var list2 = new List<string> { "C", "D" };

            var params1 = new RuleParameter("items", typeof(List<string>), list1);
            var params2 = new RuleParameter("items", typeof(List<string>), list2);

            var key1 = CacheKeyBuilder.Build(params1);
            var key2 = CacheKeyBuilder.Build(params2);

            key1.Should().NotBe(key2);
        }

        [Fact]
        public void Build_ReferenceType_DifferentInstances_SameValues_SameKey()
        {
            var obj1 = new MutableCustomer { Name = "Alice", Age = 30 };
            var obj2 = new MutableCustomer { Name = "Alice", Age = 30 };

            var params1 = new RuleParameter("customer", typeof(MutableCustomer), obj1);
            var params2 = new RuleParameter("customer", typeof(MutableCustomer), obj2);

            var key1 = CacheKeyBuilder.Build(params1);
            var key2 = CacheKeyBuilder.Build(params2);

            // Value-based hashing: distinct instances with equal state share a cache key.
            key1.Should().Be(key2);
        }

        [Fact]
        public void Build_ReferenceType_DifferentValues_DifferentKey()
        {
            var obj1 = new MutableCustomer { Name = "Alice", Age = 30 };
            var obj2 = new MutableCustomer { Name = "Alice", Age = 31 };

            var params1 = new RuleParameter("customer", typeof(MutableCustomer), obj1);
            var params2 = new RuleParameter("customer", typeof(MutableCustomer), obj2);

            var key1 = CacheKeyBuilder.Build(params1);
            var key2 = CacheKeyBuilder.Build(params2);

            key1.Should().NotBe(key2);
        }

        [Fact]
        public void Build_ReferenceType_SameInstance_AfterMutation_DifferentKey()
        {
            var obj = new MutableCustomer { Name = "Alice", Age = 30 };

            var params1 = new RuleParameter("customer", typeof(MutableCustomer), obj);
            var key1 = CacheKeyBuilder.Build(params1);

            // Mutate the object in place.
            obj.Name = "Bob";
            obj.Age = 40;

            var params2 = new RuleParameter("customer", typeof(MutableCustomer), obj);
            var key2 = CacheKeyBuilder.Build(params2);

            // Value-based hashing: mutating the object changes the key, preventing stale cache hits.
            key1.Should().NotBe(key2);
        }

        [Fact]
        public void Build_Collection_AfterMutation_DifferentKey()
        {
            var list = new List<string> { "A", "B" };

            var params1 = new RuleParameter("items", typeof(List<string>), list);
            var key1 = CacheKeyBuilder.Build(params1);

            // Mutate the collection
            list.Add("C");

            var params2 = new RuleParameter("items", typeof(List<string>), list);
            var key2 = CacheKeyBuilder.Build(params2);

            // Structural hashing: mutated collection should have different key
            key1.Should().NotBe(key2);
        }

        [Fact]
        public void Build_NestedCollections_SameContents_SameKey()
        {
            var nested1 = new List<List<int>>
            {
                new List<int> { 1, 2 },
                new List<int> { 3, 4 }
            };
            var nested2 = new List<List<int>>
            {
                new List<int> { 1, 2 },
                new List<int> { 3, 4 }
            };

            var params1 = new RuleParameter("matrix", typeof(List<List<int>>), nested1);
            var params2 = new RuleParameter("matrix", typeof(List<List<int>>), nested2);

            var key1 = CacheKeyBuilder.Build(params1);
            var key2 = CacheKeyBuilder.Build(params2);

            key1.Should().Be(key2);
        }

        [Fact]
        public void Build_NullValue_SameKey()
        {
            var params1 = new RuleParameter("name", typeof(string), null);
            var params2 = new RuleParameter("name", typeof(string), null);

            var key1 = CacheKeyBuilder.Build(params1);
            var key2 = CacheKeyBuilder.Build(params2);

            key1.Should().Be(key2);
        }

        [Fact]
        public void Build_Array_SameContents_SameKey()
        {
            var arr1 = new[] { 1, 2, 3 };
            var arr2 = new[] { 1, 2, 3 };

            var params1 = new RuleParameter("data", typeof(int[]), arr1);
            var params2 = new RuleParameter("data", typeof(int[]), arr2);

            var key1 = CacheKeyBuilder.Build(params1);
            var key2 = CacheKeyBuilder.Build(params2);

            key1.Should().Be(key2);
        }

        [Fact]
        public void Build_Array_DifferentContents_DifferentKey()
        {
            var arr1 = new[] { 1, 2, 3 };
            var arr2 = new[] { 1, 2, 4 };

            var params1 = new RuleParameter("data", typeof(int[]), arr1);
            var params2 = new RuleParameter("data", typeof(int[]), arr2);

            var key1 = CacheKeyBuilder.Build(params1);
            var key2 = CacheKeyBuilder.Build(params2);

            key1.Should().NotBe(key2);
        }

        // ==================== NEVER THE SAME KEY FOR DIFFERENT DATA ====================

        public class Fields { public int F; }
        public class Hidden(int seed) { public int Twice => seed * 2; }
        public class Orders : List<int> { public string Owner { get; set; } = ""; }
        public class Node { public Node? Next { get; set; } public int Value { get; set; } }
        public record Pair(object? A, object? B);
        public class Lazy { public IEnumerable<int> Items { get; set; } = []; }
        public class Notifying { public event EventHandler? Changed; public void Raise() => Changed?.Invoke(this, EventArgs.Empty); }

        private static string? Key(object? value) => CacheKeyBuilder.Build(new RuleParameter("x", typeof(object), value));

        private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

        // In each group, every value is different.
        public static TheoryData<object?[]> DifferentValues => new()
        {
            new object?[] { (1, 1), (5, 5), (1, 5), (1L, 1), Tuple.Create(1, 1), Tuple.Create(1, 2) },
            new object?[] { new Fields { F = 1 }, new Fields { F = 9 } },
            new object?[] { new Hidden(1), new Hidden(2) },
            new object?[] { Json("{\"a\":1}"), Json("{\"a\":9}"), JsonNode.Parse("{\"a\":1}"), JsonNode.Parse("{\"a\":9}") },
            new object?[]
            {
                new DateTime(2026, 1, 1), new DateTime(2026, 1, 1).AddTicks(1), new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Local),
                new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 1, 1, 1, 0, 0, TimeSpan.FromHours(1))
            },
            new object?[] { new[] { "a\",\"b" }, new[] { "a", "b" }, new[] { "a;System.String:1:b" }, new[] { "ab" }, new[] { "a", "b", "" }, new string?[] { null }, new[] { "null" } },
            new object?[] { 1, 1L, 1.0, 1m, "1", '1', (byte)1, true, DayOfWeek.Monday, null },
            new object?[] { new[] { 1, 2 }, new List<int> { 1, 2 }, new[] { 1, 2, 3 }, new[] { 12 }, new int[1, 2], new int[2, 1] },
            new object?[] { new Orders { Owner = "A" }, new Orders { Owner = "B" }, new Orders { 1 } },
            new object?[]
            {
                new Dictionary<string, int> { ["a"] = 1 }, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["a"] = 1 },
                new Dictionary<string, int> { ["a"] = 2 }, new Dictionary<string, int> { ["A"] = 1 }
            },
            new object?[] { new Node { Value = 1, Next = new() { Value = 2 } }, new Node { Value = 1, Next = new() { Value = 3 } }, new Node { Value = 1 } }
        };

        [Theory]
        [MemberData(nameof(DifferentValues), DisableDiscoveryEnumeration = true)]
        public void DifferentData_DifferentKeys(object?[] values)
        {
            var keys = values.Select(Key).ToList();

            keys.Should().NotContainNulls().And.OnlyHaveUniqueItems();
            values.Select(Key).Should().Equal(keys, "the same value keeps its key");
        }

        [Fact]
        public void CommonCollections_HaveAKey()
        {
            var numbers = new[] { 1, 2 };
            foreach (var create in new Func<object>[]
            {
                () => numbers.ToHashSet(), () => new Queue<int>(numbers), () => new SortedSet<int>(numbers), () => numbers.ToFrozenSet(),
                () => numbers.ToImmutableArray(), () => numbers.ToImmutableList(), () => new ArraySegment<int>(numbers, 1, 1),
                () => numbers.ToFrozenDictionary(n => "k" + n), () => numbers.ToImmutableDictionary(n => n), () => new ConcurrentDictionary<int, int> { [1] = 2 },
                () => new System.Collections.ObjectModel.ObservableCollection<int>(numbers)
            })
            {
                Key(create()).Should().NotBeNull(create().GetType().Name).And.Be(Key(create()));
            }
            dynamic expando = new System.Dynamic.ExpandoObject();
            expando.Name = "a";
            string? before = Key((object)expando);
            expando.Name = "b";
            before.Should().NotBeNull().And.NotBe(Key((object)expando));
        }

        [Fact]
        public void ObjectsThatReferToEachOther_HaveAKey()
        {
            Node Ring(int value) { var a = new Node { Value = 1 }; a.Next = new Node { Value = value, Next = a }; return a; }
            var shared = new Fields { F = 1 };

            Key(Ring(2)).Should().NotBeNull().And.Be(Key(Ring(2))).And.NotBe(Key(Ring(3)));
            Key(new Pair(shared, shared)).Should().NotBe(Key(new Pair(new Fields { F = 1 }, new Fields { F = 1 })));
        }

        [Fact]
        public void LongValue_HasAShortKey()
        {
            var text = new string('a', 100_000);

            Key(text)!.Length.Should().BeLessThan(100);
            Key(text).Should().Be(Key(new string('a', 100_000))).And.NotBe(Key(text + "a"));
        }

        [Fact]
        public void WhatCannotBeIdentified_HasNoKey()
        {
            var queries = 0;
            var notifying = new Notifying();
            Key(notifying).Should().NotBeNull();
            notifying.Changed += (_, _) => { };

            var deep = new Node();
            for (var i = 0; i < 100_000; i++)
                deep = new Node { Next = deep };

            Key(new Lazy { Items = Enumerable.Range(0, 3).Where(_ => ++queries > 0) }).Should().BeNull();
            queries.Should().Be(0, "building a key must not run a query");
            Key(notifying).Should().BeNull("a handler can depend on anything");
            Key(new MemoryStream()).Should().BeNull();
            Key(new System.Collections.Specialized.NameValueCollection { ["a"] = "1" }).Should().BeNull("its items are only the names");
            Key(new[] { 1, 2 }.GroupBy(x => x % 2).First()).Should().BeNull("its items leave out what they are grouped by");
            Key(new System.Collections.ObjectModel.ReadOnlyDictionary<string, int>(new Dictionary<string, int>())).Should().BeNull();
            Key(new object[] { 1, new StringBuilder("a") }).Should().BeNull("one unknown part is enough");
            Key(deep).Should().BeNull();
        }

        /// <summary>
        /// Mutable reference type for testing value-based cache keys.
        /// </summary>
        private class MutableCustomer
        {
            public string Name { get; set; } = "";
            public int Age { get; set; }
        }
    }
}
