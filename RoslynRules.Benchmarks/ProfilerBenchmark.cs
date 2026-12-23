using RoslynRules.Models;
using RoslynRules.Profiling;
using System.Diagnostics;

namespace RoslynRules.Benchmarks
{
    /// <summary>
    /// Compares workflow execution with and without an active profiler session.
    /// </summary>
    public static class ProfilerBenchmark
    {
        private const int Rules = 10;
        private const int Runs = 20_000;

        public static void Run()
        {
            Console.WriteLine("=== Profiler Benchmark ===\n");

            var parameter = new RuleParameter("x", typeof(int), 1);
            var workflow = new Workflow();
            for (var i = 0; i < Rules; i++)
                workflow.Rules.Add(new Rule { Expression = $"x > -{i}" });
            workflow.Compile(parameter);

            Measure(workflow, parameter); // warm up
            Console.WriteLine($"  No session:     {Measure(workflow, parameter):F0} ns/rule");

            using var session = ProfilerSession.Start(workflow);
            Console.WriteLine($"  Active session: {Measure(workflow, parameter):F0} ns/rule");
        }

        private static double Measure(Workflow workflow, RuleParameter parameter)
        {
            var sw = Stopwatch.StartNew();
            for (var i = 0; i < Runs; i++)
                foreach (var _ in workflow.Execute(parameter)) { }
            return sw.Elapsed.TotalNanoseconds / Runs / Rules;
        }
    }
}
