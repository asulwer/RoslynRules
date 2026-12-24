using System.ComponentModel.DataAnnotations;

namespace RoslynRules.EntityFrameworkCore.Entities;

/// <summary>
/// EF Core entity for Workflow. NOT sealed — supports lazy loading proxies.
/// Maps to the same database schema as the domain Workflow model.
/// Use WorkflowEntity.ToDomainModel() to get the immutable Workflow with sealed Rules.
/// </summary>
public class WorkflowEntity
{
    [Key] public Guid Id { get; set; } = Guid.NewGuid();
    public string Description { get; set; } = string.Empty;
    public string? ModifiedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ModifiedAt { get; set; } = DateTime.UtcNow;
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Semantic version of this workflow (e.g. "1.2.3").
    /// </summary>
    public string Version { get; set; } = "1.0.0";

    // Navigation property — virtual for lazy loading
    public virtual ICollection<RuleEntity> Rules { get; set; } = new List<RuleEntity>();

    /// <summary>
    /// Converts this EF entity to the domain model with sealed Rules.
    /// </summary>
    public Models.Workflow ToDomainModel()
    {
        var workflow = new Models.Workflow
        {
            Id = Id,
            Description = Description,
            IsActive = IsActive,
            ModifiedBy = ModifiedBy,
            CreatedAt = CreatedAt,
            ModifiedAt = ModifiedAt,
            Version = Models.RuleVersion.Parse(Version)
        };

        foreach (var ruleEntity in Rules.Where(r => r.ParentRuleId == null).OrderBy(r => r.Position))
        {
            workflow.Rules.Add(ruleEntity.ToDomainModel());
        }

        return workflow;
    }

    /// <summary>
    /// Creates entities for a new workflow and all its rules. For one that can already be in the database, use
    /// <see cref="DbContextExtensions.AddOrUpdateWorkflowAsync"/>.
    /// </summary>
    public static WorkflowEntity FromDomainModel(Models.Workflow workflow)
    {
        ArgumentNullException.ThrowIfNull(workflow);

        var entity = new WorkflowEntity { Id = workflow.Id };
        entity.UpdateFrom(workflow);
        return entity;
    }

    /// <summary>
    /// Makes this entity the same as the workflow. All its rules must be loaded.
    /// </summary>
    /// <returns>The rules that the workflow no longer has. They still have to be deleted.</returns>
    internal List<RuleEntity> UpdateFrom(Models.Workflow workflow)
    {
        Description = workflow.Description;
        IsActive = workflow.IsActive;
        ModifiedBy = workflow.ModifiedBy;
        CreatedAt = workflow.CreatedAt;
        ModifiedAt = workflow.ModifiedAt;
        Version = workflow.Version.ToString();

        // Child rules can be in both collections.
        var existing = new Dictionary<Guid, RuleEntity>();
        void Collect(IEnumerable<RuleEntity> rules)
        {
            foreach (var rule in rules)
            {
                if (existing.TryAdd(rule.Id, rule))
                    Collect(rule.ChildRules);
            }
        }
        Collect(Rules);

        var all = new List<RuleEntity>();
        List<RuleEntity> Update(IEnumerable<Models.Rule> rules, RuleEntity? parent)
        {
            var level = new List<RuleEntity>();
            foreach (var rule in rules)
            {
                if (!existing.TryGetValue(rule.Id, out var entity))
                    entity = new RuleEntity { Id = rule.Id };

                entity.CopyFrom(rule, position: level.Count);
                entity.ParentRule = parent;
                entity.ParentRuleId = parent?.Id;

                // Child rules belong to the workflow as well. That way they are loaded and deleted with it.
                entity.Workflow = this;
                entity.WorkflowId = Id;

                level.Add(entity);
                all.Add(entity);
                Replace(entity.ChildRules, Update(rule.ChildRules, entity));
            }
            return level;
        }
        Update(workflow.Rules, parent: null);
        Replace(Rules, all);
        return existing.Values.Except(all).ToList();

        // Changes only what is different, because Entity Framework may be tracking the collection.
        static void Replace(ICollection<RuleEntity> current, List<RuleEntity> wanted)
        {
            foreach (var rule in current.Except(wanted).ToList())
                current.Remove(rule);
            foreach (var rule in wanted.Except(current).ToList())
                current.Add(rule);
        }
    }
}
