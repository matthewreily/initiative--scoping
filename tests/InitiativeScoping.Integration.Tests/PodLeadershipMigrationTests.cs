using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Infrastructure.Persistence;
using InitiativeScoping.Infrastructure.Persistence.Migrations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit.Abstractions;

namespace InitiativeScoping.Integration.Tests;

public class PodLeadershipMigrationTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Migration_preserves_existing_pods_and_dependents_and_sets_deleted_leaders_to_null()
    {
        var admin = Environment.GetEnvironmentVariable("POD_LEADERS_POSTGRES");
        var database = admin is null ? null : "pod_leaders_" + Guid.NewGuid().ToString("N");
        if (database is not null) await Execute(admin!, $"CREATE DATABASE \"{database}\"");
        await using var sqlite = new SqliteConnection("Data Source=:memory:");
        try
        {
            var builder = new DbContextOptionsBuilder<AppDbContext>();
            if (database is null)
            {
                await sqlite.OpenAsync();
                builder.UseSqlite(sqlite);
            }
            else builder.UseNpgsql(new NpgsqlConnectionStringBuilder(admin) { Database = database }.ConnectionString);
            var options = builder.Options;
            await using var db = new AppDbContext(options);
            var migrations = db.Database.GetMigrations().ToArray();
            var previous = migrations[^2];
            Assert.EndsWith("_PodLeadership", migrations[^1]);
            if (database is not null) await db.GetService<IMigrator>().MigrateAsync(previous);

            int podId, leaderId;
            await using (var legacy = new PreviousPodContext(options))
            {
                if (database is null) await legacy.Database.EnsureCreatedAsync();
                var bu = new BusinessUnit { Name = "Migration BU" };
                var leader = new Person
                {
                    DisplayName = "Migration leader", Location = "Onshore", BusinessUnit = bu,
                    ResourceType = new() { Name = "Migration engineer", Discipline = new() { Name = "Migration discipline" } },
                    Seniority = new() { Name = "Migration seniority" }, ResourcingClass = new() { Name = "Migration class" }
                };
                var pod = new Pod { Name = "Existing migration pod", BusinessUnit = bu, Applications = [new() { SoftwareApplication = new() { Name = "Migration app" } }] };
                legacy.People.Add(leader);
                legacy.Pods.Add(pod);
                await legacy.SaveChangesAsync();
                podId = pod.Id;
                leaderId = leader.Id;
            }
            if (database is null)
            {
                // SQLite uses EnsureCreated, not the PostgreSQL migration history. Apply the new
                // migration's operations to that previous schema with SQLite's SQL generator.
                var commands = db.GetService<IMigrationsSqlGenerator>().Generate(new PodLeadership().UpOperations, db.GetService<IDesignTimeModel>().Model);
                foreach (var command in commands) await db.Database.ExecuteSqlRawAsync(command.CommandText);
            }
            else
            {
                await db.Database.MigrateAsync();
                Assert.Contains(migrations[^1], await db.Database.GetAppliedMigrationsAsync());
            }
            var upgraded = await db.Pods.Include(p => p.Applications).SingleAsync(p => p.Id == podId);
            Assert.Equal("Existing migration pod", upgraded.Name);
            Assert.Single(upgraded.Applications);
            Assert.All(new[] { upgraded.ScrumMasterId, upgraded.ProductManagerId, upgraded.EngineeringLeaderId }, id => Assert.Null(id));
            upgraded.ScrumMasterId = upgraded.ProductManagerId = upgraded.EngineeringLeaderId = leaderId;
            await db.SaveChangesAsync();
            await db.People.Where(p => p.Id == leaderId).ExecuteDeleteAsync();
            await db.Entry(upgraded).ReloadAsync();
            Assert.All(new[] { upgraded.ScrumMasterId, upgraded.ProductManagerId, upgraded.EngineeringLeaderId }, id => Assert.Null(id));
            Assert.Single(await db.PodApplications.Where(a => a.PodId == podId).ToListAsync());
            foreach (var field in new[] { nameof(Pod.ScrumMasterId), nameof(Pod.ProductManagerId), nameof(Pod.EngineeringLeaderId) })
            {
                db.Entry(upgraded).Property(field).CurrentValue = int.MaxValue;
                await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                db.Entry(upgraded).Property(field).CurrentValue = null;
                db.Entry(upgraded).State = EntityState.Unchanged;
            }
            output.WriteLine($"{db.Database.ProviderName}: {migrations[^1]} upgraded existing data; dependents preserved; all three FKs enforce SET NULL and reject missing people.");
        }
        finally
        {
            if (database is not null) await Execute(admin!, $"DROP DATABASE \"{database}\" WITH (FORCE)");
        }
    }

    private static async Task Execute(string connection, string sql)
    {
        await using var pg = new NpgsqlConnection(connection);
        await pg.OpenAsync();
        await using var command = new NpgsqlCommand(sql, pg);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class PreviousPodContext(DbContextOptions<AppDbContext> options) : AppDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);
            builder.Entity<Pod>().Ignore(p => p.ScrumMaster).Ignore(p => p.ProductManager).Ignore(p => p.EngineeringLeader)
                .Ignore(p => p.ScrumMasterId).Ignore(p => p.ProductManagerId).Ignore(p => p.EngineeringLeaderId);
        }
    }
}
