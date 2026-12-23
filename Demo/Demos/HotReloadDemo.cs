using Demo.Models;
using RoslynRules.HotReload;
using RoslynRules.Json;
using RoslynRules.Models;

namespace Demo.Demos;

/// <summary>
/// Demonstrates changing a rules file while the application is running.
/// </summary>
public static class HotReloadDemo
{
    public static async Task Run()
    {
        var directory = Directory.CreateTempSubdirectory("roslynrules-demo-");
        var file = Path.Combine(directory.FullName, "rules.json");

        try
        {
            Save(file, "customer.Age >= 18");

            using var reloader = WorkflowReloader.Watch(
                file,
                new RuleParameter("customer", typeof(Customer)),
                path => JsonRuleLoader.LoadWorkflowFromFile(path),
                referenceProvider: DemoRunner.ReferenceProvider);

            using var changed = new SemaphoreSlim(0);
            reloader.Reloaded += (_, _) => { Console.WriteLine("  Reloaded"); changed.Release(); };
            reloader.ReloadFailed += (_, e) =>
            {
                Console.WriteLine($"  Reload failed, keeping the last good rules: {e.Error.Message.Split('\n').Last()}");
                changed.Release();
            };

            Print(reloader);

            Save(file, "customer.Age >= 65");
            await changed.WaitAsync(TimeSpan.FromSeconds(10));
            Print(reloader);

            Save(file, "customer.NoSuchProperty > 1");
            await changed.WaitAsync(TimeSpan.FromSeconds(10));
            Print(reloader);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void Save(string file, string expression) => JsonRuleLoader.SaveWorkflowToFile(
        new Workflow { Rules = { new Rule { Description = expression, Expression = expression } } }, file);

    private static void Print(WorkflowReloader reloader)
    {
        var customer = new Customer { Name = "Alice", Age = 40 };
        var result = reloader.Current.Execute(new RuleParameter("customer", typeof(Customer), customer)).First();
        Console.WriteLine($"  Age 40, rule '{result.RuleDescription}': {(result.Success ? "PASS" : "FAIL")}");
    }
}
