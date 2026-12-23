using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace RoslynRules.Compiler
{
    /// <summary>
    /// Compiles C# source code into an in-memory assembly using Roslyn.
    /// Uses an AssemblyReferenceProvider to scope which assemblies are exposed as references.
    /// NOTE: reference scoping is a convenience, not a security boundary — expression strings
    /// are compiled as trusted, full-trust in-process code. Do not compile untrusted input.
    /// See <see cref="AssemblyReferenceProvider"/> remarks.
    /// </summary>
    internal static class AssemblyCompiler
    {
        private static int _assemblyCounter = 0;
        private static readonly AssemblyReferenceProvider _defaultProvider = new AssemblyReferenceProvider();

        /// <summary>
        /// Compiles C# source code into an in-memory assembly.
        /// </summary>
        /// <param name="code">The C# source code to compile.</param>
        /// <param name="parameterTypes">Types of the parameters, which the code can always use.</param>
        /// <param name="referenceProvider">Optional custom reference provider for sandboxing. Defaults to safe whitelist.</param>
        /// <returns>The compiled assembly bytes.</returns>
        /// <exception cref="InvalidOperationException">Thrown when compilation produces errors.</exception>
        public static byte[] Compile(string code, Type[] parameterTypes, AssemblyReferenceProvider? referenceProvider = null)
        {
            var provider = referenceProvider ?? _defaultProvider;
            var assemblyName = $"ExpressionAssembly{System.Threading.Interlocked.Increment(ref _assemblyCounter)}";

            // Parse the C# source into a syntax tree.
            var syntaxTree = CSharpSyntaxTree.ParseText(code);

            // Gather all assembly references needed for compilation.
            var references = provider.BuildReferences(parameterTypes);

            // Create the Roslyn compilation.
            var compilation = CSharpCompilation.Create(
                assemblyName,
                new[] { syntaxTree },
                references,
                // Compile on this thread. An expression is too small to gain from Roslyn's parallelism,
                // which needs free thread-pool threads and stalls while the pool is busy.
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, concurrentBuild: false));

            // Compile into a memory stream (no disk writes).
            using var ms = new MemoryStream();
            var result = compilation.Emit(ms);

            // If compilation failed, collect all error messages and throw.
            if (!result.Success)
            {
                var errors = string.Join("\n", result.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => d.ToString()));
                throw new InvalidOperationException($"Compilation failed:\n{errors}");
            }

            // Return the raw assembly bytes.
            return ms.ToArray();
        }
    }
}
