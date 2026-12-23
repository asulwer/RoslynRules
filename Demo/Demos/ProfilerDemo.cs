using Demo.Models;
using RoslynRules.Models;
using RoslynRules.Profiling;

namespace Demo.Demos;

/// <summary>
/// Demonstrates finding out where a workflow spends its time.
/// </summary>
public static class ProfilerDemo
{
    public static Task Run()
    {
        var eligible = new Rule { Description = "Eligible", Expression = "customer.IsActive" };
        eligible.ChildRules.Add(new Rule { Description = "Adult", Expression = "customer.Age >= 18" });
        eligible.ChildRules.Add(new Rule { Description = "Credit lookup", Expression = Slow(15) });

        var workflow = new Workflow
        {
            Rules =
            {
                eligible,
                new Rule { Description = "Offer discount", Expression = Slow(5), DependsOnRuleId = eligible.Id },
                new Rule { Description = "VIP", Expression = "customer.IsVip" }
            }
        };
        workflow.Compile(new RuleParameter("customer", typeof(Customer)), null, DemoRunner.ReferenceProvider);
        var customer = new RuleParameter("customer", typeof(Customer), new Customer { Name = "Alice", Age = 40, IsActive = true });

        using var session = ProfilerSession.Start(workflow);
        workflow.Execute(customer).ToList();
        workflow.ExecuteParallel(customer);

        var report = session.Report();
        foreach (var rule in report.Rules)
            Console.WriteLine($"  {rule.Description,-15} calls={rule.Calls}  self={rule.SelfMs,6:F2} ms  total={rule.TotalMs,6:F2} ms");

        var path = Path.Combine(AppContext.BaseDirectory, "profile.speedscope.json");
        report.WriteSpeedscope(path);
        Console.WriteLine($"  Flame graph: open {path} at https://www.speedscope.app");

        return Task.CompletedTask;
    }

    // Stands in for real work such as a database lookup.
    private static string Slow(int ms) =>
        $"new System.Func<bool>(() => {{ System.Threading.Thread.Sleep({ms}); return true; }})()";
}
