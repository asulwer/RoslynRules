using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using RoslynRules.Compiler;
using RoslynRules.Exceptions;
using RoslynRules.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using Xunit;
using Workflow = global::RoslynRules.Models.Workflow;

namespace RoslynRules.Tests.Compiler
{
    /// <summary>
    /// Rules can use the type of their parameter and what it exposes without any setup. The types live in
    /// assemblies built here, because names that contain "RoslynRules" are always allowed.
    /// </summary>
    public sealed class ParameterTypeReferenceTests : IDisposable
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("roslynrules-types-").FullName;
        private readonly string _suffix = Guid.NewGuid().ToString("N")[..8];

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Loaded assemblies are in use until the tests end.
            }
        }

        private Assembly Build(string name, string code, bool inMemory, params Assembly[] references)
        {
            var framework = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal))
                .Select(p => MetadataReference.CreateFromFile(p));
            var path = Path.Combine(_directory, name + _suffix + ".dll");
            var result = CSharpCompilation.Create(name + _suffix, [CSharpSyntaxTree.ParseText(code)],
                [.. framework, .. references.Select(r => MetadataReference.CreateFromFile(Path.Combine(_directory, r.GetName().Name + ".dll")))],
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true)).Emit(path);
            result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Should().BeEmpty();

            if (!inMemory)
                return AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
            using var stream = new MemoryStream(File.ReadAllBytes(path));
            return AssemblyLoadContext.Default.LoadFromStream(stream);
        }

        private RuleParameter Customer(bool inMemory = false)
        {
            var shared = Build("Acme.Shared", "namespace Acme.Shared; public class Region { public string Name => \"North\"; } public class Unused { }", inMemory);
            var shop = Build("Acme.Shop", """
                using System.Collections.Generic;
                namespace Acme.Shop;
                public class Base { public int Points = 7; }
                public class Order { public decimal Total => 9; }
                public class Address { public Acme.Shared.Region Region { get; } = new(); }
                public class Customer : Base
                {
                    public string Name => "Alice";
                    public Address Address { get; } = new();
                    public List<Order> Orders { get; } = new() { new Order() };
                    public System.Xml.Linq.XDocument Document { get; } = new();
                    public System.Diagnostics.Process Process => null;
                    public Order Find(int index) => Orders[index];
                }
                """, inMemory, shared);
            var type = shop.GetType("Acme.Shop.Customer")!;
            return new RuleParameter("customer", type, Activator.CreateInstance(type));
        }

        private static bool Run(string expression, RuleParameter parameter, AssemblyReferenceProvider? provider = null)
        {
            var workflow = new Workflow { Rules = { new Rule { Expression = expression } } };
            workflow.Compile(parameter, referenceProvider: provider);
            var result = workflow.Execute(parameter).Single();
            result.Exception.Should().BeNull();
            return result.Success;
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)] // as in a single-file app
        public void ParameterType_NeedsNoSetup(bool inMemory)
        {
            var customer = Customer(inMemory);

            foreach (var expression in new[]
            {
                "customer.Name == \"Alice\"",
                "customer.Points == 7",
                "customer.Address.Region.Name == \"North\"",
                "customer.Orders.Any(o => o.Total > 5)",
                "customer.Find(0).Total == 9",
                "customer.Document.Root == null", // its assembly only forwards to where the type is now
                "customer is Acme.Shop.Base"
            })
            {
                Run(expression, customer).Should().BeTrue(expression);
            }
        }

        [Fact]
        public void TypeInsideACollectionOrTuple_NeedsNoSetup()
        {
            var order = Customer().Value!.GetType().Assembly.GetType("Acme.Shop.Order")!;
            object item = Activator.CreateInstance(order)!;
            var array = Array.CreateInstance(order, 1);
            array.SetValue(item, 0);
            var list = typeof(List<>).MakeGenericType(order);
            var tuple = typeof(ValueTuple<,>).MakeGenericType(typeof(int), order);

            Run("x[0].Total == 9", new RuleParameter("x", array.GetType(), array)).Should().BeTrue();
            Run("x[0].Total == 9", new RuleParameter("x", list, Activator.CreateInstance(list, array))).Should().BeTrue();
            Run("x.Item2.Total == 9", new RuleParameter("x", tuple, Activator.CreateInstance(tuple, 1, item))).Should().BeTrue();
        }

        [Fact]
        public void TypesOfOtherLibraries_AreFollowedToo()
        {
            var features = Build("Microsoft.Acme.Features", "namespace Microsoft.Acme; public class Headers { public int Count => 3; }", false);
            var http = Build("Microsoft.Acme.Http", """
                namespace Microsoft.Acme;
                public class Request { public Headers Headers { get; } = new(); }
                public class Context { public Request Request { get; } = new(); public unsafe delegate* unmanaged<int, void> Callback; }
                """, false, features);
            var type = http.GetType("Microsoft.Acme.Context")!;

            Run("x.Request.Headers.Count == 3", new RuleParameter("x", type, Activator.CreateInstance(type))).Should().BeTrue();
        }

        [Fact]
        public void OnlyWhatIsNeeded_IsReferenced()
        {
            var customer = Customer();

            // Blocked assemblies stay blocked, even when the parameter exposes one of their types.
            customer.Invoking(c => Run("customer.Process == null", c)).Should().Throw<RuleCompilationException>().WithMessage("*System.Diagnostics.Process*");

            // Nothing about an int leads to the assemblies of the app.
            customer.Invoking(_ => Run("typeof(Acme.Shop.Customer) != null", new RuleParameter("x", typeof(int), 1)))
                .Should().Throw<RuleCompilationException>();
        }

        [Fact]
        public void BlockedAssembly_CanStillProvideTheParameterType()
        {
            var customer = Customer();
            var provider = new AssemblyReferenceProvider();
            provider.BlockAssembly("Acme.");

            Run("customer.Name == \"Alice\"", customer, provider).Should().BeTrue("no rule could compile without it");
            customer.Invoking(c => Run("customer.Address.Region.Name == \"North\"", c, provider)).Should().Throw<RuleCompilationException>();
        }

        [Fact]
        public void ListedAssembly_IsLoadedWhenNeeded()
        {
            const string name = "System.Formats.Tar";
            AppDomain.CurrentDomain.GetAssemblies().Should().NotContain(a => a.GetName().Name == name, "the test needs one that nothing uses");
            var provider = new AssemblyReferenceProvider(["System.Runtime", "System.Private.CoreLib", "System.Linq", name, "Not.There"]);

            Run("System.Formats.Tar.TarEntryType.Directory.ToString() == x", new RuleParameter("x", typeof(string), "Directory"), provider)
                .Should().BeTrue();
        }

        [Fact]
        public void References_ContainEachAssemblyOnce()
        {
            var names = new AssemblyReferenceProvider().BuildReferences().Select(r => Path.GetFileName(r.Display)).ToList();

            names.Should().OnlyHaveUniqueItems().And.Contain("System.Text.RegularExpressions.dll");
        }
    }
}
