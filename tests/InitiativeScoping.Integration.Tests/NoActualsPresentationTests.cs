using System.Net;
using System.Text.RegularExpressions;
using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Domain.Enums;
using InitiativeScoping.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InitiativeScoping.Integration.Tests;

public class NoActualsPresentationTests
{
    [Theory]
    [InlineData("none", false)]
    [InlineData("import-zero", true)]
    [InlineData("adjustment-zero", true)]
    [InlineData("adjustment", true)]
    [InlineData("offsetting", true)]
    public async Task Missing_data_is_neutral_but_recorded_zero_and_adjustments_are_data(string kind, bool recorded)
    {
        await using var f = new WebAppFactory();
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var bu = await db.BusinessUnits.FirstAsync();
        var initiative = new Initiative { Name = "Actuals coverage", BusinessUnitId = bu.Id, CreatedBy = "dev-user", TargetStart = new DateOnly(2020, 1, 1), Status = InitiativeStatus.Active };
        db.Initiatives.Add(initiative);
        await db.SaveChangesAsync();
        db.ForecastBaselines.Add(new ForecastBaseline { InitiativeId = initiative.Id, IsCurrent = true, Version = 1, SnapshotBy = "dev-user", TotalCost = 1000, TotalHours = 10 });
        if (kind == "import-zero")
        {
            var person = await db.People.FirstAsync();
            db.ActualsImports.Add(new ActualsImport { Source = "Csv", StartedBy = "dev-user", Status = "Completed", Entries = [new() { InitiativeId = initiative.Id, PersonId = person.Id, ExternalProjectId = "project", SourceReference = "zero", WorkDate = new DateOnly(2020, 1, 1), SourcedCost = 0, Hours = 0 }] });
        }
        else if (kind != "none")
        {
            db.ActualAdjustments.Add(new ActualAdjustment { InitiativeId = initiative.Id, CreatedBy = "dev-user", Reason = "Recorded", Cost = kind is "adjustment" or "offsetting" ? 100 : 0 });
            if (kind == "offsetting") db.ActualAdjustments.Add(new ActualAdjustment { InitiativeId = initiative.Id, CreatedBy = "dev-user", Reason = "Offset", Cost = -100 });
        }
        await db.SaveChangesAsync();
        var client = f.CreateClient();
        var actuals = WebUtility.HtmlDecode(await client.GetStringAsync($"/Initiatives/{initiative.Id}/Actuals"));
        Assert.Equal(!recorded, actuals.Contains("No actuals recorded", StringComparison.Ordinal));
        Assert.Equal(recorded, actuals.Contains("Projected variance", StringComparison.Ordinal));
        Assert.Equal(recorded, actuals.Contains("Cost variance", StringComparison.Ordinal));
        var portfolio = WebUtility.HtmlDecode(await client.GetStringAsync("/Portfolio"));
        var row = Regex.Match(portfolio, "<tr[^>]*>\\s*<td><a class=\"initiative-name\"[\\s\\S]*?</tr>").Value;
        Assert.Contains(initiative.Name, row);
        Assert.Equal(!recorded, row.Contains("No actuals recorded", StringComparison.Ordinal));
        if (!recorded)
        {
            Assert.DoesNotContain("text-success", row);
            Assert.DoesNotContain("-100.0%", portfolio);
            Assert.Contains("0 of 1 initiatives with actuals", portfolio);
        }
        else Assert.Contains(kind == "adjustment" ? "-90.0%" : "-100.0%", row);
    }
}
