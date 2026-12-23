using RoslynRules.Aot;
using RoslynRules.Compiler;
using RoslynRules.Models;
using System.Threading.Tasks;

namespace RoslynRules.Tests
{
    /// <summary>
    /// Runs a single rule the way an app has to: through a workflow. For tests that are about one rule
    /// and don't care about the workflow around it.
    /// </summary>
    internal static class RuleInWorkflow
    {
        public static void CompileInWorkflow(this Rule rule, ExpressionCompiler compiler, RuleParameter parameter,
            string[]? additionalNamespaces = null, AssemblyReferenceProvider? referenceProvider = null)
            => WorkflowOf(rule).Compile(parameter, additionalNamespaces, referenceProvider, compiler: compiler);

        public static void BindInWorkflow(this Rule rule, ICompiledRuleProvider provider)
            => WorkflowOf(rule).BindCompiled(provider);

        public static RuleResult RunInWorkflow(this Rule rule, RuleParameter parameter)
            => WorkflowOf(rule).Execute(rule.Id, parameter);

        public static Task<RuleResult> RunInWorkflowAsync(this Rule rule, RuleParameter parameter)
            => WorkflowOf(rule).ExecuteAsync(rule.Id, parameter);

        private static Workflow WorkflowOf(Rule rule) => rule.Workflow ?? new Workflow { Rules = { rule } };
    }
}
