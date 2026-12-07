using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InitiativeScoping.Integration.Tests;

public class PersonPodsTests(WebAppFactory factory) : IClassFixture<WebAppFactory>
{
    [Fact]
    public async Task Person_create_and_edit_add_remove_retain_percentages_and_audit_pod_memberships()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await client.GetAsync("/");
        var name = "Person pods " + Guid.NewGuid().ToString("N");
        List<KeyValuePair<string, string>> fields;
        Pod[] pods;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var template = await db.People.FirstAsync();
            fields = new Dictionary<string, string>
            {
                ["DisplayName"] = name, ["ResourceTypeId"] = template.ResourceTypeId.ToString(),
                ["BusinessUnitId"] = template.BusinessUnitId.ToString(), ["SeniorityId"] = template.SeniorityId.ToString(),
                ["Location"] = template.Location, ["ResourcingClassId"] = template.ResourcingClassId.ToString(), ["IsActive"] = "true"
            }.ToList();
            pods = Enumerable.Range(0, 5).Select(i => new Pod { Name = $"{name} pod {i}", BusinessUnitId = template.BusinessUnitId, IsActive = i != 2 && i != 3 }).ToArray();
            db.Pods.AddRange(pods);
            await db.SaveChangesAsync();
        }
        var create = "/Admin/People/Create";
        var createHtml = await client.GetStringAsync(create);
        Assert.Contains(pods[0].Name, createHtml);
        Assert.DoesNotContain(pods[3].Name, createHtml);
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, create, fields, pods[0].Id, pods[1].Id)).StatusCode);
        var created = await client.GetStringAsync("/Admin/People");
        Assert.Contains("200% total membership across pods (over 100%).", created);
        Assert.Contains("Adjust membership % on the pod pages.", created);
        int personId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            personId = (await db.People.SingleAsync(p => p.DisplayName == name)).Id;
            var members = await db.PodMembers.Where(m => m.PersonId == personId).OrderBy(m => m.PodId).ToListAsync();
            Assert.Equal(2, members.Count);
            Assert.All(members, m => Assert.Equal(100, m.MembershipPercent));
            var current = await client.GetStringAsync($"/Admin/People/Edit/{personId}");
            Assert.Contains("200% total membership across pods (over 100%).", current);
            Assert.Contains("alert alert-warning", current);
            members.Single(m => m.PodId == pods[0].Id).MembershipPercent = 40;
            members.Single(m => m.PodId == pods[1].Id).MembershipPercent = 60;
            db.PodMembers.Add(new PodMember { PodId = pods[2].Id, PersonId = personId, MembershipPercent = 37.5m });
            await db.SaveChangesAsync();
        }
        var edit = $"/Admin/People/Edit/{personId}";
        var html = await client.GetStringAsync(edit);
        Assert.Contains(pods[2].Name, html);
        Assert.Contains("(inactive)", html);
        Assert.Contains("value=\"37.5\"", PercentInput(html, pods[2].Id));
        Assert.Contains("137.5% total membership across pods (over 100%).", html);
        Assert.DoesNotContain(pods[3].Name, html);
        Assert.Matches($"name=\"PodIds\" value=\"{pods[2].Id}\" checked", html);
        var invalid = await Post(client, edit, fields, pods[0].Id, pods[3].Id);
        Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
        Assert.Contains("Choose active pods", await invalid.Content.ReadAsStringAsync());
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(3, await db.PodMembers.CountAsync(m => m.PersonId == personId));
        }
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, edit, fields, pods[0].Id, pods[2].Id, pods[4].Id, pods[4].Id)).StatusCode);
        Assert.Contains("177.5% total membership across pods (over 100%).", await client.GetStringAsync("/Admin/People"));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var members = await db.PodMembers.Where(m => m.PersonId == personId).ToDictionaryAsync(m => m.PodId);
            Assert.Equal(3, members.Count);
            Assert.Equal(40, members[pods[0].Id].MembershipPercent);
            Assert.Equal(37.5m, members[pods[2].Id].MembershipPercent);
            Assert.Equal(100, members[pods[4].Id].MembershipPercent);
            Assert.False(members.ContainsKey(pods[1].Id));
            var events = await db.AuditEvents.Where(a => a.Entity == nameof(Pod)).OrderBy(a => a.Id).ToListAsync();
            var removed = events.Last(a => a.EntityId == pods[1].Id.ToString());
            using var diff = JsonDocument.Parse(removed.DiffJson!);
            Assert.Equal("PersonMembership", diff.RootElement.GetProperty("Operation").GetString());
            Assert.Equal(60, diff.RootElement.GetProperty("Before").GetProperty("Memberships")[0].GetProperty("MembershipPercent").GetDecimal());
            Assert.Equal(0, diff.RootElement.GetProperty("After").GetProperty("Memberships").GetArrayLength());
            var added = events.Single(a => a.EntityId == pods[4].Id.ToString());
            using var addition = JsonDocument.Parse(added.DiffJson!);
            Assert.Equal(100, addition.RootElement.GetProperty("After").GetProperty("Memberships")[0].GetProperty("MembershipPercent").GetDecimal());
            Assert.Single(events.Where(a => a.EntityId == pods[0].Id.ToString()));
            Assert.DoesNotContain(events, a => a.EntityId == pods[2].Id.ToString());
        }
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, edit, fields, pods[4].Id)).StatusCode);
        Assert.DoesNotContain("over 100%", await client.GetStringAsync("/Admin/People"));
        var withinLimit = await client.GetStringAsync(edit);
        Assert.Contains("100% total membership across pods.", withinLimit);
        Assert.DoesNotContain("alert alert-warning", withinLimit);
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, edit, fields)).StatusCode);
        Assert.DoesNotContain("over 100%", await client.GetStringAsync("/Admin/People"));
        var empty = await client.GetStringAsync(edit);
        Assert.Contains("0% total membership across pods.", empty);
        Assert.DoesNotContain("alert alert-warning", empty);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.False(await db.PodMembers.AnyAsync(m => m.PersonId == personId));
        }
    }

    [Fact]
    public async Task Invalid_create_cannot_add_inactive_or_unknown_pods_and_preserves_valid_selection()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await client.GetAsync("/");
        Pod active, inactive;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var bu = (await db.BusinessUnits.FirstAsync()).Id;
            active = new Pod { Name = "Valid " + Guid.NewGuid(), BusinessUnitId = bu };
            inactive = new Pod { Name = "Inactive " + Guid.NewGuid(), BusinessUnitId = bu, IsActive = false };
            db.Pods.AddRange(active, inactive);
            await db.SaveChangesAsync();
        }
        var response = await Post(client, "/Admin/People/Create", [], active.Id, inactive.Id, int.MaxValue);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Choose active pods", html);
        Assert.Matches($"name=\"PodIds\" value=\"{active.Id}\" checked", html);
        using var check = factory.Services.CreateScope();
        var context = check.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await context.PodMembers.AnyAsync(m => m.PodId == active.Id || m.PodId == inactive.Id));
    }

    [Fact]
    public async Task Custom_percentages_create_edit_audit_only_changes_and_leave_existing_allocations_untouched()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await client.GetAsync("/");
        var name = "Inline membership " + Guid.NewGuid().ToString("N");
        List<KeyValuePair<string, string>> fields;
        Pod first, second;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var template = await db.People.FirstAsync();
            fields = PersonFields(template, name);
            first = new Pod { Name = name + " first", BusinessUnitId = template.BusinessUnitId };
            second = new Pod { Name = name + " second", BusinessUnitId = template.BusinessUnitId };
            db.Pods.AddRange(first, second);
            await db.SaveChangesAsync();
        }
        var createFields = fields.Concat(new Dictionary<string, string>
        {
            [$"PodMembershipPercents[{first.Id}]"] = "33.33",
            [$"PodMembershipPercents[{second.Id}]"] = "25.5"
        }).ToList();
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, "/Admin/People/Create", createFields, first.Id, second.Id)).StatusCode);
        int personId, seatId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var person = await db.People.SingleAsync(p => p.DisplayName == name);
            personId = person.Id;
            var memberships = await db.PodMembers.Where(m => m.PersonId == personId).ToDictionaryAsync(m => m.PodId);
            Assert.Equal(33.33m, memberships[first.Id].MembershipPercent);
            Assert.Equal(25.5m, memberships[second.Id].MembershipPercent);
            (await db.Pods.FindAsync(second.Id))!.IsActive = false;
            var initiative = new Initiative { Name = name, BusinessUnitId = person.BusinessUnitId, CreatedBy = "dev-user", TargetStart = new DateOnly(2026, 1, 1) };
            var phase = new Phase { Name = "Build", Initiative = initiative, PlannedStart = initiative.TargetStart, PlannedEnd = initiative.TargetStart.AddDays(4) };
            var seat = new InitiativeAllocation
            {
                Initiative = initiative, Phase = phase, ResourceTypeId = person.ResourceTypeId,
                SeniorityId = person.SeniorityId, BusinessUnitId = person.BusinessUnitId,
                Location = person.Location, ResourcingClassId = person.ResourcingClassId,
                PodId = first.Id, PodAllocationPercent = 50, PodMembershipPercent = 33.33m,
                AllocationPercent = 16.67m, PodWrittenAllocationPercent = 16.67m,
                EstimatedHours = 6.67m, PodWrittenEstimatedHours = 6.67m,
                People = [new InitiativeAllocationPerson { PersonId = personId }]
            };
            db.InitiativeAllocations.Add(seat);
            await db.SaveChangesAsync();
            seatId = seat.Id;
        }
        var edit = $"/Admin/People/Edit/{personId}";
        var html = await client.GetStringAsync(edit);
        Assert.Contains("value=\"33.33\"", PercentInput(html, first.Id));
        Assert.Contains("value=\"25.5\"", PercentInput(html, second.Id));
        Assert.Contains("(inactive)", html);
        Assert.Contains("58.83% total membership across pods.", html);
        var editFields = fields.Concat(new Dictionary<string, string>
        {
            [$"OriginalPodMembershipPercents[{first.Id}]"] = "33.33",
            [$"OriginalPodMembershipPercents[{second.Id}]"] = "25.5",
            [$"PodMembershipPercents[{first.Id}]"] = "65.25",
            [$"PodMembershipPercents[{second.Id}]"] = "40"
        }).ToList();
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, edit, editFields, first.Id, second.Id)).StatusCode);
        Assert.Contains("105.25% total membership across pods (over 100%).", await client.GetStringAsync("/Admin/People"));
        Assert.Contains("105.25% total membership across pods (over 100%).", await client.GetStringAsync(edit));
        int auditCount;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var memberships = await db.PodMembers.Where(m => m.PersonId == personId).ToDictionaryAsync(m => m.PodId);
            Assert.Equal(65.25m, memberships[first.Id].MembershipPercent);
            Assert.Equal(40m, memberships[second.Id].MembershipPercent);
            var seat = (await db.InitiativeAllocations.FindAsync(seatId))!;
            Assert.Equal(16.67m, seat.AllocationPercent);
            Assert.Equal(16.67m, seat.PodWrittenAllocationPercent);
            Assert.Equal(6.67m, seat.EstimatedHours);
            Assert.Equal(6.67m, seat.PodWrittenEstimatedHours);
            Assert.Equal(33.33m, seat.PodMembershipPercent);
            Assert.Equal(50m, seat.PodAllocationPercent);
            var events = await db.AuditEvents.Where(a => a.Entity == nameof(Pod) && (a.EntityId == first.Id.ToString() || a.EntityId == second.Id.ToString())).OrderBy(a => a.Id).ToListAsync();
            auditCount = events.Count;
            Assert.Equal(4, auditCount);
            using var diff = JsonDocument.Parse(events.Last(a => a.EntityId == first.Id.ToString()).DiffJson!);
            Assert.Equal(33.33m, diff.RootElement.GetProperty("Before").GetProperty("Memberships")[0].GetProperty("MembershipPercent").GetDecimal());
            Assert.Equal(65.25m, diff.RootElement.GetProperty("After").GetProperty("Memberships")[0].GetProperty("MembershipPercent").GetDecimal());
        }
        var unchangedFields = fields.Concat(new Dictionary<string, string>
        {
            [$"OriginalPodMembershipPercents[{first.Id}]"] = "65.25",
            [$"OriginalPodMembershipPercents[{second.Id}]"] = "40",
            [$"PodMembershipPercents[{first.Id}]"] = "65.250",
            [$"PodMembershipPercents[{second.Id}]"] = "40.00"
        }).ToList();
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, edit, unchangedFields, first.Id, second.Id)).StatusCode);
        using var check = factory.Services.CreateScope();
        Assert.Equal(auditCount, await check.ServiceProvider.GetRequiredService<AppDbContext>().AuditEvents.CountAsync(a => a.Entity == nameof(Pod) && (a.EntityId == first.Id.ToString() || a.EntityId == second.Id.ToString())));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("0.99")]
    [InlineData("-1")]
    [InlineData("100.01")]
    [InlineData("33.333")]
    [InlineData("")]
    [InlineData("not-a-number")]
    public async Task Invalid_percentages_preserve_checked_state_filters_and_entered_values_without_saving(string value)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await client.GetAsync("/");
        var name = "Invalid percentage " + Guid.NewGuid().ToString("N");
        Person person;
        Pod active, inactive;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var template = await db.People.FirstAsync();
            person = new Person { DisplayName = name, ResourceTypeId = template.ResourceTypeId, BusinessUnitId = template.BusinessUnitId, SeniorityId = template.SeniorityId, Location = template.Location, ResourcingClassId = template.ResourcingClassId };
            active = new Pod { Name = name + " active", BusinessUnitId = person.BusinessUnitId, Members = [new PodMember { Person = person, MembershipPercent = 36.5m }] };
            inactive = new Pod { Name = name + " inactive", BusinessUnitId = person.BusinessUnitId, IsActive = false, Members = [new PodMember { Person = person, MembershipPercent = 10.25m }] };
            db.Pods.AddRange(active, inactive);
            await db.SaveChangesAsync();
        }
        foreach (var isEdit in new[] { false, true })
        {
            var fields = PersonFields(person, isEdit ? name + " changed" : name + " create");
            fields.Add(new($"PodMembershipPercents[{active.Id}]", value));
            fields.Add(new("PodFilter", "no-matching-pod"));
            fields.Add(new("PodsAssignedOnly", "true"));
            if (isEdit) fields.Add(new($"PodMembershipPercents[{inactive.Id}]", "10.25"));
            var page = isEdit ? $"/Admin/People/Edit/{person.Id}" : "/Admin/People/Create";
            var response = await Post(client, page, fields, isEdit ? [active.Id, inactive.Id] : [active.Id]);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var html = await response.Content.ReadAsStringAsync();
            Assert.Contains("field-validation-error", html);
            var summary = Regex.Match(html, "<div(?=[^>]*data-person-validation-summary)[^>]*>([\\s\\S]*?)</div>").Value;
            Assert.Contains("validation-summary-errors", summary);
            Assert.Contains("<li>", summary);
            Assert.Contains($"value=\"{value}\"", PercentInput(html, active.Id));
            Assert.Matches($"name=\"PodIds\" value=\"{active.Id}\" checked", html);
            Assert.Matches("<input(?=[^>]*name=\"PodFilter\")(?=[^>]*value=\"no-matching-pod\")[^>]*>", html);
            Assert.Matches("<input(?=[^>]*name=\"PodsAssignedOnly\")(?=[^>]*checked)[^>]*>", html);
            if (isEdit)
            {
                Assert.Matches($"name=\"PodIds\" value=\"{inactive.Id}\" checked", html);
                Assert.Contains("value=\"10.25\"", PercentInput(html, inactive.Id));
            }
        }
        using var check = factory.Services.CreateScope();
        var context = check.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(name, (await context.People.FindAsync(person.Id))!.DisplayName);
        Assert.False(await context.People.AnyAsync(p => p.DisplayName == name + " create"));
        Assert.Equal(36.5m, (await context.PodMembers.FindAsync(active.Id, person.Id))!.MembershipPercent);
        Assert.False(await context.AuditEvents.AnyAsync(a => a.Entity == nameof(Pod) && a.EntityId == active.Id.ToString()));
    }

    [Fact]
    public async Task Stale_unchanged_percent_preserves_latest_value_and_stale_edits_conflict_without_saving()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await client.GetAsync("/");
        Person person;
        Pod pod;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var template = await db.People.FirstAsync();
            person = new Person { DisplayName = "Stale " + Guid.NewGuid(), ResourceTypeId = template.ResourceTypeId, BusinessUnitId = template.BusinessUnitId, SeniorityId = template.SeniorityId, Location = template.Location, ResourcingClassId = template.ResourcingClassId };
            pod = new Pod { Name = person.DisplayName, BusinessUnitId = person.BusinessUnitId, Members = [new PodMember { Person = person, MembershipPercent = 40 }] };
            db.Pods.Add(pod);
            await db.SaveChangesAsync();
        }
        var page = $"/Admin/People/Edit/{person.Id}";
        Assert.Matches($"<input(?=[^>]*name=\"OriginalPodMembershipPercents\\[{pod.Id}\\]\")(?=[^>]*value=\"40(?:\\.0+)?\")[^>]*>", await client.GetStringAsync(page));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.PodMembers.FindAsync(pod.Id, person.Id))!.MembershipPercent = 60;
            await db.SaveChangesAsync();
        }
        var fields = PersonFields(person, person.DisplayName);
        fields.Add(new($"OriginalPodMembershipPercents[{pod.Id}]", "40"));
        fields.Add(new($"PodMembershipPercents[{pod.Id}]", "40"));
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, page, fields, pod.Id)).StatusCode);
        fields.RemoveAll(f => f.Key == $"PodMembershipPercents[{pod.Id}]");
        fields.Add(new($"PodMembershipPercents[{pod.Id}]", "50"));
        fields.RemoveAll(f => f.Key == "DisplayName");
        fields.Add(new("DisplayName", person.DisplayName + " changed"));
        var response = await Post(client, page, fields, pod.Id);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("changed elsewhere", html);
        Assert.Contains("value=\"50\"", PercentInput(html, pod.Id));
        using var check = factory.Services.CreateScope();
        var context = check.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(60, (await context.PodMembers.FindAsync(pod.Id, person.Id))!.MembershipPercent);
        Assert.Equal(person.DisplayName, (await context.People.FindAsync(person.Id))!.DisplayName);
        Assert.False(await context.AuditEvents.AnyAsync(a => a.Entity == nameof(Pod) && a.EntityId == pod.Id.ToString()));
    }

    private static List<KeyValuePair<string, string>> PersonFields(Person template, string name) => new Dictionary<string, string>
    {
        ["DisplayName"] = name, ["ResourceTypeId"] = template.ResourceTypeId.ToString(),
        ["BusinessUnitId"] = template.BusinessUnitId.ToString(), ["SeniorityId"] = template.SeniorityId.ToString(),
        ["Location"] = template.Location, ["ResourcingClassId"] = template.ResourcingClassId.ToString(), ["IsActive"] = "true"
    }.ToList();

    private static async Task<HttpResponseMessage> Post(HttpClient client, string page, List<KeyValuePair<string, string>> fields, params int[] podIds)
    {
        var html = await client.GetStringAsync(page);
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(token);
        return await client.PostAsync(page, new FormUrlEncodedContent(fields
            .Concat(podIds.Select(id => new KeyValuePair<string, string>("PodIds", id.ToString())))
            .Append(new("__RequestVerificationToken", WebUtility.HtmlDecode(token)))));
    }

    private static string PercentInput(string html, int podId) =>
        Regex.Match(html, $"<input(?=[^>]*name=\"PodMembershipPercents\\[{podId}\\]\")[^>]*>").Value;
}
