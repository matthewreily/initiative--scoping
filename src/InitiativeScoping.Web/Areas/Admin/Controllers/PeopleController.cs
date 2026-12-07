using System.Text;
using InitiativeScoping.Application.Abstractions;
using InitiativeScoping.Application.People;
using InitiativeScoping.Domain.Enums;
using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Domain.Services;
using InitiativeScoping.Infrastructure.Persistence;
using InitiativeScoping.Web.Areas.Admin.Models;
using InitiativeScoping.Web.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace InitiativeScoping.Web.Areas.Admin.Controllers;

public partial class PeopleController(AppDbContext db, IAuditLog audit) : AdminControllerBase
{
    private const long MaxImportBytes = 5 * 1024 * 1024;
    private const long MaxImportRequestBytes = MaxImportBytes + 2 * 1024 * 1024;

    private const int DefaultPageSize = 50;

    public async Task<IActionResult> Index(string? search, string? podCoverage, int page = 1, int? size = null, CancellationToken ct = default)
    {
        podCoverage = podCoverage is "none" or "under" or "over" ? podCoverage : "all";
        ModelState.Remove(nameof(podCoverage));
        var pageSize = Paging.NormalizeSize(size, DefaultPageSize);
        var people = db.People.Include(p => p.ResourceType).Include(p => p.BusinessUnit).Include(p => p.Vendor).Include(p => p.ResourcingClass).Include(p => p.Seniority).AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLower();
            people = people.Where(p => p.DisplayName.ToLower().Contains(s) || (p.ExternalIds != null && p.ExternalIds.ToLower().Contains(s)));
        }

        var query = PeopleCoverageQuery.Apply(db, people, podCoverage);
        var total = await query.CountAsync(ct);
        page = Paging.ClampPage(page, total, pageSize);
        var items = await query
            .OrderBy(p => p.Person.DisplayName).ThenBy(p => p.Person.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);
        return View(new PeopleIndexModel { Items = items, Search = search, PodCoverage = podCoverage, Total = total, Page = page, PageSize = pageSize });
    }

    public async Task<IActionResult> Create(CancellationToken ct)
    {
        await PopulateLists(ct);
        return View("Edit", await PopulatePods(new PersonEditModel(), ct));
    }

    [HttpPost]
    public async Task<IActionResult> Create(PersonEditModel model, CancellationToken ct)
    {
        model.Id = 0;
        await Validate(model, ct);
        if (!ModelState.IsValid)
        {
            await PopulateLists(ct);
            return View("Edit", await PopulatePods(model, ct));
        }

        var person = new Person
        {
            DisplayName = model.DisplayName.Trim(),
            ExternalIds = NormalizeIds(model.ExternalIds),
            ResourceTypeId = model.ResourceTypeId,
            BusinessUnitId = model.BusinessUnitId,
            SeniorityId = model.SeniorityId,
            Location = model.Location.Trim(),
            ResourcingClassId = model.ResourcingClassId,
            VendorId = await VendorForAsync(model, ct),
            IsActive = model.IsActive
        };
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.People.Add(person);
        await db.SaveChangesAsync(ct);
        var membershipTotal = await UpdatePods(person.Id, model.PodIds, model.PodMembershipPercents, model.OriginalPodMembershipPercents, ct);
        audit.Record(nameof(Person), person.Id, AuditActions.Create, Snapshot(person));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return RedirectWithSuccess($"Person '{person.DisplayName}' created." + PodMembershipWarning.AfterSave(person.DisplayName, membershipTotal));
    }

    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var person = await db.People.FindAsync([id], ct);
        if (person is null)
        {
            return NotFound();
        }

        await PopulateLists(ct, [person.SeniorityId], [person.ResourcingClassId]);
        return View(await PopulatePods(new PersonEditModel
        {
            Id = person.Id,
            DisplayName = person.DisplayName,
            ExternalIds = person.ExternalIds,
            ResourceTypeId = person.ResourceTypeId,
            BusinessUnitId = person.BusinessUnitId,
            SeniorityId = person.SeniorityId,
            Location = person.Location,
            ResourcingClassId = person.ResourcingClassId,
            VendorId = person.VendorId,
            IsActive = person.IsActive
        }, ct, loadSelection: true));
    }

    [HttpPost]
    public async Task<IActionResult> Edit(int id, PersonEditModel model, CancellationToken ct)
    {
        var person = await db.People.FindAsync([id], ct);
        if (person is null)
        {
            return NotFound();
        }

        model.Id = id;
        await Validate(model, ct);
        if (!ModelState.IsValid)
        {
            await PopulateLists(ct, [person.SeniorityId, model.SeniorityId], [person.ResourcingClassId, model.ResourcingClassId]);
            return View(await PopulatePods(model, ct));
        }

        var before = Snapshot(person);
        person.DisplayName = model.DisplayName.Trim();
        person.ExternalIds = NormalizeIds(model.ExternalIds);
        person.ResourceTypeId = model.ResourceTypeId;
        person.BusinessUnitId = model.BusinessUnitId;
        person.SeniorityId = model.SeniorityId;
        person.Location = model.Location.Trim();
        person.ResourcingClassId = model.ResourcingClassId;
        person.VendorId = await VendorForAsync(model, ct);
        person.IsActive = model.IsActive;
        var membershipTotal = await UpdatePods(person.Id, model.PodIds, model.PodMembershipPercents, model.OriginalPodMembershipPercents, ct);
        audit.Record(nameof(Person), person.Id, AuditActions.Update, new { Before = before, After = Snapshot(person) });
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess($"Person '{person.DisplayName}' updated. Existing actuals keep their calculated cost; re-map an entry to re-price it." + PodMembershipWarning.AfterSave(person.DisplayName, membershipTotal));
    }

    [HttpPost]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var person = await db.People.FindAsync([id], ct);
        if (person is null)
        {
            return NotFound();
        }

        if (await db.ActualEntries.AnyAsync(e => e.PersonId == id, ct) || await db.PodMembers.AnyAsync(e => e.PersonId == id, ct))
        {
            return RedirectWithError($"'{person.DisplayName}' has imported actuals or pod memberships and cannot be deleted. Deactivate instead.");
        }

        db.People.Remove(person);
        audit.Record(nameof(Person), person.Id, AuditActions.Delete, new { person.DisplayName });
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess($"Person '{person.DisplayName}' deleted.");
    }

    public async Task<IActionResult> Export(CancellationToken ct)
    {
        var members = await db.PodMembers.Include(m => m.Pod).ThenInclude(p => p!.Platforms).ThenInclude(p => p.Platform)
            .Include(m => m.Pod).ThenInclude(p => p!.Applications).ThenInclude(a => a.SoftwareApplication)
            .AsSplitQuery().AsNoTracking().OrderBy(m => m.Pod!.Name).ToListAsync(ct);
        var invalidNames = members.Select(m => m.Pod!.Name).Where(n => n.IndexOfAny([';', ':']) >= 0).Distinct().ToArray();
        if (invalidNames.Length > 0)
            return RedirectWithError($"People CSV export blocked: pod names cannot contain ';' or ':'. Rename these pods before exporting: {string.Join(", ", invalidNames.Take(5))}{(invalidNames.Length > 5 ? $" (+{invalidNames.Length - 5} more)" : "")}.");
        var activePods = members.Where(m => m.Pod!.IsActive).Select(m => m.Pod!).DistinctBy(p => p.Id).ToList();
        var invalidCatalogNames = activePods.SelectMany(p => p.Platforms.Select(x => x.Platform!.Name).Concat(p.Applications.Select(x => x.SoftwareApplication!.Name)))
            .Where(n => n.IndexOfAny([';', ':']) >= 0).Distinct().ToArray();
        if (invalidCatalogNames.Length > 0)
            return RedirectWithError("People CSV export blocked: platform/application names cannot contain ';' or ':'. Rename: " + string.Join(", ", invalidCatalogNames) + ".");
        var memberships = members.ToLookup(m => m.PersonId);
        var people = await db.People.Include(p => p.ResourceType).ThenInclude(t => t!.Discipline).Include(p => p.BusinessUnit).Include(p => p.Vendor).Include(p => p.ResourcingClass).Include(p => p.Seniority)
            .OrderBy(p => p.DisplayName).ToListAsync(ct);
        var rows = people.Select(p => new PeopleCsvRow(p.DisplayName, SplitIds(p.ExternalIds), p.ResourceType!.Name, p.BusinessUnit!.Name,
            p.Seniority!.Name, p.Location, p.ResourcingClass!, p.IsActive, p.Vendor?.Name, p.ResourceType.Discipline?.Name,
            memberships[p.Id].Select(m => new PeopleCsvPod(m.Pod!.Name, m.MembershipPercent)).ToArray(),
            memberships[p.Id].Where(m => m.Pod!.IsActive).SelectMany(m => m.Pod!.Platforms).Select(x => x.Platform!.Name).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray(),
            memberships[p.Id].Where(m => m.Pod!.IsActive).SelectMany(m => m.Pod!.Applications).Select(x => x.SoftwareApplication!.Name).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray()));
        return Csv(rows, "people.csv");
    }

    public async Task<IActionResult> Template(CancellationToken ct)
    {
        var (internalClass, vendorClass) = await RateCardsController.TemplateClassesAsync(db, ct);
        return Csv(
        [
            new PeopleCsvRow("Jane Doe", ["PV-1001", "jane.doe@example.com"], "Software Engineer", "Boarding", "Senior", "Onshore", internalClass, true, Pods: [new("Delivery", 40), new("Platform")]),
            new PeopleCsvRow("Vendor Dev 1", ["VND-77"], "Software Engineer", "Boarding", "Level 2 (3-5 Years)", "Offshore", vendorClass, true, "Acme Consulting"),
            new PeopleCsvRow("Sam Analyst", [], "Business Analyst", "Boarding", "Mid", "Onshore", internalClass, true, null, "Product")
        ], "people-template.csv");
    }

    /// <summary>
    /// Upserts people from CSV. A row matches an existing person by any shared external ID, otherwise by display name
    /// (case-insensitive). The whole file is rejected if any row is invalid or references unknown reference data.
    /// </summary>
    [HttpPost]
    [RequestSizeLimit(MaxImportRequestBytes)]
    public async Task<IActionResult> Import(PeopleImportModel model, CancellationToken ct)
    {
        if (model.File is null || model.File.Length == 0)
        {
            return RedirectWithError("Choose a CSV file to import.");
        }

        if (model.File.Length > MaxImportBytes)
        {
            return RedirectWithError($"File exceeds the {MaxImportBytes / (1024 * 1024)} MB import limit; no changes made.");
        }

        PeopleCsvResult parsed;
        using (var reader = new StreamReader(model.File.OpenReadStream()))
        {
            parsed = PeopleCsv.Parse(reader, await ResourcingClassCatalog.AllAsync(db, ct));
        }

        var businessUnits = await db.BusinessUnits.ToDictionaryAsync(b => b.Name, b => b.Id, StringComparer.OrdinalIgnoreCase, ct);
        var vendors = await db.Vendors.ToDictionaryAsync(v => v.Name, v => v.Id, StringComparer.OrdinalIgnoreCase, ct);

        var errors = parsed.Errors.Select(e => e.Line > 0 ? $"Line {e.Line}: {e.Message}" : e.Message).ToList();
        var unknownUnits = parsed.Rows.Select(r => r.BusinessUnit).Where(n => !businessUnits.ContainsKey(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (unknownUnits.Count > 0)
        {
            errors.Add("Unknown business unit(s): " + string.Join(", ", unknownUnits));
        }
        var unknownVendors = parsed.Rows.Select(r => r.Vendor).Where(n => n is not null && !vendors.ContainsKey(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (unknownVendors.Count > 0)
        {
            errors.Add("Unknown vendor(s): " + string.Join(", ", unknownVendors!) + ". Add them under Admin → Vendors first.");
        }

        var people = await db.People.ToListAsync(ct);
        var matches = new Dictionary<PeopleCsvRow, Person?>();
        foreach (var row in parsed.Rows)
        {
            var byId = people.Where(p => row.ExternalIds.Any(id => ActualsCosting.MatchesExternalId(p, id))).Distinct().ToList();
            if (byId.Count > 1)
            {
                errors.Add($"'{row.DisplayName}': external IDs match more than one existing person ({string.Join(", ", byId.Select(p => p.DisplayName))}).");
                continue;
            }

            var byName = people.FirstOrDefault(p => string.Equals(p.DisplayName, row.DisplayName, StringComparison.OrdinalIgnoreCase));
            var match = byId.SingleOrDefault() ?? byName;
            if (byId.Count == 1 && byName is not null && byName != byId[0])
            {
                errors.Add($"'{row.DisplayName}': external IDs belong to '{byId[0].DisplayName}' but the name matches another person.");
                continue;
            }

            if (match is not null && matches.ContainsValue(match))
            {
                errors.Add($"'{row.DisplayName}': more than one row resolves to existing person '{match.DisplayName}'.");
                continue;
            }

            matches[row] = match;
        }

        if (errors.Count > 0)
        {
            return RedirectWithError("Import rejected; no changes made. " + string.Join(" | ", errors.Take(10)) + (errors.Count > 10 ? $" (+{errors.Count - 10} more)" : string.Empty));
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        Dictionary<string, SeniorityLevel> seniorities;
        IReadOnlyList<string> addedLevels;
        ResourceTypeCatalogResult resourceTypes;
        try
        {
            (seniorities, addedLevels) = await SeniorityCatalog.ResolveOrCreateAsync(db, audit, parsed.Rows.Select(r => r.Seniority), ct);
            resourceTypes = await ResourceTypeCatalog.ResolveOrCreateAsync(db, audit, parsed.Rows.Select(r => new ResourceTypeRequest(r.ResourceType, r.Discipline)), ct);
        }
        catch (DbUpdateException)
        {
            return RedirectWithError(SeniorityCatalog.ConcurrentImportMessage);
        }

        var added = 0;
        var updated = 0;
        var importedPeople = new Dictionary<PeopleCsvRow, Person>();
        foreach (var (row, existing) in matches)
        {
            var ids = row.ExternalIds.Count == 0 ? null : string.Join(";", row.ExternalIds);
            if (existing is null)
            {
                var person = new Person
                {
                    DisplayName = row.DisplayName, ExternalIds = ids, ResourceTypeId = resourceTypes.Types[row.ResourceType].Id, BusinessUnitId = businessUnits[row.BusinessUnit],
                    SeniorityId = seniorities[row.Seniority].Id, Location = row.Location, ResourcingClassId = row.ResourcingClass.Id, IsActive = row.IsActive,
                    VendorId = row.Vendor is null ? null : vendors[row.Vendor]
                };
                db.People.Add(person);
                people.Add(person);
                importedPeople[row] = person;
                added++;
                continue;
            }

            var before = Snapshot(existing);
            existing.DisplayName = row.DisplayName;
            existing.ExternalIds = ids;
            existing.ResourceTypeId = resourceTypes.Types[row.ResourceType].Id;
            existing.BusinessUnitId = businessUnits[row.BusinessUnit];
            existing.SeniorityId = seniorities[row.Seniority].Id;
            existing.Location = row.Location;
            existing.ResourcingClassId = row.ResourcingClass.Id;
            existing.VendorId = row.Vendor is null ? null : vendors[row.Vendor];
            existing.IsActive = row.IsActive;
            importedPeople[row] = existing;
            if (db.Entry(existing).State == EntityState.Modified)
            {
                audit.Record(nameof(Person), existing.Id, AuditActions.Update, new { Before = before, After = Snapshot(existing) });
                updated++;
            }
        }

        PeoplePodImportResult podResult;
        try
        {
            await db.SaveChangesAsync(ct);
            podResult = await ImportPods(importedPeople, ct);
            audit.Record(nameof(Person), 0, AuditActions.Import, new { model.File.FileName, Added = added, Updated = updated, NewSeniorityLevels = addedLevels, NewResourceTypes = resourceTypes.AddedTypes, NewDisciplines = resourceTypes.AddedDisciplines, Pods = podResult });
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return RedirectWithError("Import not applied: roster or catalog data changed during import. Please retry.");
        }

        await tx.CommitAsync(ct);
        return RedirectWithSuccess($"Import complete: {added} added, {updated} updated. Existing actuals keep their calculated cost.{ImportCatalogNote.For(addedLevels, resourceTypes)}{podResult.Message}");
    }

    private FileContentResult Csv(IEnumerable<PeopleCsvRow> rows, string fileName)
    {
        var sb = new StringBuilder();
        using (var writer = new StringWriter(sb))
        {
            PeopleCsv.Write(writer, rows);
        }

        return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", fileName);
    }

    private static IReadOnlyList<string> SplitIds(string? ids) =>
        (ids ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private async Task Validate(PersonEditModel model, CancellationToken ct)
    {
        var pods = model.PodIds.Distinct().ToArray();
        var memberships = await db.PodMembers.Include(m => m.Pod).Where(m => m.PersonId == model.Id).ToDictionaryAsync(m => m.PodId, ct);
        foreach (var podId in pods)
        {
            if (!model.PodMembershipPercents.TryGetValue(podId, out var percent)) continue;
            if (percent < 1 || percent > 100 || decimal.Round(percent, 2) != percent)
                ModelState.AddModelError($"PodMembershipPercents[{podId}]", "Membership % must be between 1 and 100 with at most two decimal places.");
            var membership = memberships.GetValueOrDefault(podId);
            if (model.OriginalPodMembershipPercents.TryGetValue(podId, out var original))
            {
                if (percent != original && membership?.MembershipPercent != original)
                    ModelState.AddModelError(string.Empty, $"Membership % for '{membership?.Pod?.Name ?? $"pod {podId}"}' changed elsewhere. Reload the form and review the latest value before saving.");
            }
            else if (membership is not null && percent != membership.MembershipPercent)
                ModelState.AddModelError(string.Empty, $"Membership % for '{membership.Pod!.Name}' needs its original value. Reload the form before changing it.");
        }
        if (await db.Pods.CountAsync(p => pods.Contains(p.Id) && (p.IsActive || p.Members.Any(m => m.PersonId == model.Id)), ct) != pods.Length)
        {
            ModelState.AddModelError(nameof(model.PodIds), "Choose active pods or retain existing inactive memberships.");
        }

        if (!await db.ResourceTypes.AnyAsync(t => t.Id == model.ResourceTypeId, ct))
        {
            ModelState.AddModelError(nameof(model.ResourceTypeId), "Choose a resource type.");
        }

        if (!await db.BusinessUnits.AnyAsync(b => b.Id == model.BusinessUnitId, ct))
        {
            ModelState.AddModelError(nameof(model.BusinessUnitId), "Choose a business unit.");
        }

        if (!await db.SeniorityLevels.AnyAsync(s => s.Id == model.SeniorityId, ct))
        {
            ModelState.AddModelError(nameof(model.SeniorityId), "Choose a seniority level.");
        }

        var resourcingClass = await db.ResourcingClasses.AsNoTracking().FirstOrDefaultAsync(c => c.Id == model.ResourcingClassId, ct);
        if (resourcingClass is null)
        {
            ModelState.AddModelError(nameof(model.ResourcingClassId), "Choose a resourcing class.");
        }
        else if (!resourcingClass.IsActive && !await db.People.AnyAsync(p => p.Id == model.Id && p.ResourcingClassId == model.ResourcingClassId, ct))
        {
            ModelState.AddModelError(nameof(model.ResourcingClassId), $"{resourcingClass.Name} is inactive; choose an active resourcing class.");
        }
        else if (resourcingClass.IsVendor && model.VendorId is { } vendorId && !await db.Vendors.AnyAsync(v => v.Id == vendorId, ct))
        {
            ModelState.AddModelError(nameof(model.VendorId), "Choose a vendor from the catalog.");
        }

        var ids = (NormalizeIds(model.ExternalIds) ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries);
        if (ids.Length == 0)
        {
            return;
        }

        var others = await db.People.Where(p => p.Id != model.Id && p.ExternalIds != null).ToListAsync(ct);
        var clash = ids.FirstOrDefault(id => others.Any(o => ActualsCosting.MatchesExternalId(o, id)));
        if (clash is not null)
        {
            var owner = others.First(o => ActualsCosting.MatchesExternalId(o, clash));
            ModelState.AddModelError(nameof(model.ExternalIds), $"External ID '{clash}' is already assigned to {owner.DisplayName}.");
        }
    }

    private static string? NormalizeIds(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var ids = raw.Split([';', ',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var joined = string.Join(";", ids);
        return joined.Length == 0 ? null : joined;
    }

    private async Task PopulateLists(CancellationToken ct, int[]? includeSeniorityIds = null, int[]? includeClassIds = null)
    {
        ViewBag.ResourceTypes = new SelectList(await db.ResourceTypes.Where(t => t.IsActive).OrderBy(t => t.Name).ToListAsync(ct), "Id", "Name");
        ViewBag.BusinessUnits = new SelectList(await db.BusinessUnits.Where(b => b.IsActive).OrderBy(b => b.Name).ToListAsync(ct), "Id", "Name");
        ViewBag.Vendors = new SelectList(await db.Vendors.Where(v => v.IsActive).OrderBy(v => v.Name).ToListAsync(ct), "Id", "Name");
        ViewBag.Seniorities = new SelectList(await SeniorityCatalog.OptionsAsync(db, includeSeniorityIds ?? [], ct), "Id", "Name");
        ViewBag.ResourcingClasses = new SelectList(await ResourcingClassCatalog.OptionsAsync(db, includeClassIds, ct), "Id", "Name");
        ViewBag.VendorClassIds = await db.ResourcingClasses.Where(c => c.IsVendor).Select(c => c.Id).ToListAsync(ct);
    }

    private async Task<int?> VendorForAsync(PersonEditModel model, CancellationToken ct) =>
        await db.ResourcingClasses.AnyAsync(c => c.Id == model.ResourcingClassId && c.IsVendor, ct) ? model.VendorId : null;

    private async Task<PersonEditModel> PopulatePods(PersonEditModel model, CancellationToken ct, bool loadSelection = false)
    {
        var memberships = await db.PodMembers.Where(m => m.PersonId == model.Id).ToDictionaryAsync(m => m.PodId, m => m.MembershipPercent, ct);
        if (loadSelection) model.PodIds = memberships.Keys.ToArray();
        foreach (var membership in memberships)
            model.OriginalPodMembershipPercents.TryAdd(membership.Key, membership.Value);
        var assigned = memberships.Keys.ToArray();
        model.PodOptions = await db.Pods.Where(p => p.IsActive || assigned.Contains(p.Id)).OrderBy(p => p.Name).ToListAsync(ct);
        foreach (var pod in model.PodOptions)
            model.PodMembershipPercents.TryAdd(pod.Id, memberships.GetValueOrDefault(pod.Id, 100m));
        return model;
    }

    private async Task<decimal> UpdatePods(int personId, int[] podIds, Dictionary<int, decimal> percents, Dictionary<int, decimal> originals, CancellationToken ct)
    {
        var selected = podIds.ToHashSet();
        var pods = await db.Pods.Include(p => p.Members)
            .Where(p => selected.Contains(p.Id) || p.Members.Any(m => m.PersonId == personId)).ToListAsync(ct);
        foreach (var pod in pods)
        {
            var membership = pod.Members.SingleOrDefault(m => m.PersonId == personId);
            var percent = percents.GetValueOrDefault(pod.Id, membership?.MembershipPercent ?? 100m);
            if (selected.Contains(pod.Id) && originals.TryGetValue(pod.Id, out var original) && percent == original) continue;
            if (selected.Contains(pod.Id) ? membership?.MembershipPercent == percent : membership is null) continue;
            var before = pod.Members.Select(m => new { m.PersonId, m.MembershipPercent }).ToArray();
            if (!selected.Contains(pod.Id)) pod.Members.Remove(membership!);
            else if (membership is not null) membership.MembershipPercent = percent;
            else pod.Members.Add(new PodMember { PersonId = personId, MembershipPercent = percent });
            audit.Record(nameof(Pod), pod.Id, AuditActions.Update, new
            {
                Operation = "PersonMembership", PersonId = personId,
                Before = new { Memberships = before },
                After = new { Memberships = pod.Members.Select(m => new { m.PersonId, m.MembershipPercent }).ToArray() }
            });
        }
        return pods.SelectMany(p => p.Members).Where(m => m.PersonId == personId).Sum(m => m.MembershipPercent);
    }

    private static object Snapshot(Person p) =>
        new { p.DisplayName, p.ExternalIds, p.ResourceTypeId, p.BusinessUnitId, p.SeniorityId, p.Location, p.ResourcingClassId, p.VendorId, p.IsActive };

    [HttpPost]
    public Task<IActionResult> BulkDelete(int[] ids, CancellationToken ct) => BulkDeleteRows(
        db, db.People, ids, x => p => x.Contains(p.Id),
        async (p, c) => !(await db.ActualEntries.AnyAsync(e => e.PersonId == p.Id, c) || await db.PodMembers.AnyAsync(e => e.PersonId == p.Id, c)),
        p => p.DisplayName,
        p => audit.Record(nameof(Person), p.Id, AuditActions.Delete, new { p.DisplayName }),
        "person", "people", "has imported actuals; deactivate instead", ct);

    [HttpPost]
    public Task<IActionResult> BulkActivate(int[] ids, CancellationToken ct) => SetActive(ids, true, ct);

    [HttpPost]
    public Task<IActionResult> BulkDeactivate(int[] ids, CancellationToken ct) => SetActive(ids, false, ct);

    private Task<IActionResult> SetActive(int[] ids, bool active, CancellationToken ct) => BulkSetActive(
        db, db.People, ids, x => p => x.Contains(p.Id),
        p => p.IsActive, (p, a) => p.IsActive = a,
        (p, a) => audit.Record(nameof(Person), p.Id, AuditActions.Update, new { Before = new { IsActive = !a }, After = new { IsActive = a } }),
        active, "person", "people", ct);
}
