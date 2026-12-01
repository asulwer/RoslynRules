using System;
using System.Diagnostics.CodeAnalysis;

namespace RoslynRules.Aot
{
    /// <summary>
    /// Supplies pre-compiled rule logic produced at build time by the RoslynRules source
    /// generator, keyed by rule <see cref="Models.Rule.Id"/>. Consumed by
    /// <see cref="Models.Workflow.BindCompiled"/> / <see cref="Models.Rule.BindCompiled"/> to wire
    /// delegates without Roslyn — the Native-AOT path. Implementations are AOT-safe: they return
    /// typed delegates generated as ordinary C#, so no dynamic code generation or assembly loading
    /// occurs at runtime.
    /// </summary>
    public interface ICompiledRuleProvider
    {
        /// <summary>
        /// Attempts to get the compiled binding for the given rule id. Returns false for rules the
        /// generator produced no logic for (for example a parent rule that only groups children).
        /// </summary>
        /// <param name="ruleId">The rule's unique identifier.</param>
        /// <param name="binding">The compiled binding when found; otherwise null.</param>
        /// <returns>True if a binding exists for the rule id.</returns>
        bool TryGetBinding(Guid ruleId, [NotNullWhen(true)] out CompiledRuleBinding? binding);
    }
}
