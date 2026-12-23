using RoslynRules.Models;
using RoslynRules.Templates;
using Demo.Models;

namespace Demo.Demos;

public static class TemplateInstantiationDemo
{
    public static Task Run()
    {
        var template = new RuleTemplate
        {
            Description = "Age threshold check",
            Expression = "customer.Age >= {minAge}",
        };
        template.Placeholders.Add("minAge", PlaceholderKind.Value);

        var values = new Dictionary<string, object> { ["minAge"] = 21 };
        var workflow = new Workflow { Rules = { template.Instantiate(values) } };
        workflow.Compile(new RuleParameter("customer", typeof(Customer)), null, DemoRunner.ReferenceProvider);

        var param = new RuleParameter("customer", typeof(Customer), DemoRunner.Customers.First(c => c.Age >= 21));
        var result = workflow.Execute(param).Single();
        DemoRunner.PrintResult(result, "Template: age >= 21");

        return Task.CompletedTask;
    }
}
