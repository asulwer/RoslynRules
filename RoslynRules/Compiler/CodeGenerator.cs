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
        /// With <paramref name="fromList"/>, Evaluate takes one array with all values instead of one parameter
        /// per value, so that there is no limit to their number.
        /// </summary>
        public static string Generate(
            string expression,
            Type returnType,
            string[] parameterNames,
            Type[] parameterTypes,
            string[]? additionalNamespaces = null,
            bool fromList = false)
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
            
            var resultType = BuildResultType(logicalReturnType, isAsync);
            var declarations = string.Join(", ", parameterNames.Select((name, i) => $"{TypeNameResolver.GetTypeName(parameterTypes[i])} {name}"));
            var methodSignature = $"public static {(isAsync ? "async " : "")}{resultType} Evaluate({declarations})";
            var entry = "";
            if (fromList)
            {
                // The code of the rule stays in a method of its own, so that it sees the same names as always.
                var values = string.Join(", ", parameterTypes.Select((type, i) => $"({TypeNameResolver.GetTypeName(type)})__values[{i}]"));
                methodSignature = $"private static {(isAsync ? "async " : "")}{resultType} __Evaluate({declarations})";
                entry = $"\n    public static {resultType} Evaluate(object[] __values) => __Evaluate({values});\n";
            }
            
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
{helpers}{entry}}}
";
            return code;
        }

        /// <summary>
        /// The type the method returns, e.g. "bool", or "Task&lt;bool>" for async code.
        /// </summary>
        private static string BuildResultType(Type returnType, bool isAsync)
        {
            if (!isAsync)
                return returnType == typeof(void) ? "void" : TypeNameResolver.GetTypeName(returnType);
            if (returnType == typeof(void))
                return "Task";

            // A Task<Task<bool>> is awaited twice, so the method returns Task<bool>.
            if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
                returnType = returnType.GetGenericArguments()[0];
            return $"Task<{TypeNameResolver.GetTypeName(returnType)}>";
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
