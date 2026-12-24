using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace RoslynRules.Compiler
{
    /// <summary>
    /// Generates the C# source code string that wraps a user expression.
    /// Produces a static class with a single Evaluate method.
    /// Automatically detects async expressions (containing 'await') and generates
    /// async method signatures when needed.
    /// </summary>
    internal static class CodeGenerator
    {
        // Hardcoded default namespaces included in every generated class.
        private static readonly string[] DefaultUsings = new[]
        {
            "System",
            "System.Linq",
            "System.Collections.Generic",
            "System.Text"
        };

        /// <summary>
        /// Generates a complete C# source file containing a static Evaluate method.
        /// Automatically detects async expressions (containing 'await') and generates
        /// async method signatures when needed.
        /// </summary>
        public static string Generate(
            string expression,
            Type returnType,
            string[] parameterNames,
            Type[] parameterTypes,
            string[]? additionalNamespaces = null)
        {
            var usage = AwaitUsage.Of(expression);
            var isAsync = usage.IsAsync;
            
            // Unwrap Task/Task<T> to get the logical return type for the method signature
            var logicalReturnType = returnType;
            if (returnType == typeof(Task))
            {
                logicalReturnType = typeof(void);
            }
            else if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
            {
                logicalReturnType = returnType.GetGenericArguments()[0];
            }
            
            var methodSignature = BuildMethodSignature(logicalReturnType, parameterNames, parameterTypes, isAsync);
            
            // For void return types (sync or async), don't add 'return'
            var statement = logicalReturnType == typeof(void) ? expression : $"return {expression}";
            var helpers = "";
            if (isAsync && logicalReturnType != typeof(void))
            {
                if (usage.HasOwnAwait || logicalReturnType == typeof(bool))
                {
                    // The result can still be a task, as in Check(x, await Load(x)). Only its type tells, so the
                    // C# compiler picks the method that fits.
                    var type = TypeNameResolver.GetTypeName(logicalReturnType);
                    const string tasks = "global::System.Threading.Tasks";
                    statement = $"return await __Result({expression})";
                    helpers = $@"
    private static {tasks}.ValueTask<{type}> __Result({type} value) => new {tasks}.ValueTask<{type}>(value);
    private static {tasks}.ValueTask<{type}> __Result({tasks}.Task<{type}> value) => new {tasks}.ValueTask<{type}>(value);
";
                }
                else
                {
                    statement = $"return await {expression}";
                }
            }
            var usingStatements = BuildUsingStatements(additionalNamespaces, isAsync);

            var code = $@"
{usingStatements}

public static class ExpressionAssembly
{{
    {methodSignature}
    {{
        {statement};
    }}
{helpers}}}
";
            return code;
        }

        /// <summary>
        /// Builds the method signature line, e.g.:
        /// "public static bool Evaluate(Customer customer)"
        /// or "public static async Task&lt;bool> Evaluate(Customer customer)" for async.
        /// </summary>
        private static string BuildMethodSignature(Type returnType, string[] parameterNames, Type[] parameterTypes, bool isAsync = false)
        {
            var paramDecls = parameterNames.Select((name, i) =>
            {
                var paramType = parameterTypes[i];
                return $"{TypeNameResolver.GetTypeName(paramType)} {name}";
            });

            string signaturePrefix;
            if (isAsync)
            {
                // For async: unwrap Task<T> to T for the method signature
                // e.g., if returnType is Task<bool>, method returns Task<bool> (not Task<Task<bool>>)
                if (returnType == typeof(void))
                    signaturePrefix = "public static async Task Evaluate";
                else if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
                {
                    var innerType = returnType.GetGenericArguments()[0];
                    signaturePrefix = $"public static async Task<{TypeNameResolver.GetTypeName(innerType)}> Evaluate";
                }
                else
                    signaturePrefix = $"public static async Task<{TypeNameResolver.GetTypeName(returnType)}> Evaluate";
            }
            else
            {
                signaturePrefix = returnType == typeof(void)
                    ? "public static void Evaluate"
                    : $"public static {TypeNameResolver.GetTypeName(returnType)} Evaluate";
            }

            return $"{signaturePrefix}({string.Join(", ", paramDecls)})";
        }

        /// <summary>
        /// Combines default and additional namespaces into using directives.
        /// Adds System.Threading.Tasks for async expressions.
        /// </summary>
        private static string BuildUsingStatements(string[]? additionalNamespaces, bool isAsync = false)
        {
            var allUsings = new HashSet<string>(DefaultUsings);

            if (isAsync)
                allUsings.Add("System.Threading.Tasks");

            if (additionalNamespaces != null)
            {
                foreach (var ns in additionalNamespaces)
                    allUsings.Add(ns);
            }

            return string.Join("\n", allUsings.Select(u => $"using {u};"));
        }
    }
}
