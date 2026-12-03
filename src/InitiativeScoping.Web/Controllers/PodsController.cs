using InitiativeScoping.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InitiativeScoping.Web.Controllers;

[Authorize]
public class PodsController(AppDbContext db) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct) => View(await db.Pods.AsNoTracking().Where(p => p.IsActive)
        .Include(p => p.BusinessUnit).Include(p => p.Members).ThenInclude(m => m.Person)
        .Include(p => p.Platforms).ThenInclude(p => p.Platform)
        .Include(p => p.Applications).ThenInclude(a => a.SoftwareApplication).ThenInclude(a => a!.Platform)
        .OrderBy(p => p.Name).AsSplitQuery().ToListAsync(ct));
}
