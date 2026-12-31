using RoslynRules.Exceptions;
using System;
using System.Diagnostics.CodeAnalysis;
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
            RuleParameter[] parameters, string[]? additionalNamespaces, Compiler.AssemblyReferenceProvider? referenceProvider)
        {
            var isAction = returnType == typeof(void);
            if (isAction ? string.IsNullOrWhiteSpace(text) : string.IsNullOrEmpty(text))
                return null;

            try
            {
                return CompiledDelegateFactory.Wrap(CompileDelegate(compiler, text, returnType, parameters, additionalNamespaces, referenceProvider));
            }
            catch (Exception ex)
            {
                throw new RuleCompilationException(rule.Id,
                    $"The {(isAction ? "Action" : "Expression")} of rule '{rule.Description}' (Id: {rule.Id}) does not compile. {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Compiles code into a delegate that takes the value of the parameter, or an array with all values when
        /// there are several parameters.
        /// </summary>
        /// <example>
        /// Value return: Func&lt;Customer, bool&gt;, or Func&lt;Customer, Task&lt;bool&gt;&gt; for async code.
        /// Void return:  Action&lt;Customer&gt;, or Func&lt;Customer, Task&gt; for async code.
        /// Several parameters: the same with object[] instead of Customer.
        /// </example>
        [RequiresUnreferencedCode("RoslynRules builds delegate types via MakeGenericType which trimming may strip.")]
        private static Delegate CompileDelegate(Compiler.ExpressionCompiler compiler, string text, Type returnType, RuleParameter[] parameters,
            string[]? additionalNamespaces, Compiler.AssemblyReferenceProvider? referenceProvider = null)
        {
            if (returnType != typeof(void) && Compiler.ExpressionChange.Find(text) is { } change)
                throw new InvalidOperationException($"It changes a value: '{change}'. {Compiler.ExpressionChange.Advice}");

            var listTypes = parameters.Length > 1 ? Array.ConvertAll(parameters, p => p.Type) : null;
            var inputType = listTypes is null ? parameters[0].Type : typeof(object[]);

            Type delegateType;
            if (Compiler.AwaitUsage.Of(text).IsAsync)
                delegateType = typeof(Func<,>).MakeGenericType(inputType, returnType == typeof(void) ? typeof(Task) : typeof(Task<>).MakeGenericType(returnType));
            else
                delegateType = returnType == typeof(void)
                    ? typeof(Action<>).MakeGenericType(inputType)
                    : typeof(Func<,>).MakeGenericType(inputType, returnType);

            return compiler.Compile(delegateType, text, Array.ConvertAll(parameters, p => p.Name), additionalNamespaces, referenceProvider, listTypes);
        }
    }
}
