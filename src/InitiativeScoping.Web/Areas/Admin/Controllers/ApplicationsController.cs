using InitiativeScoping.Application.Abstractions;
using InitiativeScoping.Application.People;
using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Infrastructure.Persistence;
using InitiativeScoping.Web.Areas.Admin.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InitiativeScoping.Web.Areas.Admin.Controllers;

public class ApplicationsController(AppDbContext db, IAuditLog audit) : AdminControllerBase
{
    public async Task<IActionResult> Index(CancellationToken ct) => View(await db.Applications.OrderBy(x => x.Name).ToListAsync(ct));
    public async Task<IActionResult> Create(CancellationToken ct) => View("Edit", await Populate(new ApplicationEditModel(), ct));
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var app = await db.Applications.FindAsync([id], ct);
        return app is null ? NotFound() : View(await Populate(new ApplicationEditModel { Id = id, Name = app.Name, IsActive = app.IsActive, PlatformId = app.PlatformId }, ct));
    }

    [HttpPost]
    public Task<IActionResult> Create(ApplicationEditModel model, CancellationToken ct) => Save(0, model, ct);
    [HttpPost]
    public Task<IActionResult> Edit(int id, ApplicationEditModel model, CancellationToken ct) => Save(id, model, ct);

    private async Task<IActionResult> Save(int id, ApplicationEditModel model, CancellationToken ct)
    {
        model.Name ??= "";
        model.Id = id;
        if (PeopleCsv.IsUnsafeSpreadsheetText(model.Name))
            ModelState.AddModelError(nameof(model.Name), "Names cannot start with =, +, - or @, or contain tab/newline characters because they are unsafe in spreadsheet exports.");
        if (model.Name.IndexOfAny([';', ':']) >= 0)
            ModelState.AddModelError(nameof(model.Name), "Application names cannot contain ';' or ':' because these characters separate names in People CSV files.");
        var app = id == 0 ? new SoftwareApplication { Name = "" } : await db.Applications.FindAsync([id], ct);
        if (app is null) return NotFound();
        if (await db.Applications.AnyAsync(x => x.Id != id && x.Name.ToLower() == model.Name.Trim().ToLower(), ct))
            ModelState.AddModelError(nameof(model.Name), "An application with this name already exists.");
        if (model.PlatformId is int platformId && !await db.Platforms.AnyAsync(x => x.Id == platformId && (x.IsActive || x.Id == app.PlatformId), ct))
            ModelState.AddModelError(nameof(model.PlatformId), "Choose an active platform or no platform.");
        if (!ModelState.IsValid) return View("Edit", await Populate(model, ct));
        var before = new { app.Name, app.IsActive, app.PlatformId };
        app.Name = model.Name.Trim();
        app.IsActive = model.IsActive;
        var removed = new List<string>();
        if (app.PlatformId != model.PlatformId && model.PlatformId is int newPlatformId)
        {
            var links = await db.PodApplications.Include(x => x.Pod).Where(x => x.ApplicationId == id && !db.PodPlatforms.Any(p => p.PodId == x.PodId && p.PlatformId == newPlatformId)).ToListAsync(ct);
            foreach (var link in links)
            {
                removed.Add($"{link.Pod!.Name} → {app.Name}");
                audit.Record(nameof(Pod), link.PodId, AuditActions.Update, new { Operation = "RemovePodApplication", link.ApplicationId, Reason = "Application platform changed" });
            }
            db.PodApplications.RemoveRange(links);
        }
        app.PlatformId = model.PlatformId;
        if (id == 0) db.Applications.Add(app);
        await db.SaveChangesAsync(ct);
        audit.Record(nameof(SoftwareApplication), app.Id, id == 0 ? AuditActions.Create : AuditActions.Update, new { Before = before, After = new { app.Name, app.IsActive, app.PlatformId } });
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess("Application saved." + (removed.Count == 0 ? "" : " Removed pod-app links: " + string.Join("; ", removed) + "."));
    }

    private async Task<ApplicationEditModel> Populate(ApplicationEditModel model, CancellationToken ct)
    {
        model.Platforms = await db.Platforms.Where(x => x.IsActive || x.Id == model.PlatformId).OrderBy(x => x.Name).ToListAsync(ct);
        return model;
    }

    [HttpPost]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var app = await db.Applications.FindAsync([id], ct);
        if (app is null) return NotFound();
        if (await db.PodApplications.AnyAsync(x => x.ApplicationId == id, ct) || await db.InitiativeApplications.AnyAsync(x => x.ApplicationId == id, ct))
            return RedirectWithError("Application is referenced; deactivate it instead.");
        db.Applications.Remove(app);
        audit.Record(nameof(SoftwareApplication), id, AuditActions.Delete, new { app.Name });
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess("Application deleted.");
    }
}
