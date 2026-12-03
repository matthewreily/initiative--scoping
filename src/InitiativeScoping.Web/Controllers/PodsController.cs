using InitiativeScoping.Infrastructure.Persistence;
using InitiativeScoping.Web.Models;
using InitiativeScoping.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InitiativeScoping.Web.Controllers;

[Authorize]
public class PodsController(AppDbContext db) : Controller
{
    public async Task<IActionResult> Index(string? filter, CancellationToken ct) => View(await Load(filter, ct));

    public async Task<IActionResult> Report(string? filter, CancellationToken ct) => View(await Load(filter, ct));

    public async Task<IActionResult> DirectoryPdf(string? filter, CancellationToken ct) =>
        File(PodReportPdf.Create(await Load(filter, ct), condensed: false), "application/pdf", "pods-directory.pdf");

    public async Task<IActionResult> ReportPdf(string? filter, CancellationToken ct) =>
        File(PodReportPdf.Create(await Load(filter, ct), condensed: true), "application/pdf", "pods-condensed.pdf");

    private async Task<PodReportsModel> Load(string? filter, CancellationToken ct)
    {
        filter = filter?.Trim() ?? string.Empty;
        var query = db.Pods.AsNoTracking().Where(p => p.IsActive);
        if (filter.Length > 0)
        {
            var term = filter.ToLowerInvariant();
            query = query.Where(p => p.Name.ToLower().Contains(term) || p.BusinessUnit!.Name.ToLower().Contains(term));
        }
        var pods = await query.Include(p => p.BusinessUnit)
            .Include(p => p.Members).ThenInclude(m => m.Person).ThenInclude(p => p!.ResourceType)
            .Include(p => p.Members).ThenInclude(m => m.Person).ThenInclude(p => p!.ResourcingClass)
            .Include(p => p.Platforms).ThenInclude(p => p.Platform)
            .Include(p => p.Applications).ThenInclude(a => a.SoftwareApplication)
            .OrderBy(p => p.Name).AsSplitQuery().ToListAsync(ct);
        return new(filter, pods.Select(PodReportRow.From).ToList());
    }
}
