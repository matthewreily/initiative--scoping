using System.Diagnostics;
using System.Text.Json;
using InitiativeScoping.Application;
using InitiativeScoping.Application.Abstractions;
using InitiativeScoping.Application.Initiatives;
using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Domain.Enums;
using InitiativeScoping.Infrastructure.Persistence;
using InitiativeScoping.Web.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InitiativeScoping.Web.Controllers;

public class HomeController(AppDbContext db, ICurrentUser currentUser) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var model = new HomeViewModel
        {
            UserDisplayName = currentUser.DisplayName,
            IsAdmin = currentUser.IsInRole(AppRoles.Admin),
            CanCreate = InitiativeAccess.CanCreate(currentUser),
            MyInitiatives = currentUser.IsInRole(AppRoles.Admin) ? [] : await MyInitiativesAsync(ct),
            BusinessUnitCount = await db.BusinessUnits.CountAsync(ct),
            ResourceTypeCount = await db.ResourceTypes.CountAsync(ct),
            PublishedRateCardCount = await db.RateCards.CountAsync(r => r.Status == RateCardStatus.Published, ct),
            InitiativeCount = await db.Initiatives.CountAsync(i => i.ScenarioOfId == null, ct),
            SetupSteps = currentUser.IsInRole(AppRoles.Admin) ? await SetupStepsAsync(ct) : []
        };
        return View(model);
    }

    private async Task<IReadOnlyList<HomeInitiative>> MyInitiativesAsync(CancellationToken ct)
    {
        var initiatives = await db.Initiatives.AsNoTracking().Include(i => i.Members)
            .Where(i => i.ScenarioOfId == null && (i.CreatedBy == currentUser.UserId || i.Members.Any(m => m.UserId == currentUser.UserId)))
            .ToListAsync(ct);
        if (initiatives.Count == 0) return [];
        var updated = initiatives.ToDictionary(i => i.Id, i => i.CreatedAt);
        var keys = initiatives.Select(i => i.Id.ToString()).ToList();
        var events = await db.AuditEvents.AsNoTracking().Where(e => e.Action != AuditActions.Export && (
            e.Entity == nameof(Initiative) && keys.Contains(e.EntityId) ||
            e.Entity == nameof(Phase) || e.Entity == nameof(InitiativeAllocation) || e.Entity == nameof(InitiativeNonLaborCost)))
            .Select(e => new { e.Entity, e.EntityId, e.At, e.DiffJson }).ToListAsync(ct);
        foreach (var e in events)
        {
            int? id = e.Entity == nameof(Initiative) && int.TryParse(e.EntityId, out var key) ? key : null;
            if (id is null && e.DiffJson is not null)
            {
                try
                {
                    using var json = JsonDocument.Parse(e.DiffJson);
                    var root = json.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) continue;
                    if (e.Entity == nameof(Phase) && root.TryGetProperty("Id", out var phaseOwner) && phaseOwner.ValueKind == JsonValueKind.Number && phaseOwner.TryGetInt32(out var owner)) id = owner;
                    else
                    {
                        if (root.TryGetProperty("After", out var after)) root = after;
                        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("InitiativeId", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var initiativeId)) id = initiativeId;
                    }
                }
                catch (JsonException) { }
            }
            if (id is int match && updated.TryGetValue(match, out var at) && e.At > at) updated[match] = e.At;
        }
        return initiatives.OrderByDescending(i => updated[i.Id]).ThenByDescending(i => i.Id).Take(8)
            .Select(i => new HomeInitiative(i.Id, i.Name, i.Status,
                i.Members.FirstOrDefault(m => m.UserId == currentUser.UserId)?.Role.ToString() ?? "Owner", updated[i.Id],
                InitiativeAccess.CanEdit(currentUser, i) && InitiativeAccess.IsScopeEditable(i) ? "Continue planning" : "View initiative"))
            .ToList();
    }

    public IActionResult Help() => View(InitiativeScoping.Web.Services.HelpText.Terms);

    private async Task<IReadOnlyList<SetupStep>> SetupStepsAsync(CancellationToken ct) =>
    [
        new("Business units", "Teams that sponsor and staff initiatives.", await db.BusinessUnits.AnyAsync(ct), "Admin", "BusinessUnits", "Index"),
        new("Resource types", "Roles that can be allocated, grouped by discipline.", await db.ResourceTypes.AnyAsync(ct), "Admin", "ResourceTypes", "Index"),
        new("Resourcing classes", "How resources are sourced (Internal, Vendor…) with labor Capex % defaults.", await db.ResourcingClasses.AnyAsync(c => c.IsActive, ct), "Admin", "ResourcingClasses", "Index"),
        new("Published rate card", "Hourly rates per resource type / seniority / class.", await db.RateCards.AnyAsync(r => r.Status == RateCardStatus.Published, ct), "Admin", "RateCards", "Index"),
        new("Allocation templates", "Default staffing per T-shirt size, used by Apply size.", await db.AllocationTemplates.AnyAsync(ct), "Admin", "Sizing", "Index"),
        new("Work calendar", "Hours per day and holidays for fixed-duration planning.", await db.WorkCalendarSettings.AnyAsync(ct), "Admin", "WorkCalendar", "Index"),
        new("Users", "Grant access to at least one other person.", await db.UserAccounts.AnyAsync(u => u.Status == UserAccountStatus.Active && u.ObjectId != currentUser.UserId, ct), "Admin", "Users", "Index"),
        new("First initiative", "Create an initiative and apply a size.", await db.Initiatives.AnyAsync(i => i.ScenarioOfId == null, ct), "", "Initiatives", "Create"),
    ];

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Status(int code)
    {
        Response.StatusCode = code;
        return View(new StatusViewModel(code, Activity.Current?.Id ?? HttpContext.TraceIdentifier));
    }
}
