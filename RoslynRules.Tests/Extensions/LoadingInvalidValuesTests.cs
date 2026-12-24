using FluentAssertions;
using RoslynRules.Json;
using RoslynRules.Models;
using RoslynRules.Snapshots;
using RoslynRules.Xml;
using System;
using System.IO;
using System.Linq;
using Xunit;
using Workflow = global::RoslynRules.Models.Workflow;

namespace RoslynRules.Tests.Extensions
{
    /// <summary>
    /// Rule files are often edited by hand. A mistake must be an error and not quietly change which rules run.
    /// </summary>
    public class LoadingInvalidValuesTests
    {
        private static Rule Full() => new()
        {
            Description = "Limit", Expression = "x > 1", IsActive = false, Priority = 3, Timeout = TimeSpan.FromSeconds(1.5),
            CacheDuration = TimeSpan.FromDays(2), DependsOnRuleId = Guid.NewGuid(), ChildRules = { new Rule { Description = "Child", Action = "x.ToString()" } }
        };

        private static string Xml(Func<string, string> change) => change(XmlRuleLoader.Serialize(new Workflow { Rules = { Full() } }));

        [Theory]
        [InlineData("0", false)]
        [InlineData("1", true)]
        [InlineData("false", false)]
        [InlineData("True", true)]
        [InlineData(" false ", false)]
        public void Xml_IsActive_AcceptsEveryWayToWriteIt(string text, bool expected)
        {
            var xml = Xml(x => x.Replace("IsActive=\"false\"", $"IsActive=\"{text}\""));

            XmlRuleLoader.DeserializeWorkflow(xml).Rules[0].IsActive.Should().Be(expected);
            new XmlSnapshotSerializer().DeserializeWorkflow(ToSnapshotXml(xml)).Rules[0].IsActive.Should().Be(expected);
        }

        private static string ToSnapshotXml(string xml) => xml
            .Replace("<Workflow ", "<WorkflowSnapshot ").Replace("</Workflow>", "</WorkflowSnapshot>")
            .Replace("<Rule ", "<RuleSnapshot ").Replace("</Rule>", "</RuleSnapshot>");

        [Theory]
        [InlineData("IsActive=\"false\"", "IsActive=\"no\"", "IsActive")]
        [InlineData("IsActive=\"false\"", "IsActive=\"\"", "IsActive")]
        [InlineData("Priority=\"3\"", "Priority=\"high\"", "Priority")]
        [InlineData("Priority=\"3\"", "Priority=\"99999999999\"", "Priority")]
        [InlineData("<Timeout>1.5</Timeout>", "<Timeout>1,5s</Timeout>", "Timeout")]
        [InlineData("<Timeout>1.5</Timeout>", "<Timeout>NaN</Timeout>", "Timeout")]
        [InlineData("<CacheDuration>172800</CacheDuration>", "<CacheDuration>two days</CacheDuration>", "CacheDuration")]
        [InlineData("<DependsOnRuleId>", "<DependsOnRuleId>x", "DependsOnRuleId")]
        [InlineData("<Rule Id=\"", "<Rule Id=\"x", "Id")]
        [InlineData("<Rule Id", "<Rule CreatedAt=\"yesterday\" Id", "CreatedAt")]
        public void Xml_UnreadableValue_IsAnErrorThatSaysWhere(string find, string replace, string name)
        {
            var xml = Xml(x => replace.Contains("yesterday")
                ? System.Text.RegularExpressions.Regex.Replace(x, "(<Rule [^>]*?)CreatedAt=\"[^\"]*\"", "$1CreatedAt=\"yesterday\"")
                : x.Replace(find, replace));

            foreach (var load in new Action[]
            {
                () => XmlRuleLoader.DeserializeWorkflow(xml),
                () => new XmlSnapshotSerializer().DeserializeWorkflow(ToSnapshotXml(xml))
            })
            {
                load.Should().Throw<FormatException>().WithMessage($"*not a valid {name} for the Rule*").WithMessage("*on line *");
            }
        }

        [Fact]
        public void Xml_MissingOrEmptyValues_GetTheirDefault()
        {
            var rule = XmlRuleLoader.DeserializeRule("<Rule><Expression>true</Expression><Timeout /><DependsOnRuleId> </DependsOnRuleId></Rule>");

            rule.Should().Match<Rule>(r => r.IsActive && r.Priority == 0 && r.Timeout == null && r.DependsOnRuleId == null && r.Id != Guid.Empty);
        }

        [Fact]
        public void SavedFiles_PassValidation()
        {
            var path = Path.GetTempFileName();
            try
            {
                foreach (var rule in new[] { Full(), new Rule { Description = "Simple", Expression = "true" }, new Rule { Description = "Action", Action = "x.ToString()" } })
                {
                    JsonRuleLoader.SaveRuleToFile(rule, path);
                    JsonRuleLoader.LoadRuleFromFile(path, validateSchema: true).Should().BeEquivalentTo(rule, o => o.Excluding(m => m.Path.EndsWith("ParentRule") || m.Path.Contains("Metrics")).IgnoringCyclicReferences());
                    XmlRuleLoader.SaveRuleToFile(rule, path);
                    XmlRuleLoader.LoadRuleFromFile(path, validateSchema: true).DependsOnRuleId.Should().Be(rule.DependsOnRuleId);
                }

                JsonRuleLoader.SaveWorkflowToFile(new Workflow { Description = "W", Rules = { Full() } }, path);
                JsonRuleLoader.LoadWorkflowFromFile(path, validateSchema: true).Rules.Should().ContainSingle();
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Theory]
        [InlineData("\"priority\": 1.5", "'rules[0].priority' must be an integer")]
        [InlineData("\"priority\": 99999999999", "'rules[0].priority' must be an integer")]
        [InlineData("\"timeout\": \"5s\"", "'rules[0].timeout' must be a number")]
        [InlineData("\"dependsOnRuleId\": \"x\"", "'rules[0].dependsOnRuleId' must be a valid GUID")]
        [InlineData("\"childRules\": [ { \"id\": \"550e8400-e29b-41d4-a716-446655440001\", \"description\": \"C\", \"expression\": \"true\", \"isActive\": 0 } ]", "'rules[0].childRules[0].isActive' must be a boolean")]
        public void Json_MistakeAtAnyLevel_IsReported(string field, string expected)
        {
            var json = "{ \"id\": \"550e8400-e29b-41d4-a716-446655440000\", \"description\": \"W\", \"rules\": [ { \"id\": \"550e8400-e29b-41d4-a716-446655440002\", \"description\": \"R\", \"expression\": \"true\", \"action\": null, " + field + " } ] }";

            JsonSchemaValidator.ValidateWorkflow(json).Should().ContainSingle().Which.Should().Contain(expected);
        }
    }
}
