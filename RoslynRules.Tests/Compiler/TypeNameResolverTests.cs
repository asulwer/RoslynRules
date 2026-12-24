using FluentAssertions;
using RoslynRules.Compiler;
using Xunit;

namespace RoslynRules.Tests.Compiler
{
    /// <summary>
    /// Tests for TypeNameResolver.
    /// </summary>
    public class TypeNameResolverTests
    {
        [Fact]
        public void GetTypeName_GenericType_ReturnsCSharpName()
        {
            TypeNameResolver.GetTypeName(typeof(System.Collections.Generic.List<int>))
                .Should().Be("System.Collections.Generic.List<int>");
        }

        [Fact]
        public void GetTypeName_ArrayType_ReturnsCSharpName()
        {
            TypeNameResolver.GetTypeName(typeof(int[]))
                .Should().Be("int[]");
        }

        [Fact]
        public void GetTypeName_NestedType_ReturnsDotSeparator()
        {
            TypeNameResolver.GetTypeName(typeof(System.Environment.SpecialFolder))
                .Should().Be("System.Environment.SpecialFolder");
        }

        [Fact]
        public void GetTypeName_NullableType_ReturnsCSharpName()
        {
            TypeNameResolver.GetTypeName(typeof(int?))
                .Should().Be("int?");
        }

        [Fact]
        public void GetTypeName_DictionaryType_ReturnsCSharpName()
        {
            TypeNameResolver.GetTypeName(typeof(System.Collections.Generic.Dictionary<string, int>))
                .Should().Be("System.Collections.Generic.Dictionary<string, int>");
        }

        [Fact]
        public void GetTypeName_Primitives_ReturnCSharpAliases()
        {
            TypeNameResolver.GetTypeName(typeof(void)).Should().Be("void");
            TypeNameResolver.GetTypeName(typeof(string)).Should().Be("string");
            TypeNameResolver.GetTypeName(typeof(int)).Should().Be("int");
            TypeNameResolver.GetTypeName(typeof(bool)).Should().Be("bool");
            TypeNameResolver.GetTypeName(typeof(object)).Should().Be("object");
            TypeNameResolver.GetTypeName(typeof(long)).Should().Be("long");
            TypeNameResolver.GetTypeName(typeof(double)).Should().Be("double");
            TypeNameResolver.GetTypeName(typeof(float)).Should().Be("float");
            TypeNameResolver.GetTypeName(typeof(decimal)).Should().Be("decimal");
            TypeNameResolver.GetTypeName(typeof(char)).Should().Be("char");
            TypeNameResolver.GetTypeName(typeof(byte)).Should().Be("byte");
        }

        [Fact]
        public void GetTypeName_DeeplyNestedType_ReturnsDotSeparatedPath()
        {
            // Use a real deeply nested type from the framework
            TypeNameResolver.GetTypeName(typeof(System.IO.FileAccess))
                .Should().Be("System.IO.FileAccess");
        }

        public class Outer<T>
        {
            public class Plain { public T? Value { get; set; } }
            public class Inner<TInner> { public (T?, TInner?) Value { get; set; } }
        }

        [Theory]
        [InlineData(typeof(int[,]), "int[,]")]
        [InlineData(typeof(int[][,]), "int[][,]")]
        [InlineData(typeof(int?[,][]), "int?[,][]")]
        [InlineData(typeof(Outer<int>.Plain), "RoslynRules.Tests.Compiler.TypeNameResolverTests.Outer<int>.Plain")]
        [InlineData(typeof(Outer<int>.Inner<string[]>), "RoslynRules.Tests.Compiler.TypeNameResolverTests.Outer<int>.Inner<string[]>")]
        [InlineData(typeof((int, string)), "System.ValueTuple<int, string>")]
        [InlineData(typeof(@event.@record), "RoslynRules.Tests.Compiler.@event.record")]
        public void GetTypeName_CanBeUsedInCode(Type type, string expected)
        {
            TypeNameResolver.GetTypeName(type).Should().Be(expected);

            // The compiler has to come to the same type, also for the parameter of a rule.
            TestCompiler.Instance.Compile<Func<int, Type>>($"typeof({expected})", ["x"]).Invoke(0).Should().Be(type);
            var workflow = new global::RoslynRules.Models.Workflow { Rules = { new global::RoslynRules.Models.Rule { Expression = "x == null" } } };
            if (!type.IsValueType)
                workflow.Invoking(w => w.Compile(new global::RoslynRules.Models.RuleParameter("x", type))).Should().NotThrow();
        }
    }

    public class @event
    {
        public class @record { }
    }
}
