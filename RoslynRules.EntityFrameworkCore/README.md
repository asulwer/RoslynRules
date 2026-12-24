# RoslynRules.EFCore

EF Core integration for RoslynRules. Provides entity mapping and lazy loading support while keeping the core `Rule` model sealed.

## Problem

`Rule` is `sealed`. This prevents EF Core lazy loading proxies from working (proxies require subclassing).

## Solution

This package provides **separate EF entities** (`RuleEntity`, `WorkflowEntity`) that map to the same database schema. You use EF's entities for persistence and lazy loading, then convert to sealed domain models for execution.

## Usage

### 1. Configure your DbContext

```csharp
public class AppDbContext : DbContext
{
    public DbSet<WorkflowEntity> Workflows { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ConfigureRoslynRules();
    }
}
```

### 2. Load with lazy loading, convert to domain model

```csharp
// Lazy loading works — RuleEntity is NOT sealed
var entity = await db.Workflows.FirstAsync();

// Convert to sealed domain model
var workflow = entity.ToDomainModel();

// Compile and execute as usual
workflow.Compile(new RuleParameter("customer", typeof(Customer)));
var results = workflow.Execute(new RuleParameter("customer", typeof(Customer), customer));
```

### 3. Save a workflow

```csharp
// Adds the workflow, or changes the stored one to match. Rules the workflow no longer has are deleted.
await db.AddOrUpdateWorkflowAsync(workflow);
await db.SaveChangesAsync();
```

The order of the rules is saved as well. The id of a rule must be unique in the whole table, so give the rules of a copied workflow new ids. For a workflow that is certainly new, `db.Add(WorkflowEntity.FromDomainModel(workflow))` works too.

Child rules saved this way also belong to the workflow, so `Include(w => w.Rules)` loads the whole tree.

## Upgrading an Existing Database

`RuleEntity` has a new required column `Position`, the place of a rule among the rules of the same workflow or parent. Add a migration:

```powershell
dotnet ef migrations add AddRulePosition
```

Apply it to the database before the app loads rules. Without the column, every query for rules fails, for example with `column r.Position does not exist` on PostgreSQL.

Existing rows get `0`. Rules with the same position keep the order in which the database returns them, so nothing changes until you store positions. Saving a workflow with `AddOrUpdateWorkflowAsync` stores them.

New `RuleEntity` objects have priority `0`, like new rules. It was `50`.

## SQL Server

- `Timeout` and `CacheDuration` are stored as `bigint` (ticks), because its `time` type ends at 24 hours. SQL Server cannot convert existing `time` columns. If you have them because you changed the migration by hand, replace the `AlterColumn` calls in the new migration with `DropColumn` and `AddColumn`. The stored durations are lost, so note them first.
- SQL Server does not allow a cascade from parent rules to child rules next to the one from workflows to rules. Entity Framework deletes the child rules instead, so load them before you delete a parent rule yourself.

## Entity Mapping

| Entity Property | Domain Property | Notes |
|-----------------|-----------------|-------|
| `Id` | `Id` | Primary key |
| `Description` | `Description` | |
| `DescriptionKey` | `DescriptionKey` | Localization key |
| `Expression` | `Expression` | C# expression body |
| `Action` | `Action` | Assignment expression |
| `IsActive` | `IsActive` | |
| `Priority` | `Priority` | Execution order |
| `Position` | Order in the list | Order of rules with the same priority |
| `Version` | `Version` | SemVer (major.minor.patch) |
| `Timeout` | `Timeout` | Optional time |
| `CacheDuration` | `CacheDuration` | Optional time |
| `DependsOnRuleId` | `DependsOnRuleId` | Optional dependency |
| `ParentRuleId` | `ParentRuleId` | Optional parent |
| `WorkflowId` | `WorkflowId` | Optional workflow ref |
| `ModifiedBy` | `ModifiedBy` | Audit trail |
| `CreatedAt` | `CreatedAt` | Audit trail |
| `ModifiedAt` | `ModifiedAt` | Audit trail |
| `ChildRules` | `ChildRules` | Recursive collection |

## How It Works

| Layer | Type | Sealed | Lazy Loading |
|-------|------|--------|-------------|
| `RuleEntity` | EF persistence | No | Yes |
| `Rule` | Domain/execution | Yes | No |

`ToDomainModel()` recursively converts the entity graph to sealed `Rule` instances, preserving all properties including versioning, timestamps, metadata, and child rules. Once converted, the domain model has full immutability and compilation safety.
