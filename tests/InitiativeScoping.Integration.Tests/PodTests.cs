using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Domain.Enums;
using InitiativeScoping.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InitiativeScoping.Integration.Tests;

public class PodTests(WebAppFactory factory) : IClassFixture<WebAppFactory>
{
    [Theory]
    [InlineData("Platforms", "Platform", "Platform")]
    [InlineData("Applications", "Application", "Application")]
    [InlineData("Pods", "Development Pod", "Development Pods")]
    public async Task Catalog_create_and_edit_titles_headings_and_breadcrumbs_match_the_action(string controller, string createLabel, string editLabel)
    {
        var client = Client();
        var create = $"/Admin/{controller}/Create";
        void AssertTitle(string html, string title)
        {
            Assert.Contains($"<title>{title}", html);
            Assert.Contains($"<h2 class=\"h4\">{title}</h2>", html);
            Assert.Contains($"aria-current=\"page\">{title}</li>", html);
        }
        AssertTitle(await client.GetStringAsync(create), $"Create {createLabel}");
        AssertTitle(await (await Post(client, create, create, ("Name", ""))).Content.ReadAsStringAsync(), $"Create {createLabel}");
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var name = $"Page titles {Guid.NewGuid():N}";
        var bu = await db.BusinessUnits.FirstAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, create, create, ("Name", name), ("BusinessUnitId", bu.Id.ToString()), ("IsActive", "true"))).StatusCode);
        var id = controller switch
        {
            "Platforms" => await db.Platforms.Where(x => x.Name == name).Select(x => x.Id).SingleAsync(),
            "Applications" => await db.Applications.Where(x => x.Name == name).Select(x => x.Id).SingleAsync(),
            _ => await db.Pods.Where(x => x.Name == name).Select(x => x.Id).SingleAsync()
        };
        var edit = $"/Admin/{controller}/Edit/{id}";
        AssertTitle(await client.GetStringAsync(edit), $"Edit {editLabel}");
        AssertTitle(await (await Post(client, edit, edit, ("Name", ""))).Content.ReadAsStringAsync(), $"Edit {editLabel}");
    }

    [Theory]
    [InlineData("Platforms", ";")]
    [InlineData("Platforms", ":")]
    [InlineData("Applications", ";")]
    [InlineData("Applications", ":")]
    public async Task Ownership_catalog_editors_reject_csv_delimiters(string controller, string delimiter)
    {
        var client = Client();
        var name = Guid.NewGuid().ToString("N");
        var create = $"/Admin/{controller}/Create";
        Assert.Contains("cannot contain", await (await Post(client, create, create, ("Name", name + delimiter))).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, create, create, ("Name", name), ("IsActive", "true"))).StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var id = controller == "Platforms" ? await db.Platforms.Where(x => x.Name == name).Select(x => x.Id).SingleAsync() : await db.Applications.Where(x => x.Name == name).Select(x => x.Id).SingleAsync();
        var edit = $"/Admin/{controller}/Edit/{id}";
        Assert.Contains("cannot contain", await (await Post(client, edit, edit, ("Name", name + delimiter))).Content.ReadAsStringAsync());
        Assert.Contains(name, await client.GetStringAsync(edit));
    }

    [Fact]
    public async Task Read_only_directory_is_available_to_viewers_but_edit_links_are_admin_only()
    {
        await using var viewer = new ViewerOnlyFactory();
        var client = viewer.CreateClient();
        using (var scope = viewer.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var sample = await db.Pods.Include(x => x.Members).FirstAsync();
            sample.Members.First().MembershipPercent = 33.33m;
            db.Pods.Add(new Pod { Name = "Hidden inactive directory pod", IsActive = false, BusinessUnitId = sample.BusinessUnitId });
            await db.SaveChangesAsync();
        }
        var response = await client.GetAsync("/Pods");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("33.33%", html);
        Assert.Contains("Integration Platform", html);
        Assert.Contains("Customer Portal", html);
        Assert.DoesNotContain("Hidden inactive directory pod", html);
        Assert.DoesNotContain("/Admin/Pods/Edit/", html);
        var admin = Client();
        Assert.Contains("/Admin/Pods/Edit/", await admin.GetStringAsync("/Pods"));
    }

    [Fact]
    public async Task Platform_catalog_validates_lists_applications_and_audits_changes()
    {
        var client = Client();
        var name = "Platform " + Guid.NewGuid().ToString("N");
        var create = "/Admin/Platforms/Create";
        Assert.Contains("required", await (await Post(client, create, create, ("Name", ""))).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, create, create, ("Name", name), ("Description", "Shared services"), ("IsActive", "true"))).StatusCode);
        Assert.Contains("already exists", await (await Post(client, create, create, ("Name", name.ToLowerInvariant()))).Content.ReadAsStringAsync());
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var platform = await db.Platforms.SingleAsync(x => x.Name == name);
        Assert.Equal("Shared services", platform.Description);
        Assert.True(await db.AuditEvents.AnyAsync(x => x.Entity == nameof(Platform) && x.EntityId == platform.Id.ToString()));
        var app = new SoftwareApplication { Name = name + " app", PlatformId = platform.Id };
        db.Applications.Add(app);
        await db.SaveChangesAsync();
        Assert.Contains(app.Name, await client.GetStringAsync("/Admin/Platforms"));
        await Post(client, "/Admin/Platforms", $"/Admin/Platforms/Delete/{platform.Id}");
        Assert.True(await db.Platforms.AnyAsync(x => x.Id == platform.Id));
        var edit = $"/Admin/Platforms/Edit/{platform.Id}";
        await Post(client, edit, edit, ("Name", name + " updated"), ("Description", "Revised"), ("IsActive", "false"));
        await db.Entry(platform).ReloadAsync();
        Assert.False(platform.IsActive);
        Assert.Equal("Revised", platform.Description);
        db.Applications.Remove(app);
        await db.SaveChangesAsync();
        await Post(client, "/Admin/Platforms", $"/Admin/Platforms/Delete/{platform.Id}");
        Assert.False(await db.Platforms.AnyAsync(x => x.Id == platform.Id));
    }

    [Fact]
    public async Task Pod_platform_rule_rejects_forged_apps_and_audits_each_consistency_removal()
    {
        var client = Client();
        await client.GetAsync("/");
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var prefix = Guid.NewGuid().ToString("N");
        var p = new Platform { Name = prefix + " platform" };
        var other = new Platform { Name = prefix + " other" };
        var app = new SoftwareApplication { Name = prefix + " app", Platform = p };
        var free = new SoftwareApplication { Name = prefix + " free" };
        var inactive = new SoftwareApplication { Name = prefix + " inactive", IsActive = false };
        var pod = new Pod { Name = prefix + " pod", BusinessUnitId = (await db.BusinessUnits.FirstAsync()).Id };
        db.AddRange(app, free, inactive, other, pod);
        await db.SaveChangesAsync();
        var page = $"/Admin/Pods/Edit/{pod.Id}";
        async Task<HttpResponseMessage> Save(params (string Key, string Value)[] fields) => await Post(client, page, page,
            new[] { ("Name", pod.Name), ("BusinessUnitId", pod.BusinessUnitId.ToString()), ("IsActive", "true") }.Concat(fields).ToArray());
        var invalid = await Save(("ApplicationIds", app.Id.ToString()));
        Assert.Contains("belonging to a selected platform", await invalid.Content.ReadAsStringAsync());
        Assert.False(await db.PodApplications.AnyAsync(x => x.PodId == pod.Id));
        Assert.Contains("Choose active applications", await (await Save(("ApplicationIds", inactive.Id.ToString()))).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await Save(("PlatformIds", p.Id.ToString()), ("ApplicationIds", app.Id.ToString()), ("ApplicationIds", free.Id.ToString()))).StatusCode);
        Assert.Equal(2, await db.PodApplications.CountAsync(x => x.PodId == pod.Id));
        await Save(("ApplicationIds", app.Id.ToString()), ("ApplicationIds", free.Id.ToString()));
        Assert.Contains("Removed pod-app links", await client.GetStringAsync("/Admin/Pods"));
        Assert.False(await db.PodApplications.AnyAsync(x => x.PodId == pod.Id && x.ApplicationId == app.Id));
        Assert.True(await db.PodApplications.AnyAsync(x => x.PodId == pod.Id && x.ApplicationId == free.Id));
        Assert.True(await db.AuditEvents.AnyAsync(x => x.EntityId == pod.Id.ToString() && x.DiffJson!.Contains("Platform removed from pod")));
        await Save(("PlatformIds", p.Id.ToString()), ("ApplicationIds", app.Id.ToString()), ("ApplicationIds", free.Id.ToString()));
        var appPage = $"/Admin/Applications/Edit/{app.Id}";
        Assert.Contains("Choose an active platform", await (await Post(client, appPage, appPage, ("Name", app.Name), ("PlatformId", "2147483647"))).Content.ReadAsStringAsync());
        await Post(client, appPage, appPage, ("Name", app.Name), ("IsActive", "true"), ("PlatformId", other.Id.ToString()));
        var message = await client.GetStringAsync("/Admin/Applications");
        Assert.Contains("Removed pod-app links", message);
        Assert.Contains(pod.Name, message);
        Assert.False(await db.PodApplications.AnyAsync(x => x.PodId == pod.Id && x.ApplicationId == app.Id));
        Assert.True(await db.AuditEvents.AnyAsync(x => x.EntityId == pod.Id.ToString() && x.DiffJson!.Contains("Application platform changed")));
        Assert.True(await db.PodApplications.AnyAsync(x => x.PodId == pod.Id && x.ApplicationId == free.Id));
    }

    [Fact]
    public async Task Initiative_suggestions_match_either_tag_and_clear_both_sets()
    {
        var client = Client();
        await client.GetAsync("/");
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var key = Guid.NewGuid().ToString("N");
        var platform = new Platform { Name = "Cloud " + key };
        var app = new SoftwareApplication { Name = "Portal " + key };
        var bu = (await db.BusinessUnits.FirstAsync()).Id;
        var appPod = new Pod { Name = "App pod " + key, BusinessUnitId = bu, Applications = [new() { SoftwareApplication = app }] };
        var platformPod = new Pod { Name = "Platform pod " + key, BusinessUnitId = bu, Platforms = [new() { Platform = platform }] };
        var inactive = new Pod { Name = "Retired " + key, BusinessUnitId = bu, IsActive = false, Platforms = [new() { Platform = platform }] };
        var initiative = new Initiative { Name = key, CreatedBy = "dev-user", BusinessUnitId = bu };
        db.AddRange(appPod, platformPod, inactive, initiative);
        await db.SaveChangesAsync();
        var page = $"/Initiatives/DevelopmentPods/{initiative.Id}";
        var action = $"/Initiatives/UpdateApplications/{initiative.Id}";
        await Post(client, page, action, ("applicationIds", app.Id.ToString()), ("platformIds", platform.Id.ToString()));
        var html = await client.GetStringAsync(page);
        Assert.Contains("Application: " + app.Name, html);
        Assert.Contains("Platform: " + platform.Name, html);
        Assert.Contains("Tags saved", html);
        Assert.DoesNotContain(inactive.Name, html);
        Assert.Single(await db.InitiativePlatforms.Where(x => x.InitiativeId == initiative.Id).ToListAsync());
        await Post(client, page, action, ("platformIds", "2147483647"));
        Assert.DoesNotContain("Tags saved", await client.GetStringAsync(page));
        Assert.Single(await db.InitiativePlatforms.Where(x => x.InitiativeId == initiative.Id).ToListAsync());
        await Post(client, page, action);
        Assert.Empty(await db.InitiativePlatforms.Where(x => x.InitiativeId == initiative.Id).ToListAsync());
        Assert.Empty(await db.InitiativeApplications.Where(x => x.InitiativeId == initiative.Id).ToListAsync());
        html = await client.GetStringAsync(page);
        Assert.Contains("No active pods own", html);
        Assert.Contains("Tags saved", html);
    }

    [Fact]
    public async Task Initiative_inactive_tags_are_visible_preserved_and_explicitly_removable()
    {
        var client = Client();
        await client.GetAsync("/");
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var platform = new Platform { Name = "Retired platform " + Guid.NewGuid(), IsActive = false };
        var app = new SoftwareApplication { Name = "Retired app " + Guid.NewGuid(), IsActive = false };
        var other = new SoftwareApplication { Name = "Unassigned retired app " + Guid.NewGuid(), IsActive = false };
        var initiative = new Initiative { Name = "Inactive tags", CreatedBy = "dev-user", BusinessUnitId = (await db.BusinessUnits.FirstAsync()).Id };
        db.AddRange(platform, app, other, initiative);
        await db.SaveChangesAsync();
        db.AddRange(new InitiativeApplication { InitiativeId = initiative.Id, ApplicationId = app.Id }, new InitiativePlatform { InitiativeId = initiative.Id, PlatformId = platform.Id });
        await db.SaveChangesAsync();
        var page = $"/Initiatives/DevelopmentPods/{initiative.Id}";
        var action = $"/Initiatives/UpdateApplications/{initiative.Id}";
        var html = await client.GetStringAsync(page);
        Assert.Contains(app.Name, html);
        Assert.Contains(platform.Name, html);
        Assert.Contains("(inactive)", html);
        Assert.DoesNotContain(other.Name, html);
        Assert.Contains($"name=\"offeredInactiveApplicationIds\" value=\"{app.Id}\"", html);
        Assert.Contains($"name=\"offeredInactivePlatformIds\" value=\"{platform.Id}\"", html);
        await Post(client, page, action);
        Assert.True(await db.InitiativeApplications.AnyAsync(x => x.InitiativeId == initiative.Id));
        Assert.True(await db.InitiativePlatforms.AnyAsync(x => x.InitiativeId == initiative.Id));
        await Post(client, page, action, ("applicationIds", other.Id.ToString()));
        Assert.False(await db.InitiativeApplications.AnyAsync(x => x.InitiativeId == initiative.Id && x.ApplicationId == other.Id));
        await Post(client, page, action, ("applicationIds", app.Id.ToString()), ("platformIds", platform.Id.ToString()), ("offeredInactiveApplicationIds", app.Id.ToString()), ("offeredInactivePlatformIds", platform.Id.ToString()));
        Assert.True(await db.InitiativeApplications.AnyAsync(x => x.InitiativeId == initiative.Id));
        Assert.True(await db.InitiativePlatforms.AnyAsync(x => x.InitiativeId == initiative.Id));
        await Post(client, page, action, ("offeredInactiveApplicationIds", app.Id.ToString()), ("offeredInactivePlatformIds", platform.Id.ToString()));
        Assert.False(await db.InitiativeApplications.AnyAsync(x => x.InitiativeId == initiative.Id));
        Assert.False(await db.InitiativePlatforms.AnyAsync(x => x.InitiativeId == initiative.Id));
    }

    [Theory]
    [InlineData(nameof(InitiativeAllocation.AllocationPercent), nameof(InitiativeAllocation.PodWrittenAllocationPercent), 6)]
    [InlineData(nameof(InitiativeAllocation.EstimatedHours), nameof(InitiativeAllocation.PodWrittenEstimatedHours), 18)]
    public void Pod_write_snapshot_precision_matches_live_value(string live, string snapshot, int precision)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var entity = db.Model.FindEntityType(typeof(InitiativeAllocation))!;
        foreach (var name in new[] { live, snapshot })
        {
            var property = entity.FindProperty(name)!;
            Assert.Equal(precision, property.GetPrecision());
            Assert.Equal(2, property.GetScale());
        }
    }

    [Fact]
    public async Task Membership_percent_is_validated_audited_warned_and_resynced_only_when_selected()
    {
        var client = Client();
        await client.GetAsync("/");
        int id, podId, personId, joinerId, phaseId;
        string podName;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var rate = await db.RateCardEntries.Include(e => e.RateCard).FirstAsync(e => e.ResourcingClassId == ResourcingClass.InternalId);
            var bu = await db.BusinessUnits.FirstAsync();
            Person Person(string name) => new() { DisplayName = name, BusinessUnitId = bu.Id, ResourceTypeId = rate.ResourceTypeId, SeniorityId = rate.SeniorityId, Location = rate.Location, ResourcingClassId = rate.ResourcingClassId };
            var person = Person("Split member");
            var joiner = Person("Split joiner");
            db.People.Add(joiner);
            var pod = new Pod { Name = "Split " + Guid.NewGuid().ToString("N"), BusinessUnitId = bu.Id, Members = [new() { Person = person, MembershipPercent = 40 }] };
            db.Pods.Add(pod);
            db.Pods.Add(new Pod { Name = "Other split " + Guid.NewGuid().ToString("N"), BusinessUnitId = bu.Id, Members = [new() { Person = person, MembershipPercent = 50 }] });
            var initiative = new Initiative { Name = "Split initiative", CreatedBy = "dev-user", BusinessUnitId = bu.Id, TargetStart = rate.RateCard!.EffectiveStart, Phases = [new() { Name = "Build", PlannedStart = rate.RateCard.EffectiveStart, PlannedEnd = rate.RateCard.EffectiveStart.AddDays(20) }] };
            db.Initiatives.Add(initiative);
            await db.SaveChangesAsync();
            id = initiative.Id; podId = pod.Id; personId = person.Id; joinerId = joiner.Id; phaseId = initiative.Phases.Single().Id; podName = pod.Name;
        }
        var podPage = $"/Admin/Pods/Edit/{podId}";
        async Task<HttpResponseMessage> SetMembership(string percent)
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pod = (await db.Pods.FindAsync(podId))!;
            return await Post(client, podPage, podPage, ("Name", podName), ("BusinessUnitId", pod.BusinessUnitId.ToString()), ("IsActive", "true"), ("PersonIds", personId.ToString()), ($"MembershipPercents[{personId}]", percent));
        }
        Assert.Contains("between 1 and 100", await (await SetMembership("0")).Content.ReadAsStringAsync());
        Assert.Contains("between 1 and 100", await (await SetMembership("101")).Content.ReadAsStringAsync());
        var page = $"/Initiatives/DevelopmentPods/{id}";
        Assert.Contains("membership 40%", await client.GetStringAsync(page));
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, page, $"/Initiatives/AssignPod/{id}", ("PodId", podId.ToString()), ("PhaseIds", phaseId.ToString()), ("AllocationPercent", "50"))).StatusCode);
        Assert.Contains("20%", await client.GetStringAsync($"/Initiatives/Details/{id}"));
        int seatId;
        using (var scope = factory.Services.CreateScope())
        {
            var seat = await scope.ServiceProvider.GetRequiredService<AppDbContext>().InitiativeAllocations.SingleAsync(a => a.InitiativeId == id);
            seatId = seat.Id;
            Assert.Equal(20, seat.AllocationPercent);
            Assert.Equal(40, seat.PodMembershipPercent);
            Assert.Equal(50, seat.PodAllocationPercent);
            Assert.Equal(seat.EstimatedHours, seat.PodWrittenEstimatedHours);
        }
        Assert.Equal(HttpStatusCode.Redirect, (await SetMembership("60")).StatusCode);
        Assert.Contains("110% total membership", await client.GetStringAsync(podPage));
        var preview = $"/Initiatives/ResyncPod/{id}?podId={podId}";
        var confirm = $"/Initiatives/ConfirmResyncPod/{id}";
        var html = await client.GetStringAsync(preview);
        Assert.Contains("Seats to update (1)", html);
        Assert.Contains("checked", Regex.Match(html, $"name=\"updateAllocationIds\" value=\"{seatId}\"[^>]*").Value);
        await Post(client, preview, confirm, ("podId", podId.ToString()), ("updateAllocationIds", "-1"));
        using (var scope = factory.Services.CreateScope())
            Assert.Equal(20, (await scope.ServiceProvider.GetRequiredService<AppDbContext>().InitiativeAllocations.FindAsync(seatId))!.AllocationPercent);
        await Post(client, preview, confirm, ("podId", podId.ToString()), ("updateAllocationIds", seatId.ToString()));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var seat = (await db.InitiativeAllocations.FindAsync(seatId))!;
            Assert.Equal(30, seat.AllocationPercent);
            Assert.Equal(30, seat.PodWrittenAllocationPercent);
            Assert.Equal(60, seat.PodMembershipPercent);
            Assert.Equal(seat.EstimatedHours, seat.PodWrittenEstimatedHours);
            seat.EstimatedHours = 999;
            await db.SaveChangesAsync();
            Assert.Contains("Memberships", (await db.AuditEvents.FirstAsync(a => a.Entity == nameof(Pod) && a.EntityId == podId.ToString())).DiffJson);
        }
        await SetMembership("80");
        html = await client.GetStringAsync(preview);
        Assert.Contains("hand-edited", html);
        Assert.DoesNotContain("checked", Regex.Match(html, $"name=\"updateAllocationIds\" value=\"{seatId}\"[^>]*").Value);
        await Post(client, preview, confirm, ("podId", podId.ToString()));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(999, (await db.InitiativeAllocations.FindAsync(seatId))!.EstimatedHours);
            db.PodMembers.Add(new PodMember { PodId = podId, PersonId = joinerId, MembershipPercent = 20 });
            await db.SaveChangesAsync();
        }
        await Post(client, preview, confirm, ("podId", podId.ToString()), ("updateAllocationIds", seatId.ToString()));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var seats = await db.InitiativeAllocations.Include(a => a.People).Where(a => a.InitiativeId == id).ToListAsync();
            Assert.Equal(40, seats.Single(a => a.Id == seatId).AllocationPercent);
            Assert.Equal(10, seats.Single(a => a.PersonIds.Contains(joinerId)).AllocationPercent);
            Assert.Contains(await db.AuditEvents.Where(a => a.Entity == nameof(Initiative) && a.EntityId == id.ToString()).Select(a => a.DiffJson).ToListAsync(), json => json?.Contains("MembershipUpdates") == true);
        }
        Assert.Contains("Seats to update (0)", await client.GetStringAsync(preview));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unchanged_leadership_on_a_stale_form_preserves_newer_assignments(bool initiallyAssigned)
    {
        var client = Client();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var people = await db.People.Where(p => p.IsActive).Take(2).ToListAsync();
        var original = initiallyAssigned ? (int?)people[0].Id : null;
        var replacement = people[1].Id;
        var pod = new Pod { Name = $"Stale leaders {Guid.NewGuid():N}", BusinessUnitId = people[0].BusinessUnitId, ScrumMasterId = original, ProductManagerId = original, EngineeringLeaderId = original };
        db.Pods.Add(pod);
        await db.SaveChangesAsync();
        var edit = $"/Admin/Pods/Edit/{pod.Id}";
        var html = await client.GetStringAsync(edit);
        foreach (var field in new[] { nameof(Pod.ScrumMasterId), nameof(Pod.ProductManagerId), nameof(Pod.EngineeringLeaderId) })
            Assert.Contains($"name=\"OriginalLeaderIds[{field}]\"", html);
        pod.ScrumMasterId = pod.ProductManagerId = pod.EngineeringLeaderId = replacement;
        await db.SaveChangesAsync();
        var values = new Dictionary<string, string>
        {
            ["Name"] = pod.Name,
            ["BusinessUnitId"] = pod.BusinessUnitId.ToString(), ["IsActive"] = "true", ["Description"] = "Description-only edit"
        };
        foreach (var field in new[] { nameof(Pod.ScrumMasterId), nameof(Pod.ProductManagerId), nameof(Pod.EngineeringLeaderId) })
        {
            values[field] = original?.ToString() ?? "";
            values[$"OriginalLeaderIds[{field}]"] = original?.ToString() ?? "";
        }
        var response = await PostForm(client, html, edit, values.Select(p => (p.Key, p.Value)).ToArray());
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        await db.Entry(pod).ReloadAsync();
        Assert.Equal("Description-only edit", pod.Description);
        Assert.All(new[] { pod.ScrumMasterId, pod.ProductManagerId, pod.EngineeringLeaderId }, id => Assert.Equal(replacement, id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Conflicting_leadership_changes_or_missing_originals_require_reload_without_writes(bool includeOriginals)
    {
        var client = Client();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var people = await db.People.Where(p => p.IsActive).Take(2).ToListAsync();
        var pod = new Pod { Name = $"Conflict leaders {Guid.NewGuid():N}", BusinessUnitId = people[0].BusinessUnitId, ScrumMasterId = people[0].Id, ProductManagerId = people[0].Id, EngineeringLeaderId = people[0].Id };
        db.Pods.Add(pod);
        await db.SaveChangesAsync();
        var edit = $"/Admin/Pods/Edit/{pod.Id}";
        var html = await client.GetStringAsync(edit);
        if (!includeOriginals) html = Regex.Replace(html, "<input[^>]*name=\"OriginalLeaderIds\\[[^\"]+\\]\"[^>]*>", "");
        pod.ScrumMasterId = pod.ProductManagerId = pod.EngineeringLeaderId = people[1].Id;
        await db.SaveChangesAsync();
        var fields = new[] { ("Name", pod.Name), ("BusinessUnitId", pod.BusinessUnitId.ToString()), ("Description", "Must not save"), ("ScrumMasterId", ""), ("ProductManagerId", ""), ("EngineeringLeaderId", "") };
        var response = await PostForm(client, html, edit, fields);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var error = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        foreach (var label in new[] { "Scrum master", "Product manager", "Engineering leader" })
            Assert.Contains(label + (includeOriginals ? " changed elsewhere." : " needs its original value."), error);
        await db.Entry(pod).ReloadAsync();
        Assert.Null(pod.Description);
        Assert.All(new[] { pod.ScrumMasterId, pod.ProductManagerId, pod.EngineeringLeaderId }, id => Assert.Equal(people[1].Id, id));
        Assert.False(await db.AuditEvents.AnyAsync(a => a.Entity == nameof(Pod) && a.EntityId == pod.Id.ToString()));
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, edit, edit, fields)).StatusCode);
        await db.Entry(pod).ReloadAsync();
        Assert.All(new[] { pod.ScrumMasterId, pod.ProductManagerId, pod.EngineeringLeaderId }, id => Assert.Null(id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Duplicate_leadership_names_show_roster_identifiers_or_person_keys_and_retain_inactive_markers(bool withIdentifiers)
    {
        var client = Client();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var sample = await db.People.FirstAsync();
        var name = $"Same name {Guid.NewGuid():N}";
        var duplicates = Enumerable.Range(0, 3).Select(n => new Person
        {
            DisplayName = n == 1 ? name.ToUpperInvariant() : name, IsActive = n != 2,
            ExternalIds = withIdentifiers ? $"leader-{n}@example.test" : n == 1 ? " " : null,
            Location = sample.Location, ResourceTypeId = sample.ResourceTypeId, SeniorityId = sample.SeniorityId,
            ResourcingClassId = sample.ResourcingClassId, BusinessUnitId = sample.BusinessUnitId
        }).ToArray();
        var unique = new Person { DisplayName = $"Unique leader {Guid.NewGuid():N}", ExternalIds = "unique@example.test", Location = sample.Location, ResourceTypeId = sample.ResourceTypeId, SeniorityId = sample.SeniorityId, ResourcingClassId = sample.ResourcingClassId, BusinessUnitId = sample.BusinessUnitId };
        db.People.AddRange(duplicates.Append(unique));
        var pod = new Pod { Name = $"Duplicate leaders {Guid.NewGuid():N}", BusinessUnitId = sample.BusinessUnitId, ScrumMaster = duplicates[2], ProductManager = duplicates[2], EngineeringLeader = duplicates[2] };
        db.Pods.Add(pod);
        await db.SaveChangesAsync();
        var edit = $"/Admin/Pods/Edit/{pod.Id}";
        var invalid = await Post(client, edit, edit, ("Name", ""), ("BusinessUnitId", pod.BusinessUnitId.ToString()), ("ScrumMasterId", duplicates[2].Id.ToString()), ("ProductManagerId", duplicates[2].Id.ToString()), ("EngineeringLeaderId", duplicates[2].Id.ToString()));
        foreach (var (html, creating) in new[]
        {
            (await client.GetStringAsync("/Admin/Pods/Create"), true),
            (await client.GetStringAsync(edit), false),
            (await invalid.Content.ReadAsStringAsync(), false)
        })
        {
            foreach (var field in new[] { nameof(Pod.ScrumMasterId), nameof(Pod.ProductManagerId), nameof(Pod.EngineeringLeaderId) })
            {
                var select = Regex.Match(WebUtility.HtmlDecode(html), $"<select[^>]*id=\"{field}\"[^>]*>(.*?)</select>", RegexOptions.Singleline).Groups[1].Value;
                Assert.NotEmpty(select);
                foreach (var person in duplicates.Where(p => !creating || p.IsActive))
                {
                    var identifier = withIdentifiers ? $"{person.ExternalIds}; Person #{person.Id}" : $"Person #{person.Id}";
                    var label = $"{person.DisplayName} ({identifier})" + (person.IsActive ? "" : " (inactive)");
                    Assert.Matches($"<option[^>]*value=\"{person.Id}\"[^>]*>{Regex.Escape(label)}</option>", select);
                }
                Assert.Matches($"<option[^>]*value=\"{unique.Id}\"[^>]*>{Regex.Escape(unique.DisplayName)}</option>", select);
                if (creating) Assert.DoesNotContain($"value=\"{duplicates[2].Id}\"", select);
                Assert.Contains(">None</option>", select);
            }
        }
    }

    [Fact]
    public async Task Leaders_can_be_nonmembers_and_save_retain_inactive_clear_and_audit_each_role()
    {
        var client = Client();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var sample = await db.People.FirstAsync();
        var leaders = Enumerable.Range(0, 3).Select(n => new Person
        {
            DisplayName = $"Leader {n} {Guid.NewGuid():N}", Location = sample.Location,
            ResourceTypeId = sample.ResourceTypeId, SeniorityId = sample.SeniorityId,
            ResourcingClassId = sample.ResourcingClassId, BusinessUnitId = sample.BusinessUnitId
        }).ToArray();
        db.People.AddRange(leaders);
        await db.SaveChangesAsync();
        var fields = new[] { nameof(Pod.ScrumMasterId), nameof(Pod.ProductManagerId), nameof(Pod.EngineeringLeaderId) };
        var name = $"Leadership {Guid.NewGuid():N}";
        var common = new[] { ("Name", name), ("BusinessUnitId", sample.BusinessUnitId.ToString()), ("IsActive", "true") };
        var selected = fields.Select((field, n) => (field, leaders[n].Id.ToString())).ToArray();
        var create = "/Admin/Pods/Create";
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, create, create, common.Concat(selected).ToArray())).StatusCode);
        var pod = await db.Pods.SingleAsync(p => p.Name == name);
        Assert.Empty(await db.PodMembers.Where(m => m.PodId == pod.Id).ToListAsync());
        Assert.Equal(leaders.Select(p => (int?)p.Id), new[] { pod.ScrumMasterId, pod.ProductManagerId, pod.EngineeringLeaderId });
        var created = await db.AuditEvents.SingleAsync(a => a.Entity == nameof(Pod) && a.EntityId == pod.Id.ToString());
        using (var audit = JsonDocument.Parse(created.DiffJson!))
            for (var n = 0; n < fields.Length; n++) Assert.Equal(leaders[n].Id, audit.RootElement.GetProperty("After").GetProperty(fields[n]).GetInt32());

        foreach (var leader in leaders) leader.IsActive = false;
        await db.SaveChangesAsync();
        var edit = $"/Admin/Pods/Edit/{pod.Id}";
        var html = WebUtility.HtmlDecode(await client.GetStringAsync(edit));
        foreach (var leader in leaders) Assert.Contains(leader.DisplayName + " (inactive)", html);
        var invalid = await Post(client, edit, edit, common.Concat(selected).Select(f => f.Item1 == "Name" ? ("Name", "") : f).ToArray());
        Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
        foreach (var leader in leaders) Assert.Contains(leader.DisplayName + " (inactive)", WebUtility.HtmlDecode(await invalid.Content.ReadAsStringAsync()));
        var invalidClear = await Post(client, edit, edit, ("Name", ""), ("BusinessUnitId", sample.BusinessUnitId.ToString()), ("ScrumMasterId", ""), ("ProductManagerId", ""), ("EngineeringLeaderId", ""));
        foreach (var leader in leaders) Assert.Contains(leader.DisplayName + " (inactive)", WebUtility.HtmlDecode(await invalidClear.Content.ReadAsStringAsync()));
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, edit, edit, common.Concat(selected).ToArray())).StatusCode);
        await db.Entry(pod).ReloadAsync();
        Assert.Equal(leaders.Select(p => (int?)p.Id), new[] { pod.ScrumMasterId, pod.ProductManagerId, pod.EngineeringLeaderId });

        var before = await db.AuditEvents.CountAsync(a => a.Entity == nameof(Pod) && a.EntityId == pod.Id.ToString());
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, edit, edit, common.Concat(fields.Select(f => (f, ""))).ToArray())).StatusCode);
        await db.Entry(pod).ReloadAsync();
        Assert.All(new[] { pod.ScrumMasterId, pod.ProductManagerId, pod.EngineeringLeaderId }, id => Assert.Null(id));
        var events = await db.AuditEvents.Where(a => a.Entity == nameof(Pod) && a.EntityId == pod.Id.ToString()).OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(before + 1, events.Count);
        using var cleared = JsonDocument.Parse(events[^1].DiffJson!);
        for (var n = 0; n < fields.Length; n++)
        {
            Assert.Equal(leaders[n].Id, cleared.RootElement.GetProperty("Before").GetProperty(fields[n]).GetInt32());
            Assert.Equal(JsonValueKind.Null, cleared.RootElement.GetProperty("After").GetProperty(fields[n]).ValueKind);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Leadership_rejects_missing_or_newly_assigned_inactive_people_without_writes(bool inactive)
    {
        var client = Client();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var sample = await db.People.FirstAsync();
        var leader = new Person { DisplayName = $"Inactive leader {Guid.NewGuid():N}", IsActive = false, Location = sample.Location, ResourceTypeId = sample.ResourceTypeId, SeniorityId = sample.SeniorityId, ResourcingClassId = sample.ResourcingClassId, BusinessUnitId = sample.BusinessUnitId };
        db.People.Add(leader);
        var pod = new Pod { Name = $"Invalid leader {Guid.NewGuid():N}", BusinessUnitId = sample.BusinessUnitId };
        db.Pods.Add(pod);
        await db.SaveChangesAsync();
        var value = (inactive ? leader.Id : int.MaxValue).ToString();
        foreach (var path in new[] { "/Admin/Pods/Create", $"/Admin/Pods/Edit/{pod.Id}" })
        {
            var response = await Post(client, path, path, ("Name", pod.Name + " changed"), ("BusinessUnitId", pod.BusinessUnitId.ToString()), ("ScrumMasterId", value), ("ProductManagerId", value), ("EngineeringLeaderId", value));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("Choose an active roster person", await response.Content.ReadAsStringAsync());
        }
        await db.Entry(pod).ReloadAsync();
        Assert.All(new[] { pod.ScrumMasterId, pod.ProductManagerId, pod.EngineeringLeaderId }, id => Assert.Null(id));
        Assert.False(await db.Pods.AnyAsync(p => p.Name == pod.Name + " changed"));
        Assert.False(await db.AuditEvents.AnyAsync(a => a.Entity == nameof(Pod) && a.EntityId == pod.Id.ToString()));
    }

    [Fact]
    public async Task Deleting_a_leadership_only_person_through_admin_nulls_all_roles()
    {
        var client = Client();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var sample = await db.People.FirstAsync();
        var leader = new Person { DisplayName = $"Deleted leader {Guid.NewGuid():N}", Location = sample.Location, ResourceTypeId = sample.ResourceTypeId, SeniorityId = sample.SeniorityId, ResourcingClassId = sample.ResourcingClassId, BusinessUnitId = sample.BusinessUnitId };
        var pod = new Pod { Name = $"Deleted leadership {Guid.NewGuid():N}", BusinessUnitId = sample.BusinessUnitId, ScrumMaster = leader, ProductManager = leader, EngineeringLeader = leader };
        db.Pods.Add(pod);
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, "/Admin/People", $"/Admin/People/Delete/{leader.Id}")).StatusCode);
        db.ChangeTracker.Clear();
        Assert.False(await db.People.AnyAsync(p => p.Id == leader.Id));
        pod = await db.Pods.SingleAsync(p => p.Id == pod.Id);
        Assert.All(new[] { pod.ScrumMasterId, pod.ProductManagerId, pod.EngineeringLeaderId }, id => Assert.Null(id));
    }

    private HttpClient Client() => factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static async Task<HttpResponseMessage> Post(HttpClient client, string page, string action, params (string Key, string Value)[] fields)
    {
        var html = await client.GetStringAsync(page);
        return await PostForm(client, html, action, fields);
    }

    private static async Task<HttpResponseMessage> PostForm(HttpClient client, string html, string action, params (string Key, string Value)[] fields)
    {
        var originals = Regex.Matches(html, "<input[^>]*>").Select(input =>
            (Key: WebUtility.HtmlDecode(Regex.Match(input.Value, "name=\"([^\"]+)\"").Groups[1].Value), Value: WebUtility.HtmlDecode(Regex.Match(input.Value, "value=\"([^\"]*)\"").Groups[1].Value)))
            .Where(input => input.Key.StartsWith("OriginalLeaderIds[", StringComparison.Ordinal) && fields.All(f => f.Key != input.Key));
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(token);
        return await client.PostAsync(action, new FormUrlEncodedContent(fields.Concat(originals).Select(f => new KeyValuePair<string, string>(f.Key, f.Value)).Append(new("__RequestVerificationToken", WebUtility.HtmlDecode(token)))));
    }

    [Fact]
    public async Task Admin_catalogs_validate_names_and_audit_membership_and_app_changes()
    {
        var client = Client();
        foreach (var page in new[] { "/Admin/Applications", "/Admin/Pods", "/Admin/Pods/Create" })
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(page)).StatusCode);
        var name = "App " + Guid.NewGuid().ToString("N");
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, "/Admin/Applications/Create", "/Admin/Applications/Create", ("Name", name), ("IsActive", "true"))).StatusCode);
        var duplicate = await Post(client, "/Admin/Applications/Create", "/Admin/Applications/Create", ("Name", name.ToLowerInvariant()));
        Assert.Contains("already exists", await duplicate.Content.ReadAsStringAsync());
        Assert.Contains("required", await (await Post(client, "/Admin/Applications/Create", "/Admin/Applications/Create", ("Name", ""))).Content.ReadAsStringAsync());
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var app = await db.Applications.SingleAsync(a => a.Name == name);
        var person = await db.People.FirstAsync(p => p.IsActive);
        var podName = "Pod " + Guid.NewGuid().ToString("N");
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, "/Admin/Pods/Create", "/Admin/Pods/Create", ("Name", podName), ("BusinessUnitId", person.BusinessUnitId.ToString()), ("IsActive", "true"), ("PersonIds", person.Id.ToString()), ("ApplicationIds", app.Id.ToString()))).StatusCode);
        var pod = await db.Pods.SingleAsync(p => p.Name == podName);
        Assert.True(await db.PodMembers.AnyAsync(m => m.PodId == pod.Id && m.PersonId == person.Id));
        Assert.True(await db.PodApplications.AnyAsync(a => a.PodId == pod.Id && a.ApplicationId == app.Id));
        Assert.Contains("PersonIds", (await db.AuditEvents.SingleAsync(a => a.Entity == nameof(Pod) && a.EntityId == pod.Id.ToString())).DiffJson);
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, $"/Admin/Pods/Edit/{pod.Id}", $"/Admin/Pods/Edit/{pod.Id}", ("Name", podName), ("BusinessUnitId", person.BusinessUnitId.ToString()), ("IsActive", "true"))).StatusCode);
        Assert.False(await db.PodMembers.AnyAsync(m => m.PodId == pod.Id));
        Assert.False(await db.PodApplications.AnyAsync(a => a.PodId == pod.Id));
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, "/Admin/Pods", $"/Admin/Pods/Delete/{pod.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, "/Admin/Applications", $"/Admin/Applications/Delete/{app.Id}")).StatusCode);
    }

    [Theory]
    [InlineData(";")]
    [InlineData(":")]
    public async Task Pod_create_and_edit_reject_csv_delimiters_without_saving_changes(string delimiter)
    {
        var client = Client();
        await client.GetAsync("/Admin/Pods");
        var name = "Safe " + Guid.NewGuid().ToString("N");
        var invalidName = name + delimiter + "invalid";
        int podId, buId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            buId = await db.BusinessUnits.Where(b => b.IsActive).Select(b => b.Id).FirstAsync();
            var pod = new Pod { Name = name, BusinessUnitId = buId };
            db.Pods.Add(pod);
            await db.SaveChangesAsync();
            podId = pod.Id;
        }
        foreach (var page in new[] { "/Admin/Pods/Create", $"/Admin/Pods/Edit/{podId}" })
        {
            var response = await Post(client, page, page, ("Name", invalidName), ("BusinessUnitId", buId.ToString()), ("IsActive", "true"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("Pod names cannot contain ';' or ':'", WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        }
        using var verification = factory.Services.CreateScope();
        var context = verification.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await context.Pods.AnyAsync(p => p.Name == invalidName));
        Assert.Equal(name, (await context.Pods.FindAsync(podId))!.Name);
        Assert.False(await context.AuditEvents.AnyAsync(a => a.Entity == nameof(Pod) && a.EntityId == podId.ToString()));
    }

    [Fact]
    public async Task Assign_and_resync_expand_across_business_units_skip_unpriced_and_preserve_manual_edits()
    {
        var client = Client();
        await client.GetAsync("/");
        int id, podId, phaseId, memberId, joinerId, appId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var rate = await db.RateCardEntries.Include(e => e.RateCard).FirstAsync(e => e.ResourcingClassId == ResourcingClass.InternalId);
            var bu = await db.BusinessUnits.FirstAsync();
            Person Person(string name, string? location = null) => new() { DisplayName = name, BusinessUnitId = bu.Id, ResourceTypeId = rate.ResourceTypeId, SeniorityId = rate.SeniorityId, Location = location ?? rate.Location, ResourcingClassId = rate.ResourcingClassId };
            var member = Person("Pod member"); var joiner = Person("Pod joiner"); var missing = Person("Unpriced member", "Unpriced location");
            db.People.Add(joiner);
            var app = new SoftwareApplication { Name = "Tagged " + Guid.NewGuid().ToString("N") };
            var pod = new Pod { Name = "Assign " + Guid.NewGuid().ToString("N"), BusinessUnitId = bu.Id, Members = [new() { Person = member }, new() { Person = missing }], Applications = [new() { SoftwareApplication = app }] };
            db.Pods.Add(pod);
            var initiative = new Initiative { Name = "Pod initiative", CreatedBy = "dev-user", BusinessUnit = new BusinessUnit { Name = "Other " + Guid.NewGuid().ToString("N") }, TargetStart = rate.RateCard!.EffectiveStart, Phases = [new Phase { Name = "Build", PlannedStart = rate.RateCard.EffectiveStart, PlannedEnd = rate.RateCard.EffectiveStart.AddDays(20) }] };
            db.Initiatives.Add(initiative);
            await db.SaveChangesAsync();
            id = initiative.Id; podId = pod.Id; phaseId = initiative.Phases.Single().Id; memberId = member.Id; joinerId = joiner.Id; appId = app.Id;
        }
        var page = $"/Initiatives/DevelopmentPods/{id}";
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, page, $"/Initiatives/UpdateApplications/{id}", ("applicationIds", appId.ToString()))).StatusCode);
        Assert.Contains("Assign ", await client.GetStringAsync(page));
        var invalid = await Post(client, page, $"/Initiatives/AssignPod/{id}", ("PodId", podId.ToString()), ("AllocationPercent", "100"));
        Assert.Equal(HttpStatusCode.Redirect, invalid.StatusCode);
        await Post(client, page, $"/Initiatives/AssignPod/{id}", ("PodId", podId.ToString()), ("PhaseIds", phaseId.ToString()), ("AllocationPercent", "not-a-number"));
        using (var scope = factory.Services.CreateScope())
            Assert.False(await scope.ServiceProvider.GetRequiredService<AppDbContext>().InitiativeAllocations.AnyAsync(a => a.InitiativeId == id));
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, page, $"/Initiatives/AssignPod/{id}", ("PodId", podId.ToString()), ("PhaseIds", phaseId.ToString()), ("AllocationPercent", "50"))).StatusCode);
        Assert.Contains("Unpriced member", await client.GetStringAsync($"/Initiatives/Details/{id}"));
        int allocationId;
        (string Key, string Value)[] edit;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var seat = await db.InitiativeAllocations.Include(a => a.People).SingleAsync(a => a.InitiativeId == id);
            allocationId = seat.Id;
            Assert.Equal(memberId, seat.PersonIds.Single()); Assert.Equal(50, seat.AllocationPercent); Assert.Equal(podId, seat.PodId);
            Assert.NotEqual((await db.Initiatives.FindAsync(id))!.BusinessUnitId, seat.BusinessUnitId);
            edit = [("PhaseId", phaseId.ToString()), ("BusinessUnitId", seat.BusinessUnitId.ToString()), ("ResourceTypeId", seat.ResourceTypeId.ToString()), ("SeniorityId", seat.SeniorityId.ToString()), ("Location", seat.Location), ("ResourcingClassId", seat.ResourcingClassId.ToString()), ("PersonIds", memberId.ToString()), ("Quantity", "1"), ("EstimatedHours", "23"), ("CapexPercent", "17")];
            db.PodMembers.Add(new PodMember { PodId = podId, PersonId = joinerId });
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, $"/Initiatives/EditAllocation/{allocationId}", $"/Initiatives/EditAllocation/{allocationId}", edit)).StatusCode);
        Assert.Contains("table-light", await client.GetStringAsync($"/Initiatives/Details/{id}?groupBy=pod"));
        var preview = $"/Initiatives/ResyncPod/{id}?podId={podId}";
        var html = await client.GetStringAsync(preview);
        Assert.Contains("Seats to add (1)", html); Assert.Contains("Pod joiner", html);
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, preview, $"/Initiatives/ConfirmResyncPod/{id}", ("podId", podId.ToString()))).StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var seat = await db.InitiativeAllocations.FindAsync(allocationId);
            Assert.Equal(23, seat!.EstimatedHours); Assert.Equal(17, seat.CapexPercent);
            Assert.Equal(2, await db.InitiativeAllocations.CountAsync(a => a.InitiativeId == id));
            db.PodMembers.Remove(await db.PodMembers.SingleAsync(m => m.PodId == podId && m.PersonId == memberId));
            await db.SaveChangesAsync();
        }
        Assert.Contains("Seats to remove (1)", await client.GetStringAsync(preview));
        await Post(client, preview, $"/Initiatives/ConfirmResyncPod/{id}", ("podId", podId.ToString()));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(1, await db.InitiativeAllocations.CountAsync(a => a.InitiativeId == id));
            var initiative = (await db.Initiatives.FindAsync(id))!;
            initiative.Status = InitiativeStatus.Active;
            await db.SaveChangesAsync();
        }
        var locked = await Post(client, $"/Initiatives/Details/{id}", $"/Initiatives/AssignPod/{id}", ("PodId", podId.ToString()), ("PhaseIds", phaseId.ToString()), ("AllocationPercent", "100"));
        Assert.Equal(HttpStatusCode.Redirect, locked.StatusCode);
        Assert.Contains("Scope is locked", await client.GetStringAsync($"/Initiatives/Details/{id}"));
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync(preview)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, $"/Initiatives/Details/{id}", $"/Initiatives/ConfirmResyncPod/{id}", ("podId", podId.ToString()))).StatusCode);
    }

    [Fact]
    public async Task Viewer_cannot_manage_catalogs_or_assign_pods()
    {
        await using var viewer = new ViewerOnlyFactory();
        var client = viewer.CreateClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/Admin/Pods")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/Admin/Applications")).StatusCode);
        foreach (var page in new[] { "/Admin/Platforms", "/Admin/Platforms/Create", "/Admin/Platforms/Edit/1", "/Admin/Applications/Create", "/Admin/Applications/Edit/1" })
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(page)).StatusCode);
        int id;
        using (var scope = viewer.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var initiative = new Initiative { Name = "Viewer pod test", CreatedBy = "other", BusinessUnitId = (await db.BusinessUnits.FirstAsync()).Id };
            db.Initiatives.Add(initiative);
            await db.SaveChangesAsync();
            id = initiative.Id;
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(client, $"/Initiatives/Details/{id}", $"/Initiatives/AssignPod/{id}", ("PodId", "1"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(client, $"/Initiatives/Details/{id}", $"/Initiatives/ConfirmResyncPod/{id}", ("podId", "1"))).StatusCode);
    }
}
