using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace RoslynRules.Compiler
{
    /// <summary>
    /// Finds the assemblies an expression needs to use a parameter: that of its type, and those of the
    /// types it exposes, such as <c>customer.Address.Region</c>.
    /// </summary>
    [RequiresUnreferencedCode("Looks at the public members of parameter types, which trimming may remove. Only used to compile rules, which needs JIT anyway.")]
    internal sealed class ParameterAssemblies
    {
        // Does not keep the type alive, so plugins that define parameter types can still be unloaded.
        private static readonly ConditionalWeakTable<Type, ParameterAssemblies> Cache = new();

        private readonly HashSet<Type> _types = new();
        private readonly HashSet<Assembly> _own = new();
        private readonly HashSet<Assembly> _exposed = new();

        /// <summary>The assemblies of the parameter type itself. Nothing compiles without these.</summary>
        public IReadOnlyCollection<Assembly> Own => _own;

        /// <summary>The assemblies of everything its public members, base types and interfaces use.</summary>
        public IReadOnlyCollection<Assembly> Exposed => _exposed;

        public static ParameterAssemblies Of(Type parameterType) => Cache.GetValue(parameterType, t => new ParameterAssemblies(t));

        private ParameterAssemblies(Type parameterType)
        {
            Visit(parameterType);
            AddOwn(parameterType);
            AddForwardingAssemblies();
        }

        private void AddOwn(Type type)
        {
            if (type.GetElementType() is { } element)
                AddOwn(element);
            foreach (var argument in type.GenericTypeArguments)
                AddOwn(argument);
            _own.Add(type.Assembly);
        }

        private void Visit(Type? type)
        {
            if (type is null || type.IsGenericParameter)
                return;

            if (type.GetElementType() is { } element)
            {
                Visit(element);
                return;
            }

            if (type.IsConstructedGenericType)
            {
                foreach (var argument in type.GenericTypeArguments)
                    Visit(argument);
                type = type.GetGenericTypeDefinition();
            }

            if (!_types.Add(type))
                return;

            _exposed.Add(type.Assembly);
            foreach (var used in TypesUsedBy(type))
                Visit(used);
        }

        private static IEnumerable<Type?> TypesUsedBy(Type type)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

            var used = Try(() => type.BaseType is { } baseType ? new[] { baseType } : Type.EmptyTypes)
                .Concat(Try(() => type.GetInterfaces()));

            // The framework's own types only use other framework types, which are loaded with them.
            if (IsFramework(type.Assembly.GetName().Name))
                return used;

            return used
                .Concat(Try(() => type.GetFields(flags)).SelectMany(f => Try(() => new[] { f.FieldType })))
                .Concat(Try(() => type.GetProperties(flags)).SelectMany(p => Try(() => new[] { p.PropertyType })))
                .Concat(Try(() => type.GetMethods(flags)).SelectMany(m =>
                    Try(() => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType).ToArray())));
        }

        /// <summary>
        /// Code refers to many framework types by the assembly they used to be in, which only forwards to
        /// the one they are in now. The compiler needs both.
        /// </summary>
        private void AddForwardingAssemblies()
        {
            var frameworkTypes = _types.Where(t => IsFramework(t.Assembly.GetName().Name)).ToArray();
            foreach (var assembly in _exposed.Where(a => !IsFramework(a.GetName().Name)).ToArray())
            {
                foreach (var reference in assembly.GetReferencedAssemblies().Where(r => IsFramework(r.Name)))
                {
                    if (TryLoad(reference) is { } loaded && !_exposed.Contains(loaded) &&
                        frameworkTypes.Any(t => loaded.GetType(t.FullName!) == t))
                    {
                        _exposed.Add(loaded);
                    }
                }
            }
        }

        internal static bool IsFramework(string? name) =>
            name is "System" or "mscorlib" or "netstandard" ||
            name is not null && (name.StartsWith("System.", StringComparison.Ordinal) || name.StartsWith("Microsoft.", StringComparison.Ordinal));

        /// <summary>Loads an assembly, or returns null when the app does not have it.</summary>
        public static Assembly? TryLoad(AssemblyName name)
        {
            try
            {
                return Assembly.Load(name);
            }
            catch (Exception ex) when (ex is IOException or BadImageFormatException)
            {
                return null;
            }
        }

        // A type can mention assemblies that the app does not have. Rules that do not use them still work.
        private static T[] Try<T>(Func<T[]> read)
        {
            try
            {
                return read();
            }
            catch (Exception ex) when (ex is IOException or BadImageFormatException or TypeLoadException)
            {
                return Array.Empty<T>();
            }
        }
    }
}
