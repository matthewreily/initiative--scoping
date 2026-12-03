using System.Net;
using System.Text.RegularExpressions;
using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Infrastructure.Persistence;
using InitiativeScoping.Web.Areas.Admin.Controllers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InitiativeScoping.Integration.Tests;

public class PeopleCoverageTests(WebAppFactory factory) : IClassFixture<WebAppFactory>
{
    [Theory]
    [InlineData(true, "all")]
    [InlineData(true, "none")]
    [InlineData(true, "under")]
    [InlineData(true, "over")]
    [InlineData(false, "all")]
    [InlineData(false, "none")]
    [InlineData(false, "under")]
    [InlineData(false, "over")]
    public void Coverage_query_translates_totals_filters_and_paging_for_both_providers(bool postgres, string coverage)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        if (postgres) options.UseNpgsql("Host=localhost;Database=translation");
        else options.UseSqlite("Data Source=:memory:");
        using var db = new AppDbContext(options.Options);
        var query = PeopleCoverageQuery.Apply(db, db.People.Where(p => p.DisplayName.Contains("Coverage")), coverage);
        var sql = query.OrderBy(p => p.Person.DisplayName).Skip(25).Take(25).ToQueryString();
        Assert.Contains("sum(", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("IsActive", sql);
        Assert.Contains("LIMIT", sql);
        if (coverage != "all") Assert.Contains(coverage == "none" ? " = " : coverage == "under" ? " < " : " > ", sql);
        if (postgres)
        {
            Assert.DoesNotContain("round(", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("double precision", sql, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("all", 63)]
    [InlineData("none", 3)]
    [InlineData("under", 7)]
    [InlineData("over", 16)]
    [InlineData("invalid", 63)]
    public async Task Filters_use_active_pod_totals_and_show_matching_counts(string filter, int expectedMask)
    {
        var client = factory.CreateClient();
        await client.GetAsync("/");
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var template = await db.People.FirstAsync();
        var key = "Coverage " + Guid.NewGuid().ToString("N");
        var people = Enumerable.Range(0, 6).Select(i => Copy(template, $"{key} {i}")).ToArray();
        db.People.AddRange(people);
        db.Pods.AddRange(
            Pod(template, people[1], false, 100),
            Pod(template, people[2], true, 37.5m), Pod(template, people[2], false, 100),
            Pod(template, people[3], true, 50), Pod(template, people[3], true, 50),
            Pod(template, people[4], true, 60), Pod(template, people[4], true, 50),
            Pod(template, people[5], true, 33.33m), Pod(template, people[5], true, 33.33m), Pod(template, people[5], true, 33.34m));
        await db.SaveChangesAsync();
        var html = await client.GetStringAsync($"/Admin/People?search={Uri.EscapeDataString(key.ToUpperInvariant())}&podCoverage={filter}");
        var rows = Regex.Matches(html, "<tr>.*?</tr>", RegexOptions.Singleline).Select(x => WebUtility.HtmlDecode(x.Value)).ToList();
        var expectedCount = 0;
        for (var i = 0; i < people.Length; i++)
        {
            var row = rows.SingleOrDefault(x => x.Contains(people[i].DisplayName, StringComparison.Ordinal));
            if ((expectedMask & (1 << i)) != 0)
            {
                expectedCount++;
                Assert.NotNull(row);
                Assert.Contains(i switch { 0 or 1 => "No pods", 2 => "Under 100%", 4 => "Over 100%", _ => "100%" }, row);
                Assert.Contains(i switch { 0 or 1 => "0%", 2 => "37.5%", 4 => "110%", _ => "100%" }, row);
            }
            else Assert.Null(row);
        }
        Assert.Contains($">{expectedCount} matching people. Pod % counts active pods only.</p>", html);
        var selected = filter == "invalid" ? "all" : filter;
        Assert.Matches($"<option[^>]*value=\"{selected}\"[^>]*selected", html);
    }

    [Fact]
    public async Task Coverage_filter_combines_with_external_id_search_and_survives_paging_and_size_links()
    {
        var client = factory.CreateClient();
        await client.GetAsync("/");
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var template = await db.People.FirstAsync();
        var key = Guid.NewGuid().ToString("N");
        var people = Enumerable.Range(0, 32).Select(i => Copy(template, $"Paging {key} {i:00}")).ToArray();
        foreach (var person in people) person.ExternalIds = "EXT-" + key;
        db.People.AddRange(people);
        db.Pods.AddRange(Pod(template, people[30], true, 100), Pod(template, people[31], true, 100));
        await db.SaveChangesAsync();
        var url = $"/Admin/People?search=ext-{key}&podCoverage=under&size=25";
        var first = WebUtility.HtmlDecode(await client.GetStringAsync(url));
        Assert.Contains("30 matching people", first);
        Assert.Contains(people[0].DisplayName, first);
        Assert.DoesNotContain(people[25].DisplayName, first);
        var next = Regex.Match(first, "href=\"([^\"]+)\" aria-label=\"Next page\"").Groups[1].Value;
        Assert.Contains("podCoverage=under", next);
        Assert.Contains("search=ext-" + key, next);
        Assert.Contains("size=25", next);
        var second = await client.GetStringAsync(next);
        Assert.Contains(people[25].DisplayName, second);
        Assert.DoesNotContain(people[24].DisplayName, second);
        Assert.DoesNotContain(people[30].DisplayName, second);
        var larger = Regex.Match(first, "href=\"([^\"]*size=50)\"").Groups[1].Value;
        Assert.Contains("podCoverage=under", larger);
        var all = await client.GetStringAsync(larger);
        Assert.Contains(people[0].DisplayName, all);
        Assert.Contains(people[29].DisplayName, all);
        Assert.DoesNotContain(people[30].DisplayName, all);
        Assert.Contains(people[25].DisplayName, await client.GetStringAsync(url + "&page=999"));
    }

    [Fact]
    public async Task Empty_coverage_search_shows_zero_matches()
    {
        var html = await factory.CreateClient().GetStringAsync($"/Admin/People?search={Guid.NewGuid():N}&podCoverage=none");
        Assert.Contains("0 matching people", html);
        Assert.Contains("No people match the selected filters.", html);
    }

    private static Person Copy(Person p, string name) => new()
    {
        DisplayName = name, ResourceTypeId = p.ResourceTypeId, BusinessUnitId = p.BusinessUnitId,
        SeniorityId = p.SeniorityId, ResourcingClassId = p.ResourcingClassId, VendorId = p.VendorId, Location = p.Location
    };

    private static Pod Pod(Person template, Person person, bool active, decimal percent) => new()
    {
        Name = "Coverage pod " + Guid.NewGuid().ToString("N"), BusinessUnitId = template.BusinessUnitId, IsActive = active,
        Members = [new() { Person = person, MembershipPercent = percent }]
    };
}
