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
        /// Compiles the Expression and Action into delegates using the supplied compiler.
        /// Validates against circular child references before compilation.
        /// After compilation, all properties become immutable to ensure thread safety.
        /// Recursively compiles all active child rules.
        /// </summary>
        /// <param name="compiler">The expression compiler instance.</param>
        /// <param name="parameters">Parameter definitions used for compilation.</param>
        /// <param name="additionalNamespaces">Extra namespaces for expression compilation.</param>
        /// <param name="referenceProvider">Optional custom assembly reference provider for sandboxing.</param>
        public void Compile(Compiler.ExpressionCompiler compiler, RuleParameter parameter, string[]? additionalNamespaces = null, Compiler.AssemblyReferenceProvider? referenceProvider = null)
        {
            AotCompatibility.ThrowIfAot(nameof(Rule.Compile));

            if (parameter is null)
                throw new ArgumentNullException(nameof(parameter));

            // Store the parameter schema for execution-time validation.
            _compiledParameter = parameter;

            // Validate no circular references before compiling.
            ValidateNoCircularReferences();

            var paramNames = new[] { parameter.Name };

            if (!string.IsNullOrEmpty(Expression))
            {
                var isAsync = IsAsyncExpression(Expression);
                var delegateType = isAsync
                    ? BuildAsyncDelegateType(typeof(bool), parameter)
                    : BuildDelegateType(typeof(bool), parameter);
                var rawDelegate = CompileDelegate(compiler, Expression, delegateType, paramNames, additionalNamespaces, referenceProvider);
                _compiledExpression = CompiledDelegateFactory.Wrap(rawDelegate);
            }

            if (!string.IsNullOrEmpty(Action))
            {
                var isAsync = IsAsyncExpression(Action);
                var delegateType = isAsync
                    ? BuildAsyncDelegateType(typeof(void), parameter)
                    : BuildDelegateType(typeof(void), parameter);
                var rawDelegate = CompileDelegate(compiler, Action, delegateType, paramNames, additionalNamespaces, referenceProvider);
                _compiledAction = CompiledDelegateFactory.Wrap(rawDelegate);
            }

            // Compile children recursively
            foreach (var child in ChildRules.Where(r => r.IsActive))
            {
                child.Compile(compiler, parameter, additionalNamespaces, referenceProvider);
            }

            _isCompiled = true; // Lock properties after compilation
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
            var method = compiler.GetType().GetMethod("Compile")!.MakeGenericMethod(delegateType);
            var result = method.Invoke(compiler, new object?[] { expression, paramNames, additionalNamespaces ?? Array.Empty<string>(), referenceProvider });
            if (result is not Delegate delegateResult)
                throw new RuleCompilationException("Compiler did not return a valid delegate.");
            return delegateResult;
        }
    }
}
