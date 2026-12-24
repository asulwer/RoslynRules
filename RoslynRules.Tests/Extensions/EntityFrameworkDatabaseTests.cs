using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RoslynRules.EntityFrameworkCore;
using RoslynRules.EntityFrameworkCore.Entities;
using RoslynRules.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using Workflow = global::RoslynRules.Models.Workflow;

namespace RoslynRules.Tests.Extensions
{
    /// <summary>
    /// Uses a real relational database. The in-memory provider checks no keys and keeps no table definitions.
    /// </summary>
    public sealed class EntityFrameworkDatabaseTests : IDisposable
    {
        private sealed class RulesContext(DbContextOptions<RulesContext> options) : DbContext(options)
        {
            public DbSet<WorkflowEntity> Workflows => Set<WorkflowEntity>();
            public DbSet<RuleEntity> Rules => Set<RuleEntity>();
            protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ConfigureRoslynRules();
        }

        private readonly SqliteConnection _connection = new("Data Source=:memory:");

        public EntityFrameworkDatabaseTests()
        {
            _connection.Open();
            using var db = Open();
            db.Database.EnsureCreated();
        }

        public void Dispose() => _connection.Dispose();

        private RulesContext Open() => new(new DbContextOptionsBuilder<RulesContext>().UseSqlite(_connection).Options);

        private static Workflow Sample()
        {
            var first = new Rule { Description = "first", Expression = "x > 1", Timeout = TimeSpan.FromHours(30), CacheDuration = TimeSpan.FromDays(3), Version = new RuleVersion(2, 1, 0) };
            return new Workflow
            {
                Description = "Sample", IsActive = false, ModifiedBy = "me",
                Rules =
                {
                    first,
                    new Rule
                    {
                        Description = "second", Expression = "x > 2", Priority = 7, DependsOnRuleId = first.Id,
                        ChildRules =
                        {
                            new Rule { Description = "z", Expression = "x > 3", ChildRules = { new Rule { Description = "deep", Action = "x.ToString()" } } },
                            new Rule { Description = "a", Expression = "x > 4", IsActive = false },
                            new Rule { Description = "m", Expression = "x > 5" }
                        }
                    },
                    new Rule { Description = "third", Expression = "x > 6", DescriptionKey = "key" }
                }
            };
        }

        private void Save(Workflow workflow)
        {
            using var db = Open();
            db.Workflows.Add(WorkflowEntity.FromDomainModel(workflow));
            db.SaveChanges();
        }

        private async Task Update(Workflow workflow)
        {
            await using var db = Open();
            await db.AddOrUpdateWorkflowAsync(workflow, TestContext.Current.CancellationToken);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        private Workflow Load()
        {
            using var db = Open();
            // The worst order the database could choose.
            return db.Workflows.Include(w => w.Rules.OrderByDescending(r => r.Position)).Single().ToDomainModel();
        }

        private static void ShouldBeSame(Workflow actual, Workflow expected)
        {
            static string[] Describe(IEnumerable<Rule> rules, string indent = "") => rules.SelectMany(r => new[]
            {
                $"{indent}{r.Id} {r.Description} {r.DescriptionKey} {r.Expression} {r.Action} {r.IsActive} {r.Priority} {r.Timeout} {r.CacheDuration} {r.DependsOnRuleId} {r.Version} {r.CreatedAt.Ticks} {r.ModifiedAt.Ticks} {r.ModifiedBy}"
            }.Concat(Describe(r.ChildRules, indent + "  "))).ToArray();

            Describe(actual.Rules).Should().Equal(Describe(expected.Rules));
            (actual.Id, actual.Description, actual.IsActive, actual.ModifiedBy, actual.Version).Should()
                .Be((expected.Id, expected.Description, expected.IsActive, expected.ModifiedBy, expected.Version));
        }

        [Fact]
        public void SavedWorkflow_IsLoadedTheSame_IncludingTheOrder()
        {
            var workflow = Sample();
            Save(workflow);

            ShouldBeSame(Load(), workflow);
        }

        [Fact]
        public async Task EditedWorkflow_IsSaved()
        {
            Save(Sample());
            var workflow = Load();
            var (first, second) = (workflow.Rules[0], workflow.Rules[1]);

            first.Expression = "x > 100";
            workflow.Rules.Remove(workflow.Rules[2]);                                       // removed
            workflow.Rules.Insert(0, new Rule { Description = "new", Expression = "true" }); // added
            var z = second.ChildRules[0];
            second.ChildRules.Remove(z);                                                    // moved to another parent
            first.ChildRules.Add(z);
            second.ChildRules.Add(new Rule { Description = "new child", Expression = "true" });
            workflow.Description = "Edited";
            await Update(workflow);

            ShouldBeSame(Load(), workflow);
            using var db = Open();
            db.Rules.Count().Should().Be(8, "removed rules should be deleted from the database");
        }

        [Fact]
        public async Task RemovedRule_IsDeletedWithItsChildRules()
        {
            Save(Sample());
            var workflow = Load();
            workflow.Rules[0].DependsOnRuleId = null;
            workflow.Rules.Remove(workflow.Rules[1]);
            await Update(workflow);

            ShouldBeSame(Load(), workflow);
            using var db = Open();
            db.Rules.Count().Should().Be(2);
        }

        [Fact]
        public void RuleAddedToALoadedWorkflow_IsSaved()
        {
            Save(Sample());
            using (var db = Open())
            {
                db.Workflows.Include(w => w.Rules).Single().Rules.Add(new RuleEntity { Description = "by hand", Expression = "true", Position = 9 });
                db.SaveChanges();
            }

            Load().Rules.Last().Description.Should().Be("by hand");
        }

        [Fact]
        public void DeletedWorkflow_TakesAllItsRulesWithIt()
        {
            Save(Sample());
            using var db = Open();
            db.Workflows.Remove(db.Workflows.Single()); // rules are not loaded
            db.SaveChanges();

            db.Rules.Should().BeEmpty();
        }

        [Fact]
        public async Task NewWorkflow_IsAdded_NextToOthers()
        {
            Save(Sample());
            var workflow = Sample();
            await Update(workflow);

            using var db = Open();
            db.Workflows.Count().Should().Be(2);
            db.Rules.Count(r => r.WorkflowId == workflow.Id).Should().Be(7);
        }

        [Fact]
        public async Task WorkflowStoredTwiceBeforeSaving_KeepsTheLastVersion()
        {
            var workflow = Sample();
            await using (var db = Open())
            {
                await db.AddOrUpdateWorkflowAsync(workflow, TestContext.Current.CancellationToken);
                workflow.Rules.Remove(workflow.Rules[1]);
                workflow.Rules.Add(new Rule { Description = "action", Expression = null!, Action = "x.ToString()" });
                await db.AddOrUpdateWorkflowAsync(workflow, TestContext.Current.CancellationToken);
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            Load().Rules.Select(r => r.Description).Should().Equal("first", "third", "action");
            using var check = Open();
            check.Rules.Count().Should().Be(3);
        }

        [Fact]
        public async Task StoredWorkflowChangedTwiceBeforeSaving_KeepsTheLastVersion()
        {
            Save(Sample());
            var workflow = Load();
            await using (var db = Open())
            {
                workflow.Rules.Add(new Rule { Description = "temporary", Expression = "true", ChildRules = { new Rule { Description = "child", Expression = "true" } } });
                workflow.Rules[1].ChildRules.Add(new Rule { Description = "temporary child", Expression = "true" });
                await db.AddOrUpdateWorkflowAsync(workflow, TestContext.Current.CancellationToken);
                workflow.Rules.Remove(workflow.Rules[3]);
                workflow.Rules.Remove(workflow.Rules[1]);
                await db.AddOrUpdateWorkflowAsync(workflow, TestContext.Current.CancellationToken);
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            ShouldBeSame(Load(), workflow);
            using var check = Open();
            check.Rules.Count().Should().Be(2);
        }

        [Fact]
        public async Task ChildRulesThatOnlyKnowTheirParent_AreUpdatedToo()
        {
            var workflow = Sample();
            Save(workflow);
            using (var db = Open())
                await db.Rules.Where(r => r.ParentRuleId != null).ExecuteUpdateAsync(r => r.SetProperty(x => x.WorkflowId, (Guid?)null), TestContext.Current.CancellationToken);

            workflow.Rules[1].ChildRules.Remove(workflow.Rules[1].ChildRules[0]);
            await Update(workflow);

            ShouldBeSame(Load(), workflow);
            using var check = Open();
            check.Rules.Count().Should().Be(5);
        }

        [Fact]
        public void NewEntity_HasTheSameDefaultsAsANewRule()
        {
            var (entity, rule) = (new RuleEntity().ToDomainModel(), new Rule());

            (entity.Priority, entity.IsActive, entity.Version, entity.Timeout, entity.CacheDuration).Should()
                .Be((rule.Priority, rule.IsActive, rule.Version, rule.Timeout, rule.CacheDuration));
        }

        [Fact]
        public void SqlServer_GetsTablesItAccepts()
        {
            using var db = new RulesContext(new DbContextOptionsBuilder<RulesContext>().UseSqlServer("Server=unused").Options);
            var script = db.Database.GenerateCreateScript();

            script.Should().MatchRegex(@"FOREIGN KEY \(\[ParentRuleId\]\) REFERENCES \[Rules\] \(\[Id\]\)(?! ON DELETE CASCADE)", "a second cascade is refused");
            script.Should().MatchRegex(@"FOREIGN KEY \(\[WorkflowId\]\) [^\n]* ON DELETE CASCADE");
            script.Should().Contain("[Timeout] bigint").And.Contain("[CacheDuration] bigint");
        }

        [Fact]
        public void OtherDatabases_KeepTheirTables()
        {
            using var db = Open();
            var script = db.Database.GenerateCreateScript();

            script.Split("ON DELETE CASCADE").Should().HaveCount(3);
            script.Should().Contain("\"Timeout\" TEXT").And.Contain("\"Position\" INTEGER NOT NULL");
        }
    }
}
