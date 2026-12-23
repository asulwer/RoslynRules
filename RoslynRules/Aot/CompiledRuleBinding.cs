using RoslynRules.Models;
using System;
using System.Threading.Tasks;

namespace RoslynRules.Aot
{
    /// <summary>
    /// Build-time-generated, AOT-safe binding for a single rule: its parameter schema and the
    /// pre-compiled expression/action invokers. For each of the expression and action slots, set
    /// at most one invoker — the synchronous one, or the async one when the rule's code awaits.
    /// <para>
    /// Each invoker receives the execution engine's parameter value (the single
    /// <see cref="RuleParameter.Value"/>; a rule takes exactly one parameter) and performs the
    /// explicit casts the source generator emits, so no reflection or <c>DynamicInvoke</c> runs.
    /// </para>
    /// </summary>
    public sealed class CompiledRuleBinding
    {
        /// <summary>
        /// The compile-time parameter schema (name + type) used for execution-time validation.
        /// Null only when the rule has no expression or action of its own (a grouping parent).
        /// </summary>
        public RuleParameter? Parameter { get; init; }

        /// <summary>Synchronous expression invoker: value =&gt; (bool-boxed) result.</summary>
        public Func<object?, object?>? Expression { get; init; }

        /// <summary>Asynchronous expression invoker: value =&gt; Task of the (bool-boxed) result.</summary>
        public Func<object?, Task<object?>>? ExpressionAsync { get; init; }

        /// <summary>Synchronous action invoker: value =&gt; optional result (null for void).</summary>
        public Func<object?, object?>? Action { get; init; }

        /// <summary>Asynchronous action invoker: value =&gt; Task of optional result (null for void).</summary>
        public Func<object?, Task<object?>>? ActionAsync { get; init; }

        /// <summary>
        /// The rule's <see cref="Models.Rule.Expression"/> that <see cref="Expression"/> was built from.
        /// When this or <see cref="ActionText"/> is set, the binding is only used for a rule with exactly the
        /// same text, so that a rule edited after the build never runs its old code. When both are null, the
        /// provider is trusted to return bindings that fit the rule.
        /// </summary>
        public string? ExpressionText { get; init; }

        /// <summary>
        /// The rule's <see cref="Models.Rule.Action"/> that <see cref="Action"/> was built from.
        /// Missing, empty and blank are treated as the same.
        /// </summary>
        public string? ActionText { get; init; }
    }
}
