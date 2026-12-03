using InitiativeScoping.Application.Abstractions;
using InitiativeScoping.Application.People;
using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Infrastructure.Persistence;
using InitiativeScoping.Web.Areas.Admin.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InitiativeScoping.Web.Areas.Admin.Controllers;

public class PlatformsController(AppDbContext db, IAuditLog audit) : AdminControllerBase
{
    public async Task<IActionResult> Index(CancellationToken ct) => View(await db.Platforms.Include(x => x.Applications).OrderBy(x => x.Name).ToListAsync(ct));
    public IActionResult Create() => View("Edit", new PlatformEditModel());
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var platform = await db.Platforms.FindAsync([id], ct);
        return platform is null ? NotFound() : View(new PlatformEditModel { Id = id, Name = platform.Name, IsActive = platform.IsActive, Description = platform.Description });
    }

    [HttpPost]
    public Task<IActionResult> Create(PlatformEditModel model, CancellationToken ct) => Save(0, model, ct);
    [HttpPost]
    public Task<IActionResult> Edit(int id, PlatformEditModel model, CancellationToken ct) => Save(id, model, ct);

    private async Task<IActionResult> Save(int id, PlatformEditModel model, CancellationToken ct)
    {
        model.Name ??= "";
        model.Id = id;
        if (PeopleCsv.IsUnsafeSpreadsheetText(model.Name))
            ModelState.AddModelError(nameof(model.Name), "Names cannot start with =, +, - or @, or contain tab/newline characters because they are unsafe in spreadsheet exports.");
        if (model.Name.IndexOfAny([';', ':']) >= 0)
            ModelState.AddModelError(nameof(model.Name), "Platform names cannot contain ';' or ':' because these characters separate names in People CSV files.");
        var platform = id == 0 ? new Platform { Name = "" } : await db.Platforms.FindAsync([id], ct);
        if (platform is null) return NotFound();
        if (await db.Platforms.AnyAsync(x => x.Id != id && x.Name.ToLower() == model.Name.Trim().ToLower(), ct))
            ModelState.AddModelError(nameof(model.Name), "A platform with this name already exists.");
        if (!ModelState.IsValid) return View("Edit", model);
        var before = new { platform.Name, platform.IsActive, platform.Description };
        platform.Name = model.Name.Trim();
        platform.IsActive = model.IsActive;
        platform.Description = model.Description?.Trim();
        if (id == 0) db.Platforms.Add(platform);
        await db.SaveChangesAsync(ct);
        audit.Record(nameof(Platform), platform.Id, id == 0 ? AuditActions.Create : AuditActions.Update, new { Before = before, After = new { platform.Name, platform.IsActive, platform.Description } });
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess("Platform saved.");
    }

    [HttpPost]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var platform = await db.Platforms.FindAsync([id], ct);
        if (platform is null) return NotFound();
        if (await db.Applications.AnyAsync(x => x.PlatformId == id, ct) || await db.PodPlatforms.AnyAsync(x => x.PlatformId == id, ct) || await db.InitiativePlatforms.AnyAsync(x => x.PlatformId == id, ct))
            return RedirectWithError("Platform is referenced; deactivate it instead.");
        db.Platforms.Remove(platform);
        audit.Record(nameof(Platform), id, AuditActions.Delete, new { platform.Name });
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess("Platform deleted.");
    }
}
