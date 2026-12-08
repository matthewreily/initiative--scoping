using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Domain.Enums;
using InitiativeScoping.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InitiativeScoping.Integration.Tests;

public class ContributorHomeTests
{
    [Fact]
    public async Task Home_lists_only_my_live_initiatives_by_latest_activity_and_links_to_uncapped_list()
    {
        await using var f = new NoRoleFactory();
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.UserAccounts.Add(new UserAccount { ObjectId = f.UserId, Email = f.Email!, DisplayName = "Contributor", Role = AppRole.User, Status = UserAccountStatus.Active });
        var bu = await db.BusinessUnits.FirstAsync();
        var now = DateTimeOffset.UtcNow;
        var items = Enumerable.Range(0, 10).Select(n => new Initiative { Name = $"My work {n:D2}", BusinessUnitId = bu.Id, CreatedBy = "another", CreatedAt = now.AddDays(-n - 1), Members = [new() { UserId = f.UserId, Role = n == 0 ? InitiativeMemberRole.Owner : InitiativeMemberRole.Contributor }] }).ToList();
        db.Initiatives.AddRange(items);
        db.Initiatives.Add(new Initiative { Name = "Owned not a member", BusinessUnitId = bu.Id, CreatedBy = f.UserId, CreatedAt = now.AddDays(-5) });
        db.Initiatives.Add(new Initiative { Name = "Not my work", BusinessUnitId = bu.Id, CreatedBy = "another", CreatedAt = now });
        await db.SaveChangesAsync();
        db.Initiatives.Add(new Initiative { Name = "Private scenario", ScenarioOfId = items[0].Id, BusinessUnitId = bu.Id, CreatedBy = f.UserId, CreatedAt = now });
        db.AuditEvents.Add(new AuditEvent { Entity = "InitiativeAllocation", EntityId = "999", Action = "Update", UserId = "another", At = now, DiffJson = $"{{\"After\":{{\"InitiativeId\":{items[7].Id}}}}}" });
        db.AuditEvents.Add(new AuditEvent { Entity = "Phase", EntityId = "999", Action = "Delete", UserId = "another", At = now.AddMinutes(1), DiffJson = $"{{\"Id\":{items[6].Id}}}" });
        db.AuditEvents.Add(new AuditEvent { Entity = "Phase", EntityId = "999", Action = "Delete", UserId = "another", At = now.AddMinutes(2), DiffJson = "not json" });
        db.AuditEvents.Add(new AuditEvent { Entity = "Phase", EntityId = "999", Action = "Delete", UserId = "another", At = now.AddMinutes(2), DiffJson = "{\"Id\":\"invalid\"}" });
        db.AuditEvents.Add(new AuditEvent { Entity = "Initiative", EntityId = items[9].Id.ToString(), Action = "Export", UserId = "another", At = now.AddMinutes(3) });
        await db.SaveChangesAsync();
        var client = f.CreateClient();
        var html = await client.GetStringAsync("/");
        Assert.Contains("My initiatives", html);
        Assert.Contains("Owned not a member", html);
        Assert.Contains("Create initiative", html);
        Assert.Contains("Continue planning", html);
        Assert.Contains("Owner", html);
        Assert.Contains("Contributor", html);
        Assert.Contains("Draft", html);
        Assert.Contains("mine=true", html);
        Assert.DoesNotContain("Not my work", html);
        Assert.DoesNotContain("Private scenario", html);
        Assert.DoesNotContain("My work 08", html);
        Assert.True(html.IndexOf("My work 06", StringComparison.Ordinal) < html.IndexOf("My work 07", StringComparison.Ordinal));
        Assert.True(html.IndexOf("My work 07", StringComparison.Ordinal) < html.IndexOf("My work 00", StringComparison.Ordinal));
        var full = await client.GetStringAsync("/Initiatives?mine=true");
        Assert.Contains("My work 09", full);
        Assert.DoesNotContain("Not my work", full);
    }

    [Theory]
    [InlineData(AppRole.User, true)]
    [InlineData(AppRole.Viewer, false)]
    public async Task Empty_home_explains_access_and_only_contributors_can_create(AppRole role, bool create)
    {
        await using var f = new NoRoleFactory();
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.UserAccounts.Add(new UserAccount { ObjectId = f.UserId, Email = f.Email!, DisplayName = "Member", Role = role, Status = UserAccountStatus.Active });
        await db.SaveChangesAsync();
        var html = await f.CreateClient().GetStringAsync("/");
        Assert.Contains("No initiatives yet", html);
        Assert.Contains("ask an initiative owner to add you", html);
        Assert.Equal(create, html.Contains(">Create initiative</a>", StringComparison.Ordinal));
        Assert.DoesNotContain("Getting started", html);
    }
}
