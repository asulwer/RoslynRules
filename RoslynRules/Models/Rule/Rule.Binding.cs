using RoslynRules.Aot;
using System;
using System.Linq;

namespace RoslynRules.Models
{
    public sealed partial class Rule
    {
        // ==================== AOT BINDING ====================

        /// <summary>
        /// Binds pre-compiled delegates from a build-time, source-generated
        /// <see cref="ICompiledRuleProvider"/> instead of compiling via Roslyn. This is the
        /// Native-AOT execution path: no reflection, no dynamic code generation, no assembly
        /// loading. Recursively binds active child rules. After binding, the rule is locked for
        /// mutation exactly as <see cref="Compile"/> locks it.
        /// </summary>
        /// <param name="provider">Supplies compiled bindings keyed by rule id.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="provider"/> is null.</exception>
        public void BindCompiled(ICompiledRuleProvider provider)
        {
            if (provider is null)
                throw new ArgumentNullException(nameof(provider));

            // Structural validation is AOT-safe (no compilation) and mirrors Compile.
            ValidateNoCircularReferences();

            if (provider.TryGetBinding(Id, out var binding))
            {
                _compiledParameter = binding.Parameter;

                _compiledExpression = binding.ExpressionAsync is not null
                    ? new CompiledAsyncInvoker(binding.ExpressionAsync)
                    : binding.Expression is not null
                        ? new CompiledInvoker(binding.Expression)
                        : null;

                _compiledAction = binding.ActionAsync is not null
                    ? new CompiledAsyncInvoker(binding.ActionAsync)
                    : binding.Action is not null
                        ? new CompiledInvoker(binding.Action)
                        : null;
            }

            foreach (var child in ChildRules.Where(r => r.IsActive))
            {
                child.BindCompiled(provider);
            }

            _isCompiled = true; // Lock properties after binding, like Compile.
        }
    }
}
