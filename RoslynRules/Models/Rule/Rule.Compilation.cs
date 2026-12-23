using Microsoft.CodeAnalysis.CSharp;
using RoslynRules.Exceptions;
using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading.Tasks;

namespace RoslynRules.Models
{
    public sealed partial class Rule
    {
        // ==================== COMPILATION ====================

        /// <summary>
        /// Compiles the Expression (<paramref name="returnType"/> bool) or Action (void) of a rule.
        /// Returns null when there is nothing to compile.
        /// </summary>
        /// <exception cref="RuleCompilationException">Thrown when the text does not compile.</exception>
        internal static CompiledDelegate? CompileText(Rule rule, string text, Type returnType, Compiler.ExpressionCompiler compiler,
            RuleParameter parameter, string[]? additionalNamespaces, Compiler.AssemblyReferenceProvider? referenceProvider)
        {
            var isAction = returnType == typeof(void);
            if (isAction ? string.IsNullOrWhiteSpace(text) : string.IsNullOrEmpty(text))
                return null;

            try
            {
                var delegateType = IsAsyncExpression(text)
                    ? BuildAsyncDelegateType(returnType, parameter)
                    : BuildDelegateType(returnType, parameter);
                return CompiledDelegateFactory.Wrap(
                    CompileDelegate(compiler, text, delegateType, new[] { parameter.Name }, additionalNamespaces, referenceProvider));
            }
            catch (Exception ex)
            {
                throw new RuleCompilationException(rule.Id,
                    $"The {(isAction ? "Action" : "Expression")} of rule '{rule.Description}' (Id: {rule.Id}) does not compile. {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Checks if an expression contains async/await keywords by parsing the syntax tree.
        /// This avoids false positives from variable names like "awaiting" or string literals.
        /// </summary>
        /// <param name="expression">The expression string.</param>
        /// <returns>True if the expression contains an await expression node.</returns>
        private static bool IsAsyncExpression(string expression)
        {
            if (string.IsNullOrWhiteSpace(expression))
                return false;

            try
            {
                var tree = CSharpSyntaxTree.ParseText(expression);
                var root = tree.GetRoot();
                return root.DescendantNodes().Any(n => n is Microsoft.CodeAnalysis.CSharp.Syntax.AwaitExpressionSyntax);
            }
            catch
            {
                // If parsing fails, fall back to the simple but fragile check
                return expression.Contains("await");
            }
        }

        /// <summary>
        /// Builds a single-parameter Func or Action delegate type.
        /// A rule takes exactly one parameter; wrap multiple values in a struct/class.
        /// </summary>
        /// <example>
        /// Value return: Func&lt;Customer, bool&gt;
        /// Void return:  Action&lt;Customer&gt;
        /// </example>
        [RequiresUnreferencedCode("RoslynRules builds delegate types via MakeGenericType which trimming may strip.")]
        private static Type BuildDelegateType(Type returnType, RuleParameter parameter)
        {
            var paramType = parameter.Type;

            return returnType == typeof(void)
                ? typeof(Action<>).MakeGenericType(paramType)
                : typeof(Func<,>).MakeGenericType(paramType, returnType);
        }

        /// <summary>
        /// Builds a single-parameter async delegate type returning Task&lt;TReturn&gt; or Task.
        /// A rule takes exactly one parameter; wrap multiple values in a struct/class.
        /// </summary>
        /// <param name="returnType">The result type (not Task, the inner type).</param>
        /// <param name="parameter">The single parameter definition.</param>
        /// <returns>Func&lt;TParam, Task&lt;TReturn&gt;&gt; or Func&lt;TParam, Task&gt;.</returns>
        [RequiresUnreferencedCode("RoslynRules builds async delegate types via MakeGenericType which trimming may strip.")]
        private static Type BuildAsyncDelegateType(Type returnType, RuleParameter parameter)
        {
            var paramType = parameter.Type;

            if (returnType == typeof(void))
                return typeof(Func<,>).MakeGenericType(paramType, typeof(Task));

            var taskType = typeof(Task<>).MakeGenericType(returnType);
            return typeof(Func<,>).MakeGenericType(paramType, taskType);
        }

        /// <summary>
        /// Invokes the compiler via reflection to create a typed delegate.
        /// </summary>
        [RequiresUnreferencedCode("RoslynRules invokes the compiler via reflection (GetMethod, MakeGenericMethod). This code may not work correctly with trimming or AOT.")]
        private static Delegate CompileDelegate(Compiler.ExpressionCompiler compiler, string expression, Type delegateType, string[] paramNames, string[]? additionalNamespaces, Compiler.AssemblyReferenceProvider? referenceProvider = null)
        {
            return compiler.Compile(delegateType, expression, paramNames, additionalNamespaces, referenceProvider);
        }
    }
}
