using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Domain.Enums;
using InitiativeScoping.Domain.Services;
using InitiativeScoping.Infrastructure.Persistence;
using InitiativeScoping.Web.Areas.Admin.Controllers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace InitiativeScoping.Integration.Tests;

public class CatalogMergeTests
{
    [Theory]
    [InlineData("BUILD", "build", true)]
    [InlineData("\u00C9quipe", "\u00E9quipe", true)]
    [InlineData("\u00E9", "e\u0301", false)]
    public async Task Template_collapses_use_ApplySize_ordinal_case_insensitive_phase_names(string sourcePhase, string targetPhase, bool collapse)
    {
        await using var h = await Harness.Create();
        var g = await Graph.Create(h.Db);
        g.SourceLine.PhaseName = sourcePhase;
        var targetLine = g.Template.Lines.Single(x => x.Id != g.SourceLine.Id);
        targetLine.PhaseName = targetPhase;
        await h.Db.SaveChangesAsync();
        var preview = await h.Preview("Seniorities", g.Source.Id, g.Target.Id);
        if (collapse) Assert.Contains("Duplicate rows collapsed", preview);
        else Assert.DoesNotContain("Duplicate rows collapsed", preview);
        Assert.Equal(HttpStatusCode.Redirect, (await h.Confirm(preview)).StatusCode);
        h.Refresh();
        var lines = await h.Db.AllocationTemplateLines.Where(x => x.AllocationTemplateId == g.Template.Id).ToListAsync();
        Assert.Equal(collapse ? 1 : 2, lines.Count);
        Assert.Equal(collapse ? 1 : 2, SizingApplier.PhaseNames(lines).Count);
        var kept = lines.Single(x => x.Id == targetLine.Id);
        Assert.Equal(73m, kept.Percent);
        Assert.Equal(targetPhase, kept.PhaseName);
    }

    [Theory]
    [InlineData("onshore", "Onshore")]
    [InlineData("most-used", "Zulu")]
    [InlineData("tie", "Alpha")]
    [InlineData("empty", "")]
    [InlineData("retired", "")]
    public async Task Apply_size_default_uses_live_rate_locations_with_deterministic_fallback(string scenario, string expected)
    {
        await using var h = await Harness.Create();
        var g = await SizingGraph(h);
        g.SourceRate.Location = "Zulu";
        g.TargetRate.Location = scenario == "tie" ? "Alpha" : "Zulu";
        if (scenario is "onshore" or "most-used")
            h.Db.Add(new RateCardEntry { RateCardId = g.Card.Id, ResourceTypeId = g.Person.ResourceTypeId,
                SeniorityId = g.Source.Id, Location = scenario == "onshore" ? "Onshore" : "Alpha",
                ResourcingClassId = g.Person.ResourcingClassId, HourlyRate = 100 });
        if (scenario == "empty") g.Card.Status = RateCardStatus.Draft;
        if (scenario == "retired") { g.Card.Status = RateCardStatus.Retired; g.Card.EffectiveEnd = g.Card.EffectiveStart; }
        await h.Db.SaveChangesAsync();
        var html = await h.Client.GetStringAsync($"/Initiatives/Details/{g.Initiative.Id}");
        Assert.Equal(expected, Inputs(html).Single(x => x.GetValueOrDefault("id") == "location-2")["value"]);
        if (expected.Length == 0)
        {
            var response = await h.Client.PostAsync($"/Initiatives/ApplySize/{g.Initiative.Id}",
                new FormUrlEncodedContent([Hidden(html).First(x => x.Key == "__RequestVerificationToken"), new("SizeKey", g.Template.SizeKey)]));
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            var error = await h.Client.GetStringAsync(response.Headers.Location!);
            Assert.Contains("Location field is required", error);
            Assert.Equal(1, await h.Db.InitiativeAllocations.CountAsync(x => x.InitiativeId == g.Initiative.Id));
        }
    }

    [Fact]
    public async Task Applying_size_after_renaming_Onshore_uses_the_new_priced_location()
    {
        await using var h = await Harness.Create();
        var g = await SizingGraph(h);
        g.SourceRate.Location = g.TargetRate.Location = "Onshore";
        g.Template.Method = SizingMethod.TShirt;
        h.Db.Add(new SizingConversion { Method = g.Template.Method, Key = g.Template.SizeKey, Hours = 100 });
        await h.Db.SaveChangesAsync();
        var target = Unique("Renamed onshore");
        Assert.Equal(HttpStatusCode.Redirect, (await h.Confirm(await h.PreviewLocations(["Onshore"], target))).StatusCode);
        var html = await h.Client.GetStringAsync($"/Initiatives/Details/{g.Initiative.Id}");
        var location = Inputs(html).Single(x => x.GetValueOrDefault("id") == "location-2")["value"];
        Assert.Equal(target, location);
        List<KeyValuePair<string, string>> fields = [Hidden(html).First(x => x.Key == "__RequestVerificationToken"),
            new("Method", ((int)g.Template.Method).ToString()), new("SizeKey", g.Template.SizeKey),
            new("Location", location), new("BusinessUnitId", g.Person.BusinessUnitId.ToString()),
            new("ResourcingClassId", g.Person.ResourcingClassId.ToString()), new("Replace", "true")];
        Assert.Equal(HttpStatusCode.Redirect, (await h.Client.PostAsync($"/Initiatives/ApplySize/{g.Initiative.Id}",
            new FormUrlEncodedContent(fields))).StatusCode);
        h.Refresh();
        var allocations = await h.Db.InitiativeAllocations.Where(x => x.InitiativeId == g.Initiative.Id).ToListAsync();
        Assert.Equal(2, allocations.Count);
        var card = await h.Db.RateCards.Include(x => x.Entries).SingleAsync(x => x.Id == g.Card.Id);
        foreach (var allocation in allocations)
        {
            Assert.Equal(target, allocation.Location);
            Assert.NotNull(RateResolver.Resolve([card], new RateKey(allocation.ResourceTypeId, allocation.SeniorityId,
                allocation.Location, allocation.ResourcingClassId), card.EffectiveStart));
        }
    }

    private static async Task<Graph> SizingGraph(Harness h)
    {
        var g = await Graph.Create(h.Db);
        foreach (var card in await h.Db.RateCards.ToListAsync()) card.Status = RateCardStatus.Draft;
        g.Card.Status = RateCardStatus.Published;
        g.Initiative.TargetStart = DateOnly.FromDateTime(DateTime.Today);
        foreach (var phase in g.Initiative.Phases)
        {
            phase.PlannedStart = g.Initiative.TargetStart;
            phase.PlannedEnd = phase.PlannedStart.AddDays(29);
        }
        await h.Db.SaveChangesAsync();
        return g;
    }

    [Theory]
    [InlineData("\u00E9", "e\u0301", false)]
    [InlineData("\u00E9", "\u00C9", true)]
    [InlineData("Berlin", "berlin", true)]
    public async Task Rate_conflicts_preserve_distinct_SQLite_pricing_locations(string sourceLocation, string targetLocation, bool sameForPricing)
    {
        await using var h = await Harness.Create();
        var g = await Graph.Create(h.Db);
        g.SourceRate.Location = sourceLocation;
        g.TargetRate.Location = targetLocation;
        g.Card.Status = RateCardStatus.Published;
        await h.Db.SaveChangesAsync();
        var collision = h.Db.Database.IsNpgsql() || sameForPricing;
        var preview = await h.Preview("Seniorities", g.Source.Id, g.Target.Id);
        if (collision) Assert.Contains("Rate-card conflicts (1)", preview);
        else Assert.DoesNotContain("Rate-card conflicts (", preview);
        Assert.Equal(HttpStatusCode.Redirect, (await h.Confirm(preview)).StatusCode);
        h.Refresh();
        var card = await h.Db.RateCards.Include(x => x.Entries).SingleAsync(x => x.Id == g.Card.Id);
        Assert.Equal(collision ? 1 : 2, card.Entries.Count);
        var key = new RateKey(g.Person.ResourceTypeId, g.Target.Id, targetLocation, g.Person.ResourcingClassId);
        Assert.Equal(220m, RateResolver.Resolve([card], key, card.EffectiveStart));
        if (!collision)
            Assert.Equal(120m, RateResolver.Resolve([card], key with { Location = sourceLocation }, card.EffectiveStart));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Seniority_merge_keeps_chosen_rate_and_target_template_data_without_rewriting_history(bool keepSource)
    {
        await using var h = await Harness.Create();
        var g = await Graph.Create(h.Db);
        var preview = await h.Preview("Seniorities", g.Source.Id, g.Target.Id);
        Assert.Contains("Rate-card conflicts (1)", preview);
        Assert.Contains("Allocation template lines", preview);
        Assert.Contains("73% retained", preview);
        Assert.Equal(g.TargetRate.Id.ToString(), Inputs(preview).Single(x => x.GetValueOrDefault("type") == "radio" && x.ContainsKey("checked"))["value"]);
        var result = await h.Confirm(preview, keepSource ? g.SourceRate.Id : g.TargetRate.Id);
        Assert.Equal(HttpStatusCode.Redirect, result.StatusCode);
        h.Refresh();
        var rows = await h.Db.RateCardEntries.Where(x => x.RateCardId == g.Card.Id).ToListAsync();
        Assert.Single(rows);
        Assert.Equal(keepSource ? 120m : 220m, rows[0].HourlyRate);
        Assert.Equal(g.Target.Id, rows[0].SeniorityId);
        Assert.Equal(g.Target.Id, (await h.Db.People.FindAsync(g.Person.Id))!.SeniorityId);
        Assert.Equal(g.Target.Id, (await h.Db.InitiativeAllocations.FindAsync(g.Allocation.Id))!.SeniorityId);
        Assert.False((await h.Db.SeniorityLevels.FindAsync(g.Source.Id))!.IsActive);
        Assert.True((await h.Db.SeniorityLevels.FindAsync(g.Target.Id))!.IsActive);
        var template = await h.Db.AllocationTemplateLines.Where(x => x.AllocationTemplateId == g.Template.Id).ToListAsync();
        Assert.Single(template);
        Assert.Equal(73m, template[0].Percent);
        Assert.Equal(g.Target.Id, template[0].SeniorityId);
        Assert.Equal(g.FrozenJson, JsonSerializer.Serialize(await h.Db.ForecastBaselineLines.AsNoTracking().SingleAsync(x => x.Id == g.Frozen.Id)));
        var actual = await h.Db.ActualEntries.FindAsync(g.Actual.Id);
        Assert.Equal(123.45m, actual!.SourcedCost);
        Assert.Equal(99m, actual.CalculatedCost);
        var audit = Assert.Single(await h.Db.AuditEvents.Where(x => x.Entity == "CatalogMerge").ToListAsync());
        Assert.Equal("Merge", audit.Action);
        Assert.Contains("\"SourceIds\":[" + g.Source.Id + "]", audit.DiffJson);
        Assert.Contains("\"Counts\"", audit.DiffJson);
    }

    [Fact]
    public async Task Multiple_sources_form_one_rate_conflict_and_remove_every_loser()
    {
        await using var h = await Harness.Create();
        var g = await Graph.Create(h.Db);
        var extra = new SeniorityLevel { Name = Unique("Third") };
        h.Db.Add(extra);
        await h.Db.SaveChangesAsync();
        h.Db.Add(new RateCardEntry { RateCardId = g.Card.Id, ResourceTypeId = g.Person.ResourceTypeId,
            SeniorityId = extra.Id, Location = g.Person.Location, ResourcingClassId = g.Person.ResourcingClassId, HourlyRate = 320 });
        await h.Db.SaveChangesAsync();
        var preview = await h.Preview("Seniorities", g.Source.Id, g.Target.Id, extra.Id);
        Assert.Equal(3, Inputs(preview).Count(x => x.GetValueOrDefault("type") == "radio"));
        Assert.Equal(HttpStatusCode.Redirect, (await h.Confirm(preview, g.SourceRate.Id)).StatusCode);
        h.Refresh();
        Assert.Single(await h.Db.RateCardEntries.Where(x => x.RateCardId == g.Card.Id).ToListAsync());
        Assert.False((await h.Db.SeniorityLevels.FindAsync(extra.Id))!.IsActive);
    }

    [Fact]
    public async Task Vendor_merge_repoints_roster_allocations_and_rates_but_not_frozen_vendor()
    {
        await using var h = await Harness.Create();
        var g = await Graph.Create(h.Db);
        var source = new Vendor { Name = Unique("Old vendor") };
        var target = new Vendor { Name = Unique("Keep vendor") };
        h.Db.AddRange(source, target);
        await h.Db.SaveChangesAsync();
        g.Person.ResourcingClassId = g.Allocation.ResourcingClassId = g.SourceRate.ResourcingClassId = g.TargetRate.ResourcingClassId = ResourcingClass.VendorId;
        g.Person.VendorId = g.Allocation.VendorId = g.SourceRate.VendorId = source.Id;
        g.TargetRate.VendorId = target.Id;
        g.TargetRate.SeniorityId = g.Source.Id;
        g.Frozen.VendorId = source.Id;
        g.Frozen.VendorName = source.Name;
        var costItem = new CostCatalogItem { Name = Unique("Vendor license"), Vendor = " " + source.Name.ToUpperInvariant() + " ", UnitCost = 77 };
        h.Db.Add(costItem);
        await h.Db.SaveChangesAsync();
        var preview = await h.Preview("Vendors", source.Id, target.Id);
        Assert.Equal(HttpStatusCode.Redirect, (await h.Confirm(preview, g.TargetRate.Id)).StatusCode);
        h.Refresh();
        Assert.Equal(target.Id, (await h.Db.People.FindAsync(g.Person.Id))!.VendorId);
        Assert.Equal(target.Id, (await h.Db.InitiativeAllocations.FindAsync(g.Allocation.Id))!.VendorId);
        Assert.Equal(target.Id, (await h.Db.RateCardEntries.SingleAsync(x => x.RateCardId == g.Card.Id)).VendorId);
        Assert.Equal(source.Id, (await h.Db.ForecastBaselineLines.FindAsync(g.Frozen.Id))!.VendorId);
        Assert.Equal(target.Name, (await h.Db.CostCatalogItems.FindAsync(costItem.Id))!.Vendor);
        Assert.Equal(77m, (await h.Db.CostCatalogItems.FindAsync(costItem.Id))!.UnitCost);
        Assert.False((await h.Db.Vendors.FindAsync(source.Id))!.IsActive);
    }

    [Theory]
    [InlineData("ResourceTypes")]
    [InlineData("ResourcingClasses")]
    [InlineData("Disciplines")]
    public async Task Other_reference_catalogs_repoint_every_live_reference(string catalog)
    {
        await using var h = await Harness.Create();
        var g = await Graph.Create(h.Db);
        object source;
        object target;
        if (catalog == "ResourceTypes")
        {
            var discipline = await h.Db.Disciplines.FirstAsync();
            source = new ResourceType { Name = Unique("Old type"), DisciplineId = discipline.Id };
            target = new ResourceType { Name = Unique("Keep type"), DisciplineId = discipline.Id };
        }
        else if (catalog == "ResourcingClasses")
        {
            source = new ResourcingClass { Name = Unique("Old class") };
            target = await h.Db.ResourcingClasses.FindAsync(ResourcingClass.InternalId) ?? throw new InvalidOperationException();
        }
        else
        {
            source = new Discipline { Name = Unique("Old discipline") };
            target = new Discipline { Name = Unique("Keep discipline") };
        }
        h.Db.UpdateRange(source, target);
        await h.Db.SaveChangesAsync();
        var definition = CatalogMergePlanner.Catalogs[catalog];
        var sourceId = (int)source.GetType().GetProperty("Id")!.GetValue(source)!;
        var targetId = (int)target.GetType().GetProperty("Id")!.GetValue(target)!;
        List<object> records = catalog == "Disciplines"
            ? [await h.Db.ResourceTypes.FindAsync(g.Person.ResourceTypeId) ?? throw new InvalidOperationException()]
            : new object[] { g.Person, g.Allocation, g.SourceRate, g.SourceLine }
                .Where(x => x.GetType().GetProperty(definition.Property) is not null).ToList();
        foreach (var row in records)
            row.GetType().GetProperty(definition.Property)?.SetValue(row, sourceId);
        if (catalog != "Disciplines")
        {
            g.TargetRate.GetType().GetProperty(definition.Property)!.SetValue(g.TargetRate, targetId);
            g.TargetRate.SeniorityId = g.Source.Id;
        }
        await h.Db.SaveChangesAsync();
        var preview = await h.Preview(catalog, sourceId, targetId);
        Assert.Equal(HttpStatusCode.Redirect, (await h.Confirm(preview)).StatusCode);
        h.Refresh();
        foreach (var row in records.Where(x => x is not RateCardEntry))
        {
            var id = row.GetType().GetProperty("Id")!.GetValue(row)!;
            var updated = await h.Db.FindAsync(row.GetType(), id);
            Assert.Equal(targetId, definition.Type == typeof(Discipline)
                ? ((ResourceType)updated!).DisciplineId
                : (int)updated!.GetType().GetProperty(definition.Property)!.GetValue(updated)!);
        }
        var sourceRow = await h.Db.FindAsync(definition.Type, sourceId);
        Assert.False((bool)sourceRow!.GetType().GetProperty("IsActive")!.GetValue(sourceRow)!);
    }

    [Fact]
    public async Task Business_unit_merge_collapses_participation_and_repoints_pods_without_changing_memberships()
    {
        await using var h = await Harness.Create();
        var g = await Graph.Create(h.Db);
        var source = new BusinessUnit { Name = Unique("Old BU") };
        var target = new BusinessUnit { Name = Unique("Keep BU") };
        h.Db.AddRange(source, target);
        await h.Db.SaveChangesAsync();
        g.Initiative.BusinessUnitId = g.Person.BusinessUnitId = g.Allocation.BusinessUnitId = source.Id;
        h.Db.InitiativeBusinessUnits.AddRange(new InitiativeBusinessUnit { InitiativeId = g.Initiative.Id, BusinessUnitId = source.Id },
            new InitiativeBusinessUnit { InitiativeId = g.Initiative.Id, BusinessUnitId = target.Id });
        var other = new Initiative { Name = Unique("Only source participant"), BusinessUnitId = target.Id, CreatedBy = "test", CreatedAt = DateTimeOffset.UtcNow };
        other.ParticipatingBusinessUnits.Add(new InitiativeBusinessUnit { BusinessUnitId = source.Id });
        var pod = new Pod { Name = Unique("BU pod"), BusinessUnitId = source.Id, Members = [new PodMember { PersonId = g.Person.Id, MembershipPercent = 33.33m }] };
        h.Db.AddRange(other, pod);
        await h.Db.SaveChangesAsync();
        var preview = await h.Preview("BusinessUnits", source.Id, target.Id);
        Assert.Contains("Duplicate rows collapsed", preview);
        Assert.Equal(HttpStatusCode.Redirect, (await h.Confirm(preview)).StatusCode);
        h.Refresh();
        Assert.Equal(target.Id, (await h.Db.Initiatives.FindAsync(g.Initiative.Id))!.BusinessUnitId);
        Assert.Equal(target.Id, (await h.Db.People.FindAsync(g.Person.Id))!.BusinessUnitId);
        Assert.Equal(target.Id, (await h.Db.InitiativeAllocations.FindAsync(g.Allocation.Id))!.BusinessUnitId);
        Assert.Equal(target.Id, (await h.Db.Pods.FindAsync(pod.Id))!.BusinessUnitId);
        Assert.Equal(33.33m, (await h.Db.PodMembers.SingleAsync(x => x.PodId == pod.Id)).MembershipPercent);
        Assert.Equal(target.Id, (await h.Db.InitiativeBusinessUnits.SingleAsync(x => x.InitiativeId == g.Initiative.Id)).BusinessUnitId);
        Assert.Equal(target.Id, (await h.Db.InitiativeBusinessUnits.SingleAsync(x => x.InitiativeId == other.Id)).BusinessUnitId);
    }

    [Theory]
    [InlineData("Platforms")]
    [InlineData("Applications")]
    public async Task Platform_and_application_merges_collapse_links_and_enforce_resulting_parent_consistency(string catalog)
    {
        await using var h = await Harness.Create();
        var g = await Graph.Create(h.Db);
        var source = new Platform { Name = Unique("Old platform") };
        var target = new Platform { Name = Unique("Keep platform") };
        var oldApp = new SoftwareApplication { Name = Unique("Old app"), Platform = source };
        var keepApp = new SoftwareApplication { Name = Unique("Keep app"), Platform = target };
        var both = new Pod { Name = Unique("Both"), BusinessUnitId = g.Person.BusinessUnitId,
            Platforms = [new PodPlatform { Platform = source }, new PodPlatform { Platform = target }],
            Applications = [new PodApplication { SoftwareApplication = oldApp }, new PodApplication { SoftwareApplication = keepApp }] };
        var onlySource = new Pod { Name = Unique("Only source"), BusinessUnitId = g.Person.BusinessUnitId,
            Platforms = [new PodPlatform { Platform = source }], Applications = [new PodApplication { SoftwareApplication = oldApp }] };
        var legacyInvalid = new Pod { Name = Unique("Legacy missing platform"), BusinessUnitId = g.Person.BusinessUnitId,
            Applications = [new PodApplication { SoftwareApplication = oldApp }] };
        h.Db.AddRange(both, onlySource, legacyInvalid);
        await h.Db.SaveChangesAsync();
        h.Db.AddRange(new InitiativePlatform { InitiativeId = g.Initiative.Id, PlatformId = source.Id },
            new InitiativePlatform { InitiativeId = g.Initiative.Id, PlatformId = target.Id },
            new InitiativeApplication { InitiativeId = g.Initiative.Id, ApplicationId = oldApp.Id },
            new InitiativeApplication { InitiativeId = g.Initiative.Id, ApplicationId = keepApp.Id });
        await h.Db.SaveChangesAsync();
        var preview = await h.Preview(catalog, catalog == "Platforms" ? source.Id : oldApp.Id, catalog == "Platforms" ? target.Id : keepApp.Id);
        Assert.Contains("Duplicate rows collapsed", preview);
        Assert.Contains("Pod-application links removed", preview);
        Assert.Equal(HttpStatusCode.Redirect, (await h.Confirm(preview)).StatusCode);
        h.Refresh();
        if (catalog == "Platforms")
        {
            Assert.Equal(target.Id, (await h.Db.Applications.FindAsync(oldApp.Id))!.PlatformId);
            Assert.Single(await h.Db.PodPlatforms.Where(x => x.PodId == both.Id).ToListAsync());
            Assert.Equal(target.Id, (await h.Db.PodPlatforms.SingleAsync(x => x.PodId == onlySource.Id)).PlatformId);
            Assert.Single(await h.Db.InitiativePlatforms.Where(x => x.InitiativeId == g.Initiative.Id).ToListAsync());
            Assert.True(await h.Db.PodApplications.AnyAsync(x => x.PodId == onlySource.Id && x.ApplicationId == oldApp.Id));
            Assert.False((await h.Db.Platforms.FindAsync(source.Id))!.IsActive);
        }
        else
        {
            Assert.Equal(keepApp.Id, (await h.Db.PodApplications.SingleAsync(x => x.PodId == both.Id)).ApplicationId);
            Assert.False(await h.Db.PodApplications.AnyAsync(x => x.PodId == onlySource.Id));
            Assert.Single(await h.Db.InitiativeApplications.Where(x => x.InitiativeId == g.Initiative.Id).ToListAsync());
            Assert.False((await h.Db.Applications.FindAsync(oldApp.Id))!.IsActive);
        }
        Assert.False(await h.Db.PodApplications.AnyAsync(x => x.PodId == legacyInvalid.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Locations_merge_matches_trimmed_case_insensitive_values_and_preserves_frozen_location(bool newTarget)
    {
        await using var h = await Harness.Create();
        var g = await Graph.Create(h.Db);
        var source = Unique("Équipe offshore");
        var target = newTarget ? Unique("New location") : g.Person.Location;
        g.Person.Location = "  " + source.ToUpperInvariant() + " ";
        g.Allocation.Location = source.ToLowerInvariant();
        g.SourceRate.Location = source;
        g.TargetRate.SeniorityId = g.Source.Id;
        g.Frozen.Location = source;
        await h.Db.SaveChangesAsync();
        var list = await h.Client.GetStringAsync("/Admin/Locations");
        Assert.Contains("Frozen baseline lines", list);
        var preview = await h.PreviewLocations([source.ToLowerInvariant()], " " + target + " ");
        Assert.Equal(HttpStatusCode.Redirect, (await h.Confirm(preview)).StatusCode);
        h.Refresh();
        Assert.Equal(target, (await h.Db.People.FindAsync(g.Person.Id))!.Location);
        Assert.Equal(target, (await h.Db.InitiativeAllocations.FindAsync(g.Allocation.Id))!.Location);
        Assert.Equal(source, (await h.Db.ForecastBaselineLines.FindAsync(g.Frozen.Id))!.Location);
        Assert.Equal(newTarget ? 2 : 1, await h.Db.RateCardEntries.CountAsync(x => x.RateCardId == g.Card.Id));
        var usages = await new CatalogMergePlanner(h.Db).LocationsAsync(default);
        Assert.Equal(0, usages.Single(x => x.Value.Equals(source, StringComparison.OrdinalIgnoreCase)).Live);
    }

    [Theory]
    [InlineData("rate")]
    [InlineData("insert")]
    [InlineData("target")]
    public async Task Stale_preview_rechecks_rates_new_references_and_target_activity_before_writing(string change)
    {
        await using var h = await Harness.Create();
        var g = await Graph.Create(h.Db);
        var preview = await h.Preview("Seniorities", g.Source.Id, g.Target.Id);
        if (change == "rate") g.TargetRate.HourlyRate = 777;
        if (change == "target") g.Target.IsActive = false;
        if (change == "insert") h.Db.Add(Copy(g.Person, g.Source.Id));
        await h.Db.SaveChangesAsync();
        var response = await h.Confirm(preview);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var refreshed = await response.Content.ReadAsStringAsync();
        Assert.Contains("Data changed since this preview", refreshed);
        h.Refresh();
        Assert.True((await h.Db.SeniorityLevels.FindAsync(g.Source.Id))!.IsActive);
        Assert.Equal(2, await h.Db.RateCardEntries.CountAsync(x => x.RateCardId == g.Card.Id));
        Assert.False(await h.Db.AuditEvents.AnyAsync(x => x.Entity == "CatalogMerge"));
        if (change != "target")
            Assert.Equal(HttpStatusCode.Redirect, (await h.Confirm(refreshed)).StatusCode);
        else
            Assert.Contains("Choose an active target", WebUtility.HtmlDecode(refreshed));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_rate_conflict_requires_a_valid_server_validated_choice(bool invalidChoice)
    {
        await using var h = await Harness.Create();
        var g = await Graph.Create(h.Db);
        var preview = await h.Preview("Seniorities", g.Source.Id, g.Target.Id);
        var fields = Hidden(preview);
        if (invalidChoice) fields.Add(new($"rateChoices[{g.SourceRate.Id}]", int.MaxValue.ToString()));
        var response = await h.Client.PostAsync("/Admin/CatalogMerge/Confirm", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Choose exactly one rate", await response.Content.ReadAsStringAsync());
        h.Refresh();
        Assert.True((await h.Db.SeniorityLevels.FindAsync(g.Source.Id))!.IsActive);
        Assert.Equal(2, await h.Db.RateCardEntries.CountAsync(x => x.RateCardId == g.Card.Id));
        Assert.False(await h.Db.AuditEvents.AnyAsync(x => x.Entity == "CatalogMerge"));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("same")]
    [InlineData("inactive")]
    [InlineData("missing")]
    [InlineData("vendor-kind")]
    [InlineData("seeded")]
    [InlineData("location-same")]
    [InlineData("location-long")]
    public async Task Invalid_merge_selections_are_rejected_without_changes(string kind)
    {
        await using var h = await Harness.Create();
        var g = await Graph.Create(h.Db);
        var catalog = kind is "vendor-kind" or "seeded" ? "ResourcingClasses" : "Seniorities";
        var source = g.Source.Id;
        var target = g.Target.Id;
        if (kind == "same") target = source;
        if (kind == "missing") source = int.MaxValue;
        if (kind == "inactive") { g.Target.IsActive = false; await h.Db.SaveChangesAsync(); }
        if (kind is "vendor-kind" or "seeded")
        {
            var custom = new ResourcingClass { Name = Unique("Custom class"), IsVendor = false };
            h.Db.Add(custom);
            await h.Db.SaveChangesAsync();
            source = kind == "seeded" ? ResourcingClass.InternalId : custom.Id;
            target = kind == "seeded" ? custom.Id : ResourcingClass.VendorId;
        }
        var fields = new List<KeyValuePair<string, string>> { new("Catalog", catalog), new("TargetId", target.ToString()) };
        if (kind != "none") fields.Add(new("SourceIds", source.ToString()));
        if (kind.StartsWith("location-", StringComparison.Ordinal))
        {
            fields = [new("Catalog", "Locations"), new("SourceLocations", g.Person.Location),
                new("TargetLocation", kind == "location-same" ? " " + g.Person.Location.ToUpperInvariant() + " " : new string('x', 101))];
        }
        var html = await h.PostPreview(fields);
        Assert.Contains("validation-summary-errors", html);
        Assert.DoesNotContain("name=\"proof\"", html);
        Assert.False(await h.Db.AuditEvents.AnyAsync(x => x.Entity == "CatalogMerge"));
    }

    [Fact]
    public async Task Empty_reference_merge_still_deactivates_source_and_tampered_proof_is_rejected()
    {
        await using var h = await Harness.Create();
        var source = new SeniorityLevel { Name = Unique("Unused source") };
        var target = new SeniorityLevel { Name = Unique("Unused target") };
        h.Db.AddRange(source, target);
        await h.Db.SaveChangesAsync();
        var preview = await h.Preview("Seniorities", source.Id, target.Id);
        Assert.Contains("No live records need repointing", preview);
        var fields = Hidden(preview).Where(x => x.Key != "proof").ToList();
        fields.Add(new("proof", "tampered"));
        Assert.Equal(HttpStatusCode.BadRequest, (await h.Client.PostAsync("/Admin/CatalogMerge/Confirm", new FormUrlEncodedContent(fields))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await h.Confirm(preview)).StatusCode);
        h.Refresh();
        Assert.False((await h.Db.SeniorityLevels.FindAsync(source.Id))!.IsActive);
    }

    [Fact]
    public async Task Failure_after_collision_deletes_rolls_back_all_repoints_deactivations_and_audit()
    {
        await using var h = await Harness.Create();
        var g = await Graph.Create(h.Db);
        if (h.Db.Database.IsNpgsql())
            await h.Db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION reject_merge() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW."IsActive" = false THEN RAISE EXCEPTION 'test merge failure'; END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER reject_merge BEFORE UPDATE OF "IsActive" ON "SeniorityLevels"
                FOR EACH ROW EXECUTE FUNCTION reject_merge();
                """);
        else
            await h.Db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER reject_merge BEFORE UPDATE OF IsActive ON SeniorityLevels
                WHEN NEW.IsActive = 0 BEGIN SELECT RAISE(ABORT, 'test merge failure'); END;
                """);
        var preview = await h.Preview("Seniorities", g.Source.Id, g.Target.Id);
        var response = await h.Confirm(preview, g.SourceRate.Id);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("could not be saved safely", await response.Content.ReadAsStringAsync());
        h.Refresh();
        Assert.True((await h.Db.SeniorityLevels.FindAsync(g.Source.Id))!.IsActive);
        Assert.Equal(g.Source.Id, (await h.Db.People.FindAsync(g.Person.Id))!.SeniorityId);
        Assert.Equal(g.Source.Id, (await h.Db.InitiativeAllocations.FindAsync(g.Allocation.Id))!.SeniorityId);
        Assert.Equal(2, await h.Db.RateCardEntries.CountAsync(x => x.RateCardId == g.Card.Id));
        Assert.Equal(2, await h.Db.AllocationTemplateLines.CountAsync(x => x.AllocationTemplateId == g.Template.Id));
        Assert.False(await h.Db.AuditEvents.AnyAsync(x => x.Entity == "CatalogMerge"));
    }

    [Theory]
    [InlineData("User")]
    [InlineData("Viewer")]
    public async Task Merge_and_locations_are_admin_only(string role)
    {
        await using var h = await Harness.Create(role);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.GetAsync("/Admin/Locations")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.GetAsync("/Admin/CatalogMerge?catalog=Seniorities")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.PostAsync("/Admin/CatalogMerge/Preview", new FormUrlEncodedContent([]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.PostAsync("/Admin/CatalogMerge/Confirm", new FormUrlEncodedContent([]))).StatusCode);
    }

    [Fact]
    public async Task Writable_reference_inventory_covers_all_catalog_foreign_keys_and_named_references()
    {
        await using var h = await Harness.Create();
        Type[] writable = [typeof(RateCardEntry), typeof(Person), typeof(InitiativeAllocation), typeof(AllocationTemplateLine),
            typeof(Initiative), typeof(InitiativeBusinessUnit), typeof(Pod), typeof(PodPlatform), typeof(PodApplication),
            typeof(InitiativePlatform), typeof(InitiativeApplication), typeof(SoftwareApplication), typeof(ResourceType), typeof(CostCatalogItem)];
        var names = CatalogMergePlanner.Catalogs.Values.Select(x => x.Property).ToHashSet();
        names.Add(nameof(CostCatalogItem.Vendor));
        var principals = CatalogMergePlanner.Catalogs.Values.Select(x => x.Type).ToHashSet();
        foreach (var entity in h.Db.Model.GetEntityTypes())
        {
            if (entity.ClrType == typeof(ForecastBaselineLine)) continue;
            if (entity.GetProperties().Any(p => names.Contains(p.Name)) ||
                entity.GetForeignKeys().Any(f => principals.Contains(f.PrincipalEntityType.ClrType)))
                Assert.Contains(entity.ClrType, writable);
        }
    }

    private static string Unique(string text) => text + " " + Guid.NewGuid().ToString("N");
    private static Person Copy(Person p, int seniority) => new() { DisplayName = Unique("Merge person"), ResourceTypeId = p.ResourceTypeId,
        SeniorityId = seniority, BusinessUnitId = p.BusinessUnitId, Location = p.Location, ResourcingClassId = p.ResourcingClassId };
    private static List<Dictionary<string, string>> Inputs(string html) => Regex.Matches(html, "<input\\b[^>]*>", RegexOptions.IgnoreCase)
        .Select(m => Regex.Matches(m.Value, "([\\w\\[\\]-]+)=\"([^\"]*)\"").ToDictionary(x => x.Groups[1].Value, x => WebUtility.HtmlDecode(x.Groups[2].Value))).ToList();
    private static List<KeyValuePair<string, string>> Hidden(string html) => Inputs(Regex.Match(html, "<main\\b[^>]*>(.*?)</main>", RegexOptions.Singleline).Groups[1].Value)
        .Where(x => x.GetValueOrDefault("type") == "hidden" && x.ContainsKey("name"))
        .Select(x => new KeyValuePair<string, string>(x["name"], x.GetValueOrDefault("value", ""))).ToList();

    private sealed class MergeFactory(string? connection, string role) : WebAppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Auth:Dev:Roles:0", role);
            if (connection is not null)
            {
                builder.UseSetting("Database:Provider", "PostgreSql");
                builder.UseSetting("ConnectionStrings:Default", connection);
            }
        }
    }

    private sealed class Harness(MergeFactory factory, HttpClient client, IServiceScope scope, string? admin, string? database) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;
        public AppDbContext Db { get; } = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        public void Refresh() => Db.ChangeTracker.Clear();
        public static async Task<Harness> Create(string role = "Admin")
        {
            var admin = Environment.GetEnvironmentVariable("CATALOG_MERGE_POSTGRES");
            string? database = null;
            string? connection = null;
            if (!string.IsNullOrWhiteSpace(admin))
            {
                database = "merge_test_" + Guid.NewGuid().ToString("N");
                await using var pg = new NpgsqlConnection(admin);
                await pg.OpenAsync();
                await using var command = new NpgsqlCommand($"CREATE DATABASE \"{database}\"", pg);
                await command.ExecuteNonQueryAsync();
                connection = new NpgsqlConnectionStringBuilder(admin) { Database = database }.ConnectionString;
            }
            var factory = new MergeFactory(connection, role);
            var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            (await client.GetAsync("/health")).EnsureSuccessStatusCode();
            var harness = new Harness(factory, client, factory.Services.CreateScope(), admin, database);
            Assert.Equal(connection is null ? "Microsoft.EntityFrameworkCore.Sqlite" : "Npgsql.EntityFrameworkCore.PostgreSQL", harness.Db.Database.ProviderName);
            if (connection is not null) Assert.NotEmpty(await harness.Db.Database.GetAppliedMigrationsAsync());
            return harness;
        }
        public async Task<string> PostPreview(List<KeyValuePair<string, string>> fields)
        {
            var catalog = fields.Single(x => x.Key == "Catalog").Value;
            var selection = await Client.GetStringAsync("/Admin/CatalogMerge?catalog=" + catalog);
            fields.Add(Hidden(selection).Last(x => x.Key == "__RequestVerificationToken"));
            var response = await Client.PostAsync("/Admin/CatalogMerge/Preview", new FormUrlEncodedContent(fields));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsStringAsync();
        }
        public async Task<string> Preview(string catalog, int source, int target, params int[] extraSources)
        {
            List<KeyValuePair<string, string>> fields = [new("Catalog", catalog), new("SourceIds", source.ToString()), new("TargetId", target.ToString())];
            fields.AddRange(extraSources.Select(x => new KeyValuePair<string, string>("SourceIds", x.ToString())));
            var html = await PostPreview(fields);
            Assert.Contains("name=\"proof\"", html);
            return html;
        }
        public async Task<string> PreviewLocations(string[] sources, string target)
        {
            List<KeyValuePair<string, string>> fields = [new("Catalog", "Locations"), new("TargetLocation", target)];
            fields.AddRange(sources.Select(x => new KeyValuePair<string, string>("SourceLocations", x)));
            var html = await PostPreview(fields);
            Assert.Contains("name=\"proof\"", html);
            return html;
        }
        public Task<HttpResponseMessage> Confirm(string html, int? keepId = null)
        {
            var fields = Hidden(html);
            var radios = Inputs(html).Where(x => x.GetValueOrDefault("type") == "radio").ToList();
            fields.AddRange(radios.Where(x => keepId.HasValue ? x["value"] == keepId.ToString() : x.ContainsKey("checked"))
                .Select(x => new KeyValuePair<string, string>(x["name"], x["value"])));
            return Client.PostAsync("/Admin/CatalogMerge/Confirm", new FormUrlEncodedContent(fields));
        }
        public async ValueTask DisposeAsync()
        {
            scope.Dispose();
            Client.Dispose();
            await factory.DisposeAsync();
            if (database is not null)
            {
                await using var pg = new NpgsqlConnection(admin);
                await pg.OpenAsync();
                await using var command = new NpgsqlCommand($"DROP DATABASE \"{database}\" WITH (FORCE)", pg);
                await command.ExecuteNonQueryAsync();
            }
        }
    }

    private sealed class Graph
    {
        public required SeniorityLevel Source { get; init; }
        public required SeniorityLevel Target { get; init; }
        public required Person Person { get; init; }
        public required Initiative Initiative { get; init; }
        public required InitiativeAllocation Allocation { get; init; }
        public required AllocationTemplate Template { get; init; }
        public required AllocationTemplateLine SourceLine { get; init; }
        public required RateCard Card { get; init; }
        public required RateCardEntry SourceRate { get; init; }
        public required RateCardEntry TargetRate { get; init; }
        public required ForecastBaselineLine Frozen { get; init; }
        public required string FrozenJson { get; init; }
        public required ActualEntry Actual { get; init; }
        public static async Task<Graph> Create(AppDbContext db)
        {
            var source = new SeniorityLevel { Name = Unique("Source seniority") };
            var target = new SeniorityLevel { Name = Unique("Target seniority") };
            db.AddRange(source, target);
            await db.SaveChangesAsync();
            var person = Copy(await db.People.FirstAsync(x => x.ResourcingClassId == ResourcingClass.InternalId), source.Id);
            var initiative = new Initiative { Name = Unique("Merge initiative"), BusinessUnitId = person.BusinessUnitId, CreatedBy = "test", CreatedAt = DateTimeOffset.UtcNow };
            var phase = new Phase { Name = "Build", Initiative = initiative };
            var allocation = new InitiativeAllocation { Initiative = initiative, Phase = phase, BusinessUnitId = person.BusinessUnitId,
                ResourceTypeId = person.ResourceTypeId, SeniorityId = source.Id, Location = person.Location, ResourcingClassId = person.ResourcingClassId, EstimatedHours = 12, CapexPercent = 44 };
            var sourceLine = new AllocationTemplateLine { PhaseName = "Build", ResourceTypeId = person.ResourceTypeId, SeniorityId = source.Id, Percent = 27 };
            var template = new AllocationTemplate { Name = Unique("Merge template"), SizeKey = Unique("Size"),
                Lines = [sourceLine, new AllocationTemplateLine { PhaseName = "Build", ResourceTypeId = person.ResourceTypeId, SeniorityId = target.Id, Percent = 73 }] };
            var sourceRate = new RateCardEntry { ResourceTypeId = person.ResourceTypeId, SeniorityId = source.Id,
                Location = person.Location, ResourcingClassId = person.ResourcingClassId, HourlyRate = 120 };
            var targetRate = new RateCardEntry { ResourceTypeId = person.ResourceTypeId, SeniorityId = target.Id,
                Location = person.Location, ResourcingClassId = person.ResourcingClassId, HourlyRate = 220 };
            var card = new RateCard { Name = Unique("Merge rates"), EffectiveStart = DateOnly.FromDateTime(DateTime.Today), Entries = [sourceRate, targetRate] };
            var frozen = new ForecastBaselineLine { PhaseName = "Build", BusinessUnitId = person.BusinessUnitId, BusinessUnitName = "Original BU",
                ResourceTypeId = person.ResourceTypeId, ResourceTypeName = "Original type", SeniorityId = source.Id, SeniorityName = source.Name,
                Location = person.Location, ResourcingClassId = person.ResourcingClassId, ResourcingClassName = "Original class", Hours = 12, Cost = 1440, HourlyRate = 120 };
            var baseline = new ForecastBaseline { Initiative = initiative, Version = 1, SnapshotAt = DateTimeOffset.UtcNow, SnapshotBy = "test", Lines = [frozen] };
            var import = new ActualsImport { Source = "Csv", StartedAt = DateTimeOffset.UtcNow, StartedBy = "test", Status = "Completed" };
            var actual = new ActualEntry { ActualsImport = import, Initiative = initiative, Person = person, ExternalProjectId = "merge",
                SourceReference = Unique("Actual"), WorkDate = DateOnly.FromDateTime(DateTime.Today), SourcedCost = 123.45m, CalculatedCost = 99, Hours = 2 };
            db.AddRange(person, initiative, allocation, template, card, baseline, actual);
            await db.SaveChangesAsync();
            var frozenJson = JsonSerializer.Serialize(await db.ForecastBaselineLines.AsNoTracking().SingleAsync(x => x.Id == frozen.Id));
            return new Graph { Source = source, Target = target, Person = person, Initiative = initiative, Allocation = allocation, Template = template,
                SourceLine = sourceLine, Card = card, SourceRate = sourceRate, TargetRate = targetRate, Frozen = frozen, FrozenJson = frozenJson, Actual = actual };
        }
    }
}
