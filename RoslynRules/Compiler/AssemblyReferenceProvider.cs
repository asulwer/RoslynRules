using Microsoft.CodeAnalysis;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.CompilerServices;

namespace RoslynRules.Compiler
{
    /// <summary>
    /// Scopes which assemblies are made available as <em>references</em> when compiling
    /// expressions, so accidental use of unrelated assemblies fails to compile.
    /// <para>
    /// IMPORTANT: this is NOT a security sandbox. Expression strings are compiled as
    /// trusted C# and run in-process with full trust. Reference scoping does not stop a
    /// determined expression from reaching dangerous types: core types such as
    /// <c>System.IO.File</c>, <c>System.Diagnostics.Process</c>, and all of reflection
    /// live in always-referenced core assemblies (System.Private.CoreLib / System.Runtime),
    /// and reflection (<c>Type.GetType(...).GetMethod(...).Invoke(...)</c>) can reach anything.
    /// Never compile expression strings that originate from untrusted input. If you must
    /// evaluate untrusted rules, run them in a separate OS-sandboxed process.
    /// </para>
    /// </summary>
    public class AssemblyReferenceProvider
    {
        private readonly HashSet<string> _allowedAssemblyNames;
        private readonly HashSet<string> _blockedAssemblyNames;

        // Listed names that this app does not have, so that it does not look for them for every rule.
        private static readonly ConcurrentDictionary<string, bool> NotFound = new(StringComparer.OrdinalIgnoreCase);

        // Reading an assembly takes far longer than compiling a rule, so every rule uses the same reference.
        // Does not keep an assembly alive that could be unloaded.
        private static readonly ConditionalWeakTable<Assembly, MetadataReference?> References = new();

        /// <summary>
        /// The default safe whitelist. Core .NET types, LINQ, JSON, and Roslyn compiler internals.
        /// </summary>
        public static readonly string[] DefaultWhitelist = new[]
        {
            "System.Runtime",
            "System.Private.CoreLib",
            "mscorlib",
            "netstandard",
            "System.Core",
            "System.Linq",
            "System.Linq.Expressions",
            "System.Collections",
            "System.Text.Json",
            "System.Text.RegularExpressions",
            "System.ComponentModel.Annotations",
            "RoslynRules",
            "Microsoft.Extensions.Logging.Abstractions",
            // Roslyn compiler internals required for compilation
            "Microsoft.CodeAnalysis",
            "Microsoft.CodeAnalysis.CSharp",
            "Microsoft.CSharp",
            "Microsoft.CodeAnalysis.CSharp.Scripting"
        };

        /// <summary>
        /// Assemblies excluded from the reference set as a convenience so common risky
        /// APIs are not resolvable by accident. This is a best-effort convenience only,
        /// NOT a security control — many of these types are also reachable through the
        /// always-referenced core assemblies. See the type-level remarks.
        /// </summary>
        public static readonly string[] KnownDangerousAssemblies = new[]
        {
            "System.IO",
            "System.IO.FileSystem",
            "System.Diagnostics.Process",
            "System.Net.Http",
            "System.Net.Sockets",
            "System.Net.Security",
            "System.Security.Cryptography",
            "System.Reflection.Emit",
            "System.Runtime.Loader",
            "System.Data.SqlClient",
            "System.Data.OleDb",
            "System.Data.Odbc",
            "Microsoft.Win32.Registry"
        };

        /// <summary>
        /// Creates a reference provider with the default safe whitelist.
        /// </summary>
        public AssemblyReferenceProvider()
            : this(DefaultWhitelist)
        {
        }

        /// <summary>
        /// Creates a reference provider with a custom whitelist.
        /// </summary>
        /// <param name="whitelist">Assembly names to allow (partial match, case-insensitive).</param>
        public AssemblyReferenceProvider(IEnumerable<string> whitelist)
        {
            _allowedAssemblyNames = new HashSet<string>(whitelist, StringComparer.OrdinalIgnoreCase);
            _blockedAssemblyNames = new HashSet<string>(KnownDangerousAssemblies, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Builds metadata references to the allowed assemblies. Those that are listed by name are loaded
        /// when needed; others that match are only included when the app has already loaded them.
        /// </summary>
        public List<MetadataReference> BuildReferences() => BuildReferences(Type.EmptyTypes);

        /// <summary>
        /// Builds metadata references to the allowed assemblies and to those needed to use the parameters.
        /// </summary>
        internal List<MetadataReference> BuildReferences(IEnumerable<Type> parameterTypes)
        {
            // One assembly for each name. Those of the parameters come first: when an app has loaded several
            // versions, rules have to use the one that the parameter comes from.
            var assemblies = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
            var parameters = parameterTypes.Select(ParameterAssemblies.Of).ToArray();

            foreach (var assembly in parameters.SelectMany(p => p.Own))
                assemblies.TryAdd(NameOf(assembly), assembly);

            foreach (var assembly in parameters.SelectMany(p => p.Exposed))
            {
                if (!IsBlocked(NameOf(assembly)))
                    assemblies.TryAdd(NameOf(assembly), assembly);
            }

            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var name = NameOf(assembly);
                if (!assembly.IsDynamic && IsAllowed(name) && !IsBlocked(name))
                    assemblies.TryAdd(name, assembly);
            }

            foreach (var name in _allowedAssemblyNames)
            {
                if (!assemblies.ContainsKey(name) && !IsBlocked(name) && !NotFound.ContainsKey(name))
                {
                    if (ParameterAssemblies.TryLoad(new AssemblyName(name)) is { } assembly)
                        assemblies.TryAdd(name, assembly);
                    else
                        NotFound.TryAdd(name, true);
                }
            }

            return assemblies.Values.Select(a => References.GetValue(a, CreateReference)).OfType<MetadataReference>().ToList();
        }

        private static string NameOf(Assembly assembly) => assembly.GetName().Name ?? "";

        private static unsafe MetadataReference? CreateReference(Assembly assembly)
        {
            if (!string.IsNullOrEmpty(assembly.Location))
                return MetadataReference.CreateFromFile(assembly.Location);

            // There is no file for assemblies in a single-file app, or loaded from memory.
            return assembly.TryGetRawMetadata(out var metadata, out var length)
                ? AssemblyMetadata.Create(ModuleMetadata.CreateFromMetadata((IntPtr)metadata, length)).GetReference()
                : null;
        }

        /// <summary>
        /// Adds a custom assembly to the whitelist at runtime. Not needed for the types of a rule's parameter
        /// and its public members, which rules can always use.
        /// </summary>
        public void AllowAssembly(string assemblyName)
        {
            _allowedAssemblyNames.Add(assemblyName);
        }

        /// <summary>
        /// Explicitly blocks an assembly.
        /// </summary>
        public void BlockAssembly(string assemblyName)
        {
            _blockedAssemblyNames.Add(assemblyName);
        }

        private bool IsAllowed(string name)
            => _allowedAssemblyNames.Any(allowed => name.Contains(allowed, StringComparison.OrdinalIgnoreCase));

        private bool IsBlocked(string name)
            => _blockedAssemblyNames.Any(blocked => name.Contains(blocked, StringComparison.OrdinalIgnoreCase));
    }
}
