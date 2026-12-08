using InitiativeScoping.Application.Abstractions;
using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Infrastructure.Persistence;
using InitiativeScoping.Web.Areas.Admin.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InitiativeScoping.Web.Areas.Admin.Controllers;

public class PlatformsController(AppDbContext db, IAuditLog audit) : AdminControllerBase
{
    public async Task<IActionResult> Index(string? search, string? state, int page = 1, int? size = null, CancellationToken ct = default)
    {
        var filter = await CatalogListFilter.LoadAsync(db.Platforms.Select(x => new CatalogName { Id = x.Id, Name = x.Name, IsActive = x.IsActive }), search, state, page, size, ct);
        var items = await db.Platforms.AsNoTracking().Include(x => x.Applications).Where(x => filter.Ids.Contains(x.Id)).ToListAsync(ct);
        return View(new CatalogIndexModel<Platform>(items.OrderBy(x => filter.Ids.IndexOf(x.Id)).ToList(), filter));
    }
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
