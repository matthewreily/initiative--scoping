using InitiativeScoping.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace InitiativeScoping.Web.Areas.Admin.Controllers;

public class LocationsController(AppDbContext db) : AdminControllerBase
{
    public async Task<IActionResult> Index(CancellationToken ct) =>
        View(await new CatalogMergePlanner(db).LocationsAsync(ct));
}
