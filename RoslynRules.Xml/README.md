# RoslynRules.Xml

XML serialization support for RoslynRules. Save and load workflows and rules from XML for configuration-driven rule sets.

## Installation

```bash
dotnet add package RoslynRules.Xml
```

## Usage

### XmlRuleLoader — Live Model Serialization

`XmlRuleLoader` serializes and deserializes live `Workflow` and `Rule` instances.
Use this for configuration files where rules are loaded and then compiled at runtime.

#### Serialize

```csharp
using RoslynRules.Xml;
using RoslynRules.Models;

var workflow = new Workflow
{
    Description = "Validation rules",
    Rules = new List<Rule>
    {
        new Rule { Description = "Adult check", Expression = "customer.Age >= 18" }
    }
};

var xml = XmlRuleLoader.Serialize(workflow);
File.WriteAllText("rules.xml", xml);
```

#### Deserialize

```csharp
var workflow = XmlRuleLoader.DeserializeWorkflow(xml);
workflow.Compile(new RuleParameter("customer", typeof(Customer)));
var results = workflow.Execute(new RuleParameter("customer", typeof(Customer), customer));
```

#### File Helpers

```csharp
XmlRuleLoader.SaveWorkflowToFile(workflow, "rules.xml");
var loaded = XmlRuleLoader.LoadWorkflowFromFile("rules.xml");
```

#### Schema Validation

Validate XML against an embedded XSD schema before deserialization.

```csharp
// Validate during load — throws InvalidOperationException with line/position details
var workflow = XmlRuleLoader.LoadWorkflowFromFile("rules.xml", validateSchema: true);

// Or validate manually
var errors = XmlSchemaValidator.ValidateWorkflow(xml);
if (errors.Count > 0)
{
    Console.WriteLine(string.Join("\n", errors));
}
```

Validation checks: element ordering, required elements/attributes, GUID format, SemVer format (including prerelease and build metadata), boolean/integer/double types, and nested child rule structure.

### Mistakes in a File

A value that is missing gets its default. A value that is there but can't be read, such as `IsActive="no"`, throws `FormatException` and names the rule and the line. `IsActive` can be `true`, `false`, `1` or `0`.

### XmlSnapshotSerializer

`XmlSnapshotSerializer` saves and loads immutable `WorkflowSnapshot` and `RuleSnapshot` objects. It works under both JIT and Native AOT.

A snapshot contains rule **definitions**, not compiled code. A restored workflow is compiled when it runs; under AOT, bind it first.

```csharp
using RoslynRules.Snapshots;
using RoslynRules.Xml;

// Save
var serializer = new XmlSnapshotSerializer();
SnapshotManager.SaveSnapshot(WorkflowSnapshot.FromWorkflow(workflow), serializer, "rules.snap.xml");

// Load
var restored = SnapshotManager.RestoreWorkflow(SnapshotManager.LoadSnapshot(serializer, "rules.snap.xml"));

// restored.BindCompiled(new RoslynRules.Generated.CompiledRuleProvider());  // only for Native AOT
var results = restored.Execute(new RuleParameter("customer", typeof(Customer), customer));
```

See the [Native AOT guide](https://github.com/asulwer/RoslynRules/blob/master/docs/aot.md) for `BindCompiled`.

#### File Helpers

```csharp
// Save snapshot to file
serializer.SaveWorkflowToFile(snapshot, "workflow.snap.xml");

// Load snapshot from file
var loaded = serializer.LoadWorkflowFromFile("workflow.snap.xml");
```

### XML Format

#### Live Model (XmlRuleLoader)

```xml
<Workflow Id="550e8400-e29b-41d4-a716-446655440000" Version="1.0.0" CreatedAt="2024-01-01T00:00:00.0000000Z" ModifiedAt="2024-01-01T00:00:00.0000000Z" IsActive="true">
  <Description>Validation rules</Description>
  <Rules>
    <Rule Id="6ba7b810-9dad-11d1-80b4-00c04fd430c8" Version="1.0.0" CreatedAt="2024-01-01T00:00:00.0000000Z" ModifiedAt="2024-01-01T00:00:00.0000000Z" IsActive="true" Priority="0">
      <Description>Adult check</Description>
      <Expression>customer.Age >= 18</Expression>
    </Rule>
  </Rules>
</Workflow>
```

#### Snapshot (XmlSnapshotSerializer)

```xml
<WorkflowSnapshot Id="550e8400-e29b-41d4-a716-446655440000" Version="1.0.0" CreatedAt="2024-01-01T00:00:00.0000000Z" ModifiedAt="2024-01-01T00:00:00.0000000Z" IsActive="true">
  <Description>Validation rules</Description>
  <Rules>
    <RuleSnapshot Id="6ba7b810-9dad-11d1-80b4-00c04fd430c8" Version="1.0.0" CreatedAt="2024-01-01T00:00:00.0000000Z" ModifiedAt="2024-01-01T00:00:00.0000000Z" IsActive="true" Priority="0">
      <Description>Adult check</Description>
      <Expression>customer.Age >= 18</Expression>
    </RuleSnapshot>
  </Rules>
</WorkflowSnapshot>
```

## AOT Compatibility

This extension uses `System.Xml.Linq` (XDocument) which is compatible with AOT/trimming. No reflection-based serialization is used. `XmlSnapshotSerializer` works under Native AOT for both saving and loading.
