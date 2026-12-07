using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Domain.Enums;
using InitiativeScoping.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InitiativeScoping.Integration.Tests;

public class ApplySizePreviewTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Replacement_previews_without_writes_cancel_is_safe_and_confirmation_applies(bool fixedDuration, bool contributor)
    {
        await using var factory = new SizingFactory(contributor);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var id = await Seed(factory, fixedDuration);
        var before = await State(factory, id);
        var preview = await Preview(client, id);
        Assert.Contains("Allocations to remove (1)", preview);
        Assert.Contains("Allocations to create (6)", preview);
        Assert.Contains("Custom phase", preview);
        Assert.Contains("hand-edited hours/%", preview);
        Assert.Contains("Pod: Custom pod", preview);
        Assert.Contains("123.50", preview);
        Assert.DoesNotContain("Resource type #", preview);
        Assert.Equal(before, await State(factory, id));
        (await client.GetAsync($"/Initiatives/Details/{id}#pane-plan")).EnsureSuccessStatusCode();
        Assert.Equal(before, await State(factory, id));
        var response = await Confirm(client, id, preview);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var allocations = await db.InitiativeAllocations.Where(a => a.InitiativeId == id).ToListAsync();
            Assert.Equal(6, allocations.Count);
            Assert.All(allocations, a => Assert.Null(a.PodId));
            Assert.InRange(allocations.Sum(a => a.EstimatedHours), 479m, 481m);
            Assert.Equal(1, await db.AuditEvents.CountAsync(a => a.EntityId == id.ToString() && a.Entity == nameof(Initiative)));
        }
        var applied = await State(factory, id);
        Assert.Equal(HttpStatusCode.OK, (await Confirm(client, id, preview)).StatusCode);
        Assert.Equal(applied, await State(factory, id));
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("add")]
    [InlineData("delete")]
    [InlineData("template")]
    [InlineData("calendar")]
    [InlineData("request")]
    [InlineData("cost")]
    public async Task Changed_data_or_request_requires_review_of_a_fresh_preview(string change)
    {
        await using var factory = new SizingFactory(false);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var id = await Seed(factory, true);
        var preview = await Preview(client, id);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var allocation = await db.InitiativeAllocations.SingleAsync(a => a.InitiativeId == id);
            if (change == "edit") allocation.EstimatedHours = 555;
            if (change == "delete") db.Remove(allocation);
            if (change == "add")
                db.Add(new InitiativeAllocation { InitiativeId = id, PhaseId = allocation.PhaseId,
                    BusinessUnitId = allocation.BusinessUnitId, ResourceTypeId = allocation.ResourceTypeId,
                    SeniorityId = allocation.SeniorityId, Location = allocation.Location,
                    ResourcingClassId = allocation.ResourcingClassId, EstimatedHours = 42, AllocationPercent = 25 });
            if (change == "template")
                (await db.AllocationTemplates.Include(t => t.Lines).SingleAsync(t => t.Method == SizingMethod.TShirt && t.SizeKey == "L")).Lines.First().Percent += 1;
            if (change == "cost")
                db.Add(new InitiativeNonLaborCost { InitiativeId = id, PhaseId = allocation.PhaseId, Description = "New phase cost", UnitCost = 100 });
            if (change == "calendar")
            {
                var settings = await db.WorkCalendarSettings.FirstOrDefaultAsync();
                if (settings is null) db.Add(new WorkCalendarSettings { HoursPerDay = 6 });
                else settings.HoursPerDay = 6;
            }
            await db.SaveChangesAsync();
        }
        var before = await State(factory, id);
        var fields = Fields(preview);
        if (change == "request") fields["Location"] = "Changed location";
        var response = await client.PostAsync($"/Initiatives/ConfirmApplySize/{id}", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadAsStringAsync();
        Assert.Contains("Data changed since this preview", updated);
        Assert.Equal(before, await State(factory, id));
        Assert.Equal(HttpStatusCode.Redirect, (await Confirm(client, id, updated)).StatusCode);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Removed_phase_costs_require_confirmation_even_without_allocations(bool withAllocation, bool explicitDates)
    {
        await using var factory = new SizingFactory(false);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var id = await Seed(factory, true, withAllocation);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Add(new InitiativeNonLaborCost { InitiativeId = id, PhaseId = await db.Phases.Where(p => p.InitiativeId == id).Select(p => p.Id).SingleAsync(),
                Description = "Monthly phase license", UnitCost = 100,
                StartDate = explicitDates ? new DateOnly(2026, 1, 10) : null,
                EndDate = explicitDates ? new DateOnly(2026, 1, 20) : null });
            await db.SaveChangesAsync();
        }
        var before = await State(factory, id);
        var preview = await Preview(client, id);
        Assert.Contains("Affected non-labor costs (1)", preview);
        Assert.Contains("Monthly phase license", preview);
        Assert.Contains("Phase removed. This cost is kept without a phase", preview);
        Assert.Contains("100.00", preview);
        Assert.Contains(explicitDates ? "2026-01-20" : "300.00", preview);
        Assert.Equal(before, await State(factory, id));
        Assert.Equal(HttpStatusCode.Redirect, (await Confirm(client, id, preview)).StatusCode);
        using var verify = factory.Services.CreateScope();
        var saved = await verify.ServiceProvider.GetRequiredService<AppDbContext>().InitiativeNonLaborCosts.SingleAsync(c => c.InitiativeId == id);
        Assert.Null(saved.PhaseId);
        Assert.Equal(100, saved.UnitCost);
        Assert.Equal(explicitDates ? new DateOnly(2026, 1, 10) : (DateOnly?)null, saved.StartDate);
        Assert.Equal(explicitDates ? new DateOnly(2026, 1, 20) : (DateOnly?)null, saved.EndDate);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Phase_cost_preview_includes_redating_but_unchanged_phases_apply_directly(bool fixedDuration)
    {
        await using var factory = new SizingFactory(false);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var id = await Seed(factory, fixedDuration, withAllocation: false);
        int phaseId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var phase = await db.Phases.SingleAsync(p => p.InitiativeId == id);
            phaseId = phase.Id;
            if (fixedDuration)
                phase.Name = (await db.AllocationTemplates.Include(t => t.Lines).SingleAsync(t => t.Method == SizingMethod.TShirt && t.SizeKey == "L")).Lines.First().PhaseName;
            db.Add(new InitiativeNonLaborCost { InitiativeId = id, PhaseId = phaseId, Description = "Retained phase license", UnitCost = 100 });
            await db.SaveChangesAsync();
        }
        var before = await State(factory, id);
        var fields = Request();
        fields["__RequestVerificationToken"] = Fields(await client.GetStringAsync($"/Initiatives/Details/{id}"))["__RequestVerificationToken"];
        var response = await client.PostAsync($"/Initiatives/ApplySize/{id}", new FormUrlEncodedContent(fields));
        Assert.Equal(fixedDuration ? HttpStatusCode.OK : HttpStatusCode.Redirect, response.StatusCode);
        if (fixedDuration)
        {
            var preview = await response.Content.ReadAsStringAsync();
            Assert.Contains("Phase retained with new dates", preview);
            Assert.Contains("Retained phase license", preview);
            Assert.Equal(before, await State(factory, id));
            Assert.Equal(HttpStatusCode.Redirect, (await Confirm(client, id, preview)).StatusCode);
        }
        using var verify = factory.Services.CreateScope();
        Assert.Equal(phaseId, (await verify.ServiceProvider.GetRequiredService<AppDbContext>().InitiativeNonLaborCosts.SingleAsync(c => c.InitiativeId == id)).PhaseId);
    }

    [Fact]
    public async Task Empty_plan_applies_directly_and_append_does_not_replace_existing_allocations()
    {
        await using var factory = new SizingFactory(false);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var id = await Seed(factory, false, withAllocation: false);
        var fields = Request();
        fields["__RequestVerificationToken"] = Fields(await client.GetStringAsync($"/Initiatives/Details/{id}"))["__RequestVerificationToken"];
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync($"/Initiatives/ApplySize/{id}", new FormUrlEncodedContent(fields))).StatusCode);
        int[] original;
        using (var scope = factory.Services.CreateScope())
            original = await scope.ServiceProvider.GetRequiredService<AppDbContext>().InitiativeAllocations.Where(a => a.InitiativeId == id).Select(a => a.Id).ToArrayAsync();
        Assert.Equal(6, original.Length);
        fields["Replace"] = "false";
        fields["__RequestVerificationToken"] = Fields(await client.GetStringAsync($"/Initiatives/Details/{id}"))["__RequestVerificationToken"];
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync($"/Initiatives/ApplySize/{id}", new FormUrlEncodedContent(fields))).StatusCode);
        using var verify = factory.Services.CreateScope();
        var ids = await verify.ServiceProvider.GetRequiredService<AppDbContext>().InitiativeAllocations.Where(a => a.InitiativeId == id).Select(a => a.Id).ToArrayAsync();
        Assert.Equal(12, ids.Length);
        Assert.All(original, old => Assert.Contains(old, ids));
    }

    [Fact]
    public async Task Invalid_proof_cannot_replace_allocations()
    {
        await using var factory = new SizingFactory(false);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var id = await Seed(factory, false);
        var preview = await Preview(client, id);
        var before = await State(factory, id);
        var fields = Fields(preview);
        fields["proof"] = "invalid";
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/Initiatives/ConfirmApplySize/{id}", new FormUrlEncodedContent(fields))).StatusCode);
        Assert.Equal(before, await State(factory, id));
    }

    [Fact]
    public async Task Failed_write_rolls_back_and_renders_a_retryable_preview_with_selections_and_error()
    {
        await using var factory = new SizingFactory(false);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var id = await Seed(factory, true);
        var fields = Request();
        fields["Location"] = "Offshore";
        fields["__RequestVerificationToken"] = Fields(await client.GetStringAsync($"/Initiatives/Details/{id}"))["__RequestVerificationToken"];
        var response = await client.PostAsync($"/Initiatives/ApplySize/{id}", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var preview = await response.Content.ReadAsStringAsync();
        var before = await State(factory, id);
        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER reject_apply_size BEFORE INSERT ON InitiativeAllocations
                BEGIN SELECT RAISE(ABORT, 'test sizing write failure'); END;
                """);
        var failed = await Confirm(client, id, preview);
        Assert.Equal(HttpStatusCode.OK, failed.StatusCode);
        var retry = await failed.Content.ReadAsStringAsync();
        Assert.Contains("could not be saved safely", retry);
        Assert.Contains("Confirm Apply Size", retry);
        Assert.Contains("Allocations to remove (1)", retry);
        Assert.Contains("Allocations to create (6)", retry);
        var originalFields = Fields(preview);
        var retryFields = Fields(retry);
        foreach (var key in new[] { "Method", "SizeKey", "Location", "BusinessUnitId", "ResourcingClassId", "VendorId", "Replace" })
            Assert.Equal(originalFields[key], retryFields[key]);
        Assert.Equal(before, await State(factory, id));
        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlRawAsync("DROP TRIGGER reject_apply_size;");
        Assert.Equal(HttpStatusCode.Redirect, (await Confirm(client, id, retry)).StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Confirmation_rechecks_contributor_access_and_scope_lock(bool locked)
    {
        await using var factory = new SizingFactory(true);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var id = await Seed(factory, false);
        var preview = await Preview(client, id);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var initiative = await db.Initiatives.Include(i => i.Members).SingleAsync(i => i.Id == id);
            if (locked) initiative.Status = InitiativeStatus.OnHold;
            else initiative.Members.Single().Role = InitiativeMemberRole.Viewer;
            await db.SaveChangesAsync();
        }
        var before = await State(factory, id);
        Assert.Equal(locked ? HttpStatusCode.Redirect : HttpStatusCode.Forbidden, (await Confirm(client, id, preview)).StatusCode);
        Assert.Equal(before, await State(factory, id));
    }

    private static async Task<int> Seed(WebAppFactory factory, bool fixedDuration, bool withAllocation = true)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var bu = await db.BusinessUnits.FirstAsync(b => b.Name == "Boarding");
        var type = await db.ResourceTypes.FirstAsync();
        var seniority = await db.SeniorityLevels.FirstAsync();
        var initiative = new Initiative { Name = "Preview test", BusinessUnitId = bu.Id, TargetStart = new DateOnly(2026, 1, 5),
            PlanningMode = fixedDuration ? PlanningMode.FixedDuration : PlanningMode.EffortDriven,
            TargetEnd = fixedDuration ? new DateOnly(2026, 3, 27) : null,
            CreatedBy = "dev-user", Members = [new InitiativeMember { UserId = "dev-user", Role = InitiativeMemberRole.Contributor }] };
        var phase = new Phase { Name = "Custom phase", Sequence = 1, PlannedStart = initiative.TargetStart, PlannedEnd = new DateOnly(2026, 1, 30) };
        initiative.Phases.Add(phase);
        if (withAllocation)
            initiative.Allocations.Add(new InitiativeAllocation { Phase = phase, BusinessUnitId = bu.Id, ResourceTypeId = type.Id,
                SeniorityId = seniority.Id, Location = "Onshore", ResourcingClassId = ResourcingClass.InternalId,
                Quantity = 1, AllocationPercent = 65.25m, EstimatedHours = 123.5m, CapexPercent = 70,
                Pod = new Pod { Name = "Custom pod", BusinessUnitId = bu.Id },
                PodWrittenAllocationPercent = 50, PodWrittenEstimatedHours = 80 });
        db.Add(initiative);
        await db.SaveChangesAsync();
        return initiative.Id;
    }

    private static async Task<string> State(WebAppFactory factory, int id)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return JsonSerializer.Serialize(new
        {
            Initiative = await db.Initiatives.Where(i => i.Id == id).Select(i => new { i.Status, i.SizingMethod, i.SizeKey }).SingleAsync(),
            Allocations = await db.InitiativeAllocations.Where(a => a.InitiativeId == id).OrderBy(a => a.Id)
                .Select(a => new { a.Id, a.PhaseId, a.PodId, a.EstimatedHours, a.AllocationPercent }).ToListAsync(),
            Phases = await db.Phases.Where(p => p.InitiativeId == id).OrderBy(p => p.Id)
                .Select(p => new { p.Id, p.Name, p.PlannedStart, p.PlannedEnd, History = p.DateHistory.Count }).ToListAsync(),
            Costs = await db.InitiativeNonLaborCosts.Where(c => c.InitiativeId == id).OrderBy(c => c.Id)
                .Select(c => new { c.Id, c.PhaseId, c.Description, c.UnitCost, c.Quantity, c.StartDate, c.EndDate }).ToListAsync(),
            Audits = await db.AuditEvents.CountAsync(a => a.EntityId == id.ToString() && a.Entity == nameof(Initiative))
        });
    }

    private static Dictionary<string, string> Request() => new()
    {
        ["Method"] = "TShirt", ["SizeKey"] = "L", ["Location"] = "Onshore",
        ["ResourcingClassId"] = ResourcingClass.InternalId.ToString(), ["Replace"] = "true"
    };

    private static async Task<string> Preview(HttpClient client, int id)
    {
        var fields = Request();
        fields["__RequestVerificationToken"] = Fields(await client.GetStringAsync($"/Initiatives/Details/{id}"))["__RequestVerificationToken"];
        var response = await client.PostAsync($"/Initiatives/ApplySize/{id}", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static Task<HttpResponseMessage> Confirm(HttpClient client, int id, string html) =>
        client.PostAsync($"/Initiatives/ConfirmApplySize/{id}", new FormUrlEncodedContent(Fields(html)));

    private static Dictionary<string, string> Fields(string html) =>
        Regex.Matches(html, "<input\\b[^>]*>", RegexOptions.IgnoreCase)
            .Select(m => Regex.Matches(m.Value, "([\\w-]+)=\"([^\"]*)\"").ToDictionary(a => a.Groups[1].Value, a => WebUtility.HtmlDecode(a.Groups[2].Value)))
            .Where(a => a.ContainsKey("name") && a.GetValueOrDefault("type") == "hidden")
            .GroupBy(a => a["name"]).ToDictionary(g => g.Key, g => g.First().GetValueOrDefault("value", ""));

    private sealed class SizingFactory(bool contributor) : WebAppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            if (contributor)
                for (var i = 0; i < 5; i++) builder.UseSetting($"Auth:Dev:Roles:{i}", "User");
        }
    }
}
