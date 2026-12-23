using RoslynRules.Models;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace RoslynRules.Abstractions
{
    /// <summary>
    /// Core abstraction for a rules engine that compiles and evaluates rules against input parameters.
    /// Implemented by <see cref="Models.Workflow"/>.
    /// Enables dependency injection, unit testing with mocks, and swapping implementations.
    /// </summary>
    public interface IRuleEngine
    {
        /// <summary>
        /// Validates all rules without compiling them.
        /// Throws a <see cref="Exceptions.RulesException"/> derivative if validation fails.
        /// </summary>
        void Validate();

        /// <summary>
        /// Validates all rules without compiling them, returning all errors found.
        /// Does not throw — returns an empty array if validation succeeds.
        /// </summary>
        /// <returns>Array of validation errors. Empty if valid.</returns>
        ValidationError[] ValidateAll();

        /// <summary>
        /// Prepares all rules for the given parameter. Optional: executing compiles what is new or changed.
        /// </summary>
        /// <param name="parameter">Input parameter definition (name + type). A rule takes exactly one parameter; wrap multiple values in a struct/class.</param>
        /// <param name="additionalNamespaces">Optional extra namespaces for compilation.</param>
        /// <param name="referenceProvider">Optional custom assembly reference provider.</param>
        void Compile(RuleParameter parameter, string[]? additionalNamespaces = null, Compiler.AssemblyReferenceProvider? referenceProvider = null);

        /// <summary>
        /// Runs one rule, after the rule it depends on.
        /// </summary>
        /// <param name="ruleId">Id of the rule to run.</param>
        /// <param name="parameter">Runtime parameter value (name + value).</param>
        /// <returns>The result of that rule. Success and IsActive are both false when it is switched off.</returns>
        /// <exception cref="NotSupportedException">Thrown by engines that cannot run one rule.</exception>
        RuleResult Execute(Guid ruleId, RuleParameter parameter)
            => throw new NotSupportedException($"{GetType().Name} cannot run a single rule.");

        /// <summary>
        /// Runs one rule asynchronously, after the rule it depends on.
        /// </summary>
        /// <param name="ruleId">Id of the rule to run.</param>
        /// <param name="parameter">Runtime parameter value.</param>
        /// <param name="cancellationToken">Optional cancellation token.</param>
        /// <returns>The result of that rule. Success and IsActive are both false when it is switched off.</returns>
        /// <exception cref="NotSupportedException">Thrown by engines that cannot run one rule.</exception>
        Task<RuleResult> ExecuteAsync(Guid ruleId, RuleParameter parameter, CancellationToken cancellationToken = default)
            => throw new NotSupportedException($"{GetType().Name} cannot run a single rule.");

        /// <summary>
        /// Executes all rules sequentially against the provided input value.
        /// </summary>
        /// <param name="parameter">Runtime parameter value (name + value).</param>
        /// <returns>Results for every executed rule.</returns>
        IEnumerable<RuleResult> Execute(RuleParameter parameter);

        /// <summary>
        /// Executes all rules asynchronously.
        /// For sync rules this is equivalent to <see cref="Execute(RuleParameter)"/> wrapped in an async stream.
        /// </summary>
        /// <param name="parameter">Runtime parameter value.</param>
        /// <param name="cancellationToken">Optional cancellation token.</param>
        /// <returns>Async stream of results for every executed rule.</returns>
        IAsyncEnumerable<RuleResult> ExecuteAsync(RuleParameter parameter, CancellationToken cancellationToken = default);

        /// <summary>
        /// Executes independent rules in parallel for maximum throughput.
        /// Rules with dependencies (DependsOnRuleId) still run after their dependency completes.
        /// </summary>
        /// <param name="parameter">Runtime parameter value.</param>
        /// <returns>Results for every executed rule.</returns>
        RuleResult[] ExecuteParallel(RuleParameter parameter);

        /// <summary>
        /// Executes rules in parallel asynchronously.
        /// </summary>
        /// <param name="parameter">Runtime parameter value.</param>
        /// <param name="cancellationToken">Optional cancellation token.</param>
        /// <returns>Results for every executed rule.</returns>
        Task<RuleResult[]> ExecuteParallelAsync(RuleParameter parameter, CancellationToken cancellationToken = default);
    }
}
