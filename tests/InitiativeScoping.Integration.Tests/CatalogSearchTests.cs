using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace InitiativeScoping.Integration.Tests;

public class CatalogSearchTests
{
    [Theory]
    [InlineData("Platforms")]
    [InlineData("Applications")]
    [InlineData("Pods")]
    public async Task Catalog_search_is_culture_aware_paged_and_preserves_filters(string catalog)
    {
        var admin = Environment.GetEnvironmentVariable("CATALOG_SEARCH_POSTGRES");
        var database = admin is null ? null : "catalog_search_" + Guid.NewGuid().ToString("N");
        if (database is not null) await Execute(admin!, $"CREATE DATABASE \"{database}\"");
        try
        {
            var connection = database is null ? null : new NpgsqlConnectionStringBuilder(admin) { Database = database }.ConnectionString;
            await using var f = new SearchFactory(connection);
            var client = f.CreateClient();
            using var scope = f.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(connection is null ? "Microsoft.EntityFrameworkCore.Sqlite" : "Npgsql.EntityFrameworkCore.PostgreSQL", db.Database.ProviderName);
            if (connection is not null) Assert.NotEmpty(await db.Database.GetAppliedMigrationsAsync());
            var tag = Guid.NewGuid().ToString("N");
            var bu = await db.BusinessUnits.FirstAsync();
            void Add(string name, bool active)
            {
                if (catalog == "Platforms") db.Platforms.Add(new Platform { Name = name, IsActive = active });
                else if (catalog == "Applications") db.Applications.Add(new SoftwareApplication { Name = name, IsActive = active });
                else db.Pods.Add(new Pod { Name = name, IsActive = active, BusinessUnitId = bu.Id });
            }
            for (var n = 0; n < 28; n++) Add($"{tag} value {n:D2}", true);
            Add($"{tag} Café", true);
            Add($"{tag} retired", false);
            await db.SaveChangesAsync();
            var url = $"/Admin/{catalog}?search={tag}";
            var first = await client.GetStringAsync(url);
            Assert.Contains("29 matching values", first);
            Assert.Contains($"{tag} value 00", first);
            Assert.DoesNotContain($"{tag} value 27", first);
            Assert.Contains("aria-current=\"true\"", first);
            Assert.DoesNotContain("aria-pressed", first);
            var last = await client.GetStringAsync(url + "&page=999&size=25");
            Assert.Contains($"{tag} value 27", last);
            Assert.DoesNotContain($"{tag} value 00", last);
            Assert.Contains("state=active", last);
            var inactive = await client.GetStringAsync(url + "&state=inactive&page=-1&size=7");
            Assert.Contains("1 matching value", inactive);
            Assert.Contains($"{tag} retired", inactive);
            Assert.DoesNotContain($"{tag} value 00", inactive);
            var all = await client.GetStringAsync(url + "&state=all&size=50");
            Assert.Contains("30 matching values", all);
            Assert.Contains($"{tag} retired", all);
            var unicode = await client.GetStringAsync($"/Admin/{catalog}?search=" + Uri.EscapeDataString($"  {tag} CAFE\u0301  "));
            Assert.Contains("1 matching value", unicode);
            var empty = await client.GetStringAsync(url + "nothing&state=invalid");
            Assert.Contains("0 matching values", empty);
            Assert.Contains("No values match these filters", empty);
            Console.WriteLine($"CATALOG_SEARCH {db.Database.ProviderName} {catalog}: Unicode, state, paging, empty and invalid inputs verified");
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

    private sealed class SearchFactory(string? connection) : WebAppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            if (connection is null) return;
            builder.UseSetting("Database:Provider", "PostgreSql");
            builder.UseSetting("ConnectionStrings:Default", connection);
        }
    }
}
