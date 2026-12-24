using RoslynRules.Models;
using RoslynRules.Snapshots;
using System.Globalization;
using System.Xml.Linq;

namespace RoslynRules.Xml;

/// <summary>
/// XML serializer for workflow and rule snapshots.
/// Uses System.Xml.Linq for AOT/trimming compatibility.
/// 
/// Works under both JIT and AOT. A snapshot stores rule definitions, not compiled code.
/// </summary>
public sealed class XmlSnapshotSerializer : ISnapshotSerializer
{
    /// <inheritdoc />
    public string Serialize(WorkflowSnapshot snapshot)
    {
        var document = new XDocument(ToXElement(snapshot));
        return document.ToString(SaveOptions.None);
    }

    /// <inheritdoc />
    public WorkflowSnapshot DeserializeWorkflow(string data)
    {
        var element = XDocument.Parse(data, LoadOptions.SetLineInfo).Root ?? throw new InvalidOperationException("Invalid XML: missing root element.");
        return ToWorkflowSnapshot(element);
    }

    /// <inheritdoc />
    public string Serialize(RuleSnapshot snapshot)
    {
        var document = new XDocument(ToXElement(snapshot));
        return document.ToString(SaveOptions.None);
    }

    /// <inheritdoc />
    public RuleSnapshot DeserializeRule(string data)
    {
        var element = XDocument.Parse(data, LoadOptions.SetLineInfo).Root ?? throw new InvalidOperationException("Invalid XML: missing root element.");
        return ToRuleSnapshot(element);
    }

    // ==================== SERIALIZATION ====================

    private static XElement ToXElement(WorkflowSnapshot snapshot)
    {
        var element = new XElement("WorkflowSnapshot",
            new XAttribute("Id", snapshot.Id),
            new XAttribute("Version", snapshot.Version.ToString()),
            new XAttribute("CreatedAt", snapshot.CreatedAt.ToString("O", CultureInfo.InvariantCulture)),
            new XAttribute("ModifiedAt", snapshot.ModifiedAt.ToString("O", CultureInfo.InvariantCulture)),
            new XAttribute("IsActive", snapshot.IsActive),
            ElementOrNull("Description", snapshot.Description),
            ElementOrNull("ModifiedBy", snapshot.ModifiedBy)
        );

        var rulesElement = new XElement("Rules");
        foreach (var rule in snapshot.Rules)
        {
            rulesElement.Add(ToXElement(rule));
        }
        element.Add(rulesElement);

        return element;
    }

    private static XElement ToXElement(RuleSnapshot snapshot)
    {
        var element = new XElement("RuleSnapshot",
            new XAttribute("Id", snapshot.Id),
            new XAttribute("Version", snapshot.Version.ToString()),
            new XAttribute("CreatedAt", snapshot.CreatedAt.ToString("O", CultureInfo.InvariantCulture)),
            new XAttribute("ModifiedAt", snapshot.ModifiedAt.ToString("O", CultureInfo.InvariantCulture)),
            new XAttribute("IsActive", snapshot.IsActive),
            new XAttribute("Priority", snapshot.Priority),
            ElementOrNull("Description", snapshot.Description),
            ElementOrNull("DescriptionKey", snapshot.DescriptionKey),
            ElementOrNull("Expression", snapshot.Expression),
            ElementOrNull("Action", snapshot.Action),
            ElementOrNull("ModifiedBy", snapshot.ModifiedBy)
        );

        if (snapshot.Timeout.HasValue)
            element.Add(new XElement("Timeout", snapshot.Timeout.Value.TotalSeconds));

        if (snapshot.CacheDuration.HasValue)
            element.Add(new XElement("CacheDuration", snapshot.CacheDuration.Value.TotalSeconds));

        if (snapshot.WorkflowId.HasValue)
            element.Add(new XElement("WorkflowId", snapshot.WorkflowId.Value));

        if (snapshot.ParentRuleId.HasValue)
            element.Add(new XElement("ParentRuleId", snapshot.ParentRuleId.Value));

        if (snapshot.DependsOnRuleId.HasValue)
            element.Add(new XElement("DependsOnRuleId", snapshot.DependsOnRuleId.Value));

        if (snapshot.ChildRules.Any())
        {
            var children = new XElement("ChildRules");
            foreach (var child in snapshot.ChildRules)
            {
                children.Add(ToXElement(child));
            }
            element.Add(children);
        }

        return element;
    }

    private static XElement? ElementOrNull(string name, string? value)
        => string.IsNullOrEmpty(value) ? null : new XElement(name, value);

    // ==================== DESERIALIZATION ====================

    private static WorkflowSnapshot ToWorkflowSnapshot(XElement element) => new()
    {
        Id = element.Id(),
        Version = element.Version(),
        CreatedAt = element.Date("CreatedAt"),
        ModifiedAt = element.Date("ModifiedAt"),
        IsActive = element.IsActive(),
        Description = element.Text("Description") ?? string.Empty,
        ModifiedBy = element.Text("ModifiedBy"),
        Rules = ToRuleSnapshots(element.Element("Rules"))
    };

    private static RuleSnapshot ToRuleSnapshot(XElement element) => new()
    {
        Id = element.Id(),
        Version = element.Version(),
        CreatedAt = element.Date("CreatedAt"),
        ModifiedAt = element.Date("ModifiedAt"),
        IsActive = element.IsActive(),
        Priority = element.Priority(),
        Description = element.Text("Description") ?? string.Empty,
        DescriptionKey = element.Text("DescriptionKey"),
        Expression = element.Text("Expression") ?? string.Empty,
        Action = element.Text("Action") ?? string.Empty,
        ModifiedBy = element.Text("ModifiedBy"),
        Timeout = element.Seconds("Timeout"),
        CacheDuration = element.Seconds("CacheDuration"),
        WorkflowId = element.OptionalId("WorkflowId"),
        ParentRuleId = element.OptionalId("ParentRuleId"),
        DependsOnRuleId = element.OptionalId("DependsOnRuleId"),
        ChildRules = ToRuleSnapshots(element.Element("ChildRules"))
    };

    private static List<RuleSnapshot> ToRuleSnapshots(XElement? list)
        => list?.Elements("RuleSnapshot").Select(ToRuleSnapshot).ToList() ?? [];
}
