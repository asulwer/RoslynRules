using Microsoft.EntityFrameworkCore;
using RoslynRules.EntityFrameworkCore.Entities;

namespace RoslynRules.EntityFrameworkCore;

/// <summary>
/// Sets up the tables for workflows and rules, and stores workflows in them.
/// </summary>
public static class DbContextExtensions
{
    /// <summary>
    /// Configures EF Core entity mapping for RoslynRules entities.
    /// Call this in your DbContext.OnModelCreating.
    /// </summary>
    public static void ConfigureRoslynRules(this ModelBuilder modelBuilder)
    {
        // Set by the SQL Server provider before OnModelCreating runs. Asking for it needs no reference to the provider.
        var isSqlServer = modelBuilder.Model.FindAnnotation("SqlServer:ValueGenerationStrategy") is not null;

        modelBuilder.Entity<WorkflowEntity>(w =>
        {
            w.HasKey(x => x.Id);
            w.Property(x => x.Id).ValueGeneratedNever();
            w.HasMany(x => x.Rules)
             .WithOne(r => r.Workflow)
             .HasForeignKey(r => r.WorkflowId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RuleEntity>(r =>
        {
            r.HasKey(x => x.Id);

            // Entities create their own id. Otherwise EF takes a rule that was added to a loaded workflow for one
            // that is already in the database, and saving fails.
            r.Property(x => x.Id).ValueGeneratedNever();
            r.HasMany(x => x.ChildRules)
             .WithOne(c => c.ParentRule)
             .HasForeignKey(c => c.ParentRuleId)

             // SQL Server refuses a table that can be reached by two cascades, so there EF deletes the child rules.
             .OnDelete(isSqlServer ? DeleteBehavior.ClientCascade : DeleteBehavior.Cascade);

            if (isSqlServer)
            {
                // Its type for a TimeSpan ends at 24 hours.
                r.Property(x => x.Timeout).HasConversion<long?>();
                r.Property(x => x.CacheDuration).HasConversion<long?>();
            }
        });
    }

    /// <summary>
    /// Stores a workflow with all its rules: adds it, or changes the stored one to match. Rules that the workflow
    /// no longer has are deleted. Call SaveChanges afterwards. The id of a rule must be unique in the whole table,
    /// so give the rules of a copied workflow new ids.
    /// </summary>
    /// <returns>The entity of the workflow, tracked by the context.</returns>
    public static async Task<WorkflowEntity> AddOrUpdateWorkflowAsync(
        this DbContext context, Models.Workflow workflow, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(workflow);

        // Added before, but not saved yet.
        var added = context.Set<WorkflowEntity>().Local.FirstOrDefault(w => w.Id == workflow.Id && context.Entry(w).State == EntityState.Added);
        if (added is not null)
        {
            Remove(added.UpdateFrom(workflow));
            return added;
        }

        var entity = await context.Set<WorkflowEntity>().Include(w => w.Rules)
            .AsTracking().FirstOrDefaultAsync(w => w.Id == workflow.Id, cancellationToken).ConfigureAwait(false);
        if (entity is null)
            return context.Add(WorkflowEntity.FromDomainModel(workflow)).Entity;

        // Child rules saved by hand may only know their parent. Tracking connects them to it.
        var parents = entity.Rules.Select(r => r.Id).ToList();
        var known = parents.ToHashSet();
        while (parents.Count > 0)
        {
            var children = await context.Set<RuleEntity>().AsTracking()
                .Where(r => r.ParentRuleId != null && parents.Contains(r.ParentRuleId.Value))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            parents = children.Select(r => r.Id).Where(known.Add).ToList();
        }

        Remove(entity.UpdateFrom(workflow));
        return entity;

        void Remove(List<RuleEntity> rules)
        {
            foreach (var entry in rules.Select(r => context.Entry(r)))
            {
                // Removing a parent also takes care of its child rules. Those that were never saved are then no
                // longer tracked, and removing them again would try to delete a row that does not exist.
                if (entry.State == EntityState.Added)
                    entry.State = EntityState.Detached;
                else if (entry.State != EntityState.Detached)
                    entry.State = EntityState.Deleted;
            }
        }
    }
}
