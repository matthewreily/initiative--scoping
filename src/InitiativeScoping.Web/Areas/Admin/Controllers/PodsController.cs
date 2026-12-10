using InitiativeScoping.Application.Abstractions;
using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Domain.Services;
using InitiativeScoping.Infrastructure.Persistence;
using InitiativeScoping.Web.Areas.Admin.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InitiativeScoping.Web.Areas.Admin.Controllers;

public class PodsController(AppDbContext db, IAuditLog audit) : AdminControllerBase
{
    public async Task<IActionResult> Index(string? search, string? state, int page = 1, int? size = null, CancellationToken ct = default)
    {
        var filter = await CatalogListFilter.LoadAsync(db.Pods.Select(x => new CatalogName { Id = x.Id, Name = x.Name, IsActive = x.IsActive }), search, state, page, size, ct);
        var items = await db.Pods.AsNoTracking().Include(x => x.BusinessUnit).Include(x => x.Members).ThenInclude(m => m.Person).Include(x => x.Applications)
            .Where(x => filter.Ids.Contains(x.Id)).AsSplitQuery().ToListAsync(ct);
        var people = items.SelectMany(p => p.Members).Select(m => m.PersonId).Distinct().ToList();
        var memberships = await db.PodMembers.AsNoTracking().Include(m => m.Person).Where(m => people.Contains(m.PersonId)).ToListAsync(ct);
        var warnings = memberships.GroupBy(m => m.PersonId).Where(g => g.Sum(m => m.MembershipPercent) > 100)
            .Select(g => $"{g.First().Person?.DisplayName}: {g.Sum(m => m.MembershipPercent):0.##}% total membership across pods (over 100%).").ToList();
        return View(new CatalogIndexModel<Pod>(items.OrderBy(x => filter.Ids.IndexOf(x.Id)).ToList(), filter) { Warnings = warnings });
    }
    public async Task<IActionResult> Create(CancellationToken ct) => View("Edit", await Populate(new PodEditModel(), ct));
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var pod = await Load(id, ct);
        return pod is null ? NotFound() : View(await Populate(new PodEditModel
        {
            Id = id, Name = pod.Name, IsActive = pod.IsActive, BusinessUnitId = pod.BusinessUnitId, Description = pod.Description,
            ScrumMasterId = pod.ScrumMasterId, ProductManagerId = pod.ProductManagerId, EngineeringLeaderId = pod.EngineeringLeaderId,
            PersonIds = pod.Members.Select(x => x.PersonId).ToArray(), MembershipPercents = pod.Members.ToDictionary(x => x.PersonId, x => x.MembershipPercent), ApplicationIds = pod.Applications.Select(x => x.ApplicationId).ToArray(), PlatformIds = pod.Platforms.Select(x => x.PlatformId).ToArray()
        }, ct));
    }
    [HttpPost]
    public Task<IActionResult> Create(PodEditModel model, CancellationToken ct) => Save(0, model, ct);
    [HttpPost]
    public Task<IActionResult> Edit(int id, PodEditModel model, CancellationToken ct) => Save(id, model, ct);

    private async Task<IActionResult> Save(int id, PodEditModel model, CancellationToken ct)
    {
        model.Name ??= "";
        model.Id = id;
        var pod = id == 0 ? new Pod { Name = "" } : await Load(id, ct);
        if (pod is null) return NotFound();
        if (model.Name.IndexOfAny([';', ':']) >= 0)
            ModelState.AddModelError(nameof(model.Name), "Pod names cannot contain ';' or ':' because these characters separate pod memberships in People CSV files.");
        if (await db.Pods.AnyAsync(x => x.Id != id && x.Name.ToLower() == model.Name.Trim().ToLower(), ct))
            ModelState.AddModelError(nameof(model.Name), "A pod with this name already exists.");
        if (!await db.BusinessUnits.AnyAsync(x => x.Id == model.BusinessUnitId && (x.IsActive || x.Id == pod.BusinessUnitId), ct))
            ModelState.AddModelError(nameof(model.BusinessUnitId), "Choose an active business unit.");
        var people = model.PersonIds.Distinct().ToArray();
        var leadershipChanges = new Dictionary<string, int?>();
        foreach (var (field, label, selected, current) in new[]
        {
            (nameof(model.ScrumMasterId), "Scrum master", model.ScrumMasterId, pod.ScrumMasterId),
            (nameof(model.ProductManagerId), "Product manager", model.ProductManagerId, pod.ProductManagerId),
            (nameof(model.EngineeringLeaderId), "Engineering leader", model.EngineeringLeaderId, pod.EngineeringLeaderId)
        })
        {
            if (id != 0)
            {
                if (model.OriginalLeaderIds.TryGetValue(field, out var original))
                {
                    if (selected == original) continue;
                    if (current != original)
                    {
                        ModelState.AddModelError(field, $"{label} changed elsewhere. Reload the form and review the latest value before saving.");
                        continue;
                    }
                }
                else
                {
                    if (selected != current) ModelState.AddModelError(field, $"{label} needs its original value. Reload the form before changing it.");
                    continue;
                }
            }
            if (selected is int personId && !await db.People.AnyAsync(p => p.Id == personId && (p.IsActive || p.Id == current), ct))
                ModelState.AddModelError(field, "Choose an active roster person or retain the currently assigned person.");
            leadershipChanges[field] = selected;
        }
        foreach (var personId in people)
        {
            var percent = model.MembershipPercents.GetValueOrDefault(personId, 100m);
            if (percent < 1 || percent > 100)
                ModelState.AddModelError($"MembershipPercents[{personId}]", "Membership % must be between 1 and 100.");
        }
        var platforms = model.PlatformIds.Distinct().ToArray();
        if (await db.Platforms.CountAsync(x => platforms.Contains(x.Id) && (x.IsActive || pod.Platforms.Select(p => p.PlatformId).Contains(x.Id)), ct) != platforms.Length)
            ModelState.AddModelError(nameof(model.PlatformIds), "Choose active platforms only.");
        var removedPlatforms = pod.Platforms.Select(x => x.PlatformId).Except(platforms).ToArray();
        var invalidated = pod.Applications.Where(x => x.SoftwareApplication?.PlatformId is int p && removedPlatforms.Contains(p)).ToList();
        var apps = model.ApplicationIds.Except(invalidated.Select(x => x.ApplicationId)).Distinct().ToArray();
        if (await db.People.CountAsync(x => people.Contains(x.Id) && x.IsActive, ct) != people.Length)
            ModelState.AddModelError(nameof(model.PersonIds), "Choose active roster people only.");
        var selectedApps = await db.Applications.Where(x => apps.Contains(x.Id)).ToListAsync(ct);
        if (selectedApps.Count != apps.Length || selectedApps.Any(x => !x.IsActive || !PodOwnership.CanLink(x.PlatformId, platforms)))
            ModelState.AddModelError(nameof(model.ApplicationIds), "Choose active applications belonging to a selected platform, or applications with no platform.");
        if (!ModelState.IsValid) return View("Edit", await Populate(model, ct));
        var before = Snapshot(pod);
        var removed = invalidated.Select(x => x.SoftwareApplication!.Name).ToArray();
        foreach (var link in invalidated)
            audit.Record(nameof(Pod), pod.Id, AuditActions.Update, new { Operation = "RemovePodApplication", link.ApplicationId, Reason = "Platform removed from pod" });
        pod.Name = model.Name.Trim(); pod.IsActive = model.IsActive; pod.BusinessUnitId = model.BusinessUnitId; pod.Description = model.Description?.Trim();
        pod.ScrumMasterId = leadershipChanges.GetValueOrDefault(nameof(model.ScrumMasterId), pod.ScrumMasterId);
        pod.ProductManagerId = leadershipChanges.GetValueOrDefault(nameof(model.ProductManagerId), pod.ProductManagerId);
        pod.EngineeringLeaderId = leadershipChanges.GetValueOrDefault(nameof(model.EngineeringLeaderId), pod.EngineeringLeaderId);
        pod.Members.RemoveAll(x => !people.Contains(x.PersonId));
        foreach (var personId in people.Except(pod.Members.Select(x => x.PersonId))) pod.Members.Add(new PodMember { PersonId = personId });
        foreach (var member in pod.Members) member.MembershipPercent = model.MembershipPercents.GetValueOrDefault(member.PersonId, 100m);
        pod.Applications.RemoveAll(x => !apps.Contains(x.ApplicationId));
        foreach (var appId in apps.Except(pod.Applications.Select(x => x.ApplicationId))) pod.Applications.Add(new PodApplication { ApplicationId = appId });
        pod.Platforms.RemoveAll(x => !platforms.Contains(x.PlatformId));
        foreach (var platformId in platforms.Except(pod.Platforms.Select(x => x.PlatformId))) pod.Platforms.Add(new PodPlatform { PlatformId = platformId });
        if (id == 0) db.Pods.Add(pod);
        await db.SaveChangesAsync(ct);
        audit.Record(nameof(Pod), pod.Id, id == 0 ? AuditActions.Create : AuditActions.Update, new { Before = before, After = Snapshot(pod) });
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess("Pod saved." + (removed.Length == 0 ? "" : " Removed pod-app links: " + string.Join("; ", removed.Select(app => $"{pod.Name} → {app}")) + "."));
    }
    [HttpPost]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var pod = await Load(id, ct);
        if (pod is null) return NotFound();
        if (await db.InitiativeAllocations.AnyAsync(x => x.PodId == id, ct)) return RedirectWithError("Pod is referenced by allocations; deactivate it instead.");
        db.Pods.Remove(pod);
        audit.Record(nameof(Pod), id, AuditActions.Delete, Snapshot(pod));
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess("Pod deleted.");
    }
    private Task<Pod?> Load(int id, CancellationToken ct) => db.Pods.Include(x => x.Members).Include(x => x.Platforms).Include(x => x.Applications).ThenInclude(x => x.SoftwareApplication).AsSplitQuery().SingleOrDefaultAsync(x => x.Id == id, ct);
    private async Task<PodEditModel> Populate(PodEditModel model, CancellationToken ct)
    {
        model.BusinessUnits = await db.BusinessUnits.Where(x => x.IsActive || x.Id == model.BusinessUnitId).OrderBy(x => x.Name).ToListAsync(ct);
        model.People = await db.People.Where(x => x.IsActive).OrderBy(x => x.DisplayName).ToListAsync(ct);
        var current = await db.Pods.AsNoTracking().SingleOrDefaultAsync(p => p.Id == model.Id, ct);
        model.OriginalLeaderIds.TryAdd(nameof(model.ScrumMasterId), current?.ScrumMasterId);
        model.OriginalLeaderIds.TryAdd(nameof(model.ProductManagerId), current?.ProductManagerId);
        model.OriginalLeaderIds.TryAdd(nameof(model.EngineeringLeaderId), current?.EngineeringLeaderId);
        var assigned = new[] { current?.ScrumMasterId, current?.ProductManagerId, current?.EngineeringLeaderId };
        var leadershipPeople = await db.People.Where(p => p.IsActive || assigned.Contains(p.Id)).OrderBy(p => p.DisplayName).ThenBy(p => p.Id).ToListAsync(ct);
        var duplicates = leadershipPeople.GroupBy(p => p.DisplayName, StringComparer.InvariantCultureIgnoreCase)
            .Where(g => g.Count() > 1).SelectMany(g => g).Select(p => p.Id).ToHashSet();
        model.LeadershipLabels = leadershipPeople.ToDictionary(p => p.Id, p => !duplicates.Contains(p.Id) ? p.DisplayName
            : $"{p.DisplayName} ({(string.IsNullOrWhiteSpace(p.ExternalIds) ? $"Person #{p.Id}" : $"{p.ExternalIds}; Person #{p.Id}")})");
        model.ScrumMasters = leadershipPeople.Where(p => p.IsActive || p.Id == current?.ScrumMasterId).ToList();
        model.ProductManagers = leadershipPeople.Where(p => p.IsActive || p.Id == current?.ProductManagerId).ToList();
        model.EngineeringLeaders = leadershipPeople.Where(p => p.IsActive || p.Id == current?.EngineeringLeaderId).ToList();
        model.Applications = await db.Applications.Where(x => x.IsActive).OrderBy(x => x.Name).ToListAsync(ct);
        model.Platforms = await db.Platforms.Where(x => x.IsActive || model.PlatformIds.Contains(x.Id)).OrderBy(x => x.Name).ToListAsync(ct);
        var otherMemberships = await db.PodMembers.Where(m => m.PodId != model.Id && model.PersonIds.Contains(m.PersonId)).Select(m => new { m.PersonId, m.MembershipPercent }).ToListAsync(ct);
        model.MembershipWarnings = model.People.Where(p => model.PersonIds.Contains(p.Id))
            .Select(p => new { p.DisplayName, Total = otherMemberships.Where(m => m.PersonId == p.Id).Sum(m => m.MembershipPercent) + model.MembershipPercents.GetValueOrDefault(p.Id, 100m) })
            .Select(p => PodMembershipWarning.For(p.DisplayName, p.Total)).OfType<string>().ToList();
        return model;
    }
    private static object Snapshot(Pod p) => new { p.Name, p.IsActive, p.BusinessUnitId, p.Description, p.ScrumMasterId, p.ProductManagerId, p.EngineeringLeaderId, PersonIds = p.Members.Select(x => x.PersonId).ToArray(), Memberships = p.Members.Select(x => new { x.PersonId, x.MembershipPercent }).ToArray(), ApplicationIds = p.Applications.Select(x => x.ApplicationId).ToArray(), PlatformIds = p.Platforms.Select(x => x.PlatformId).ToArray() };
}
