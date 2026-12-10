using System.Globalization;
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

    public async Task<IActionResult> ReportCsv(string? filter, CancellationToken ct) =>
        File(PodReportCsv.Create(await Load(filter, ct)), "text/csv", "pods-condensed.csv");

    private async Task<PodReportsModel> Load(string? filter, CancellationToken ct)
    {
        filter = filter?.Trim() ?? string.Empty;
        var query = db.Pods.AsNoTracking().Where(p => p.IsActive);
        var pods = await query.Include(p => p.BusinessUnit)
            .Include(p => p.ScrumMaster).Include(p => p.ProductManager).Include(p => p.EngineeringLeader)
            .Include(p => p.Members).ThenInclude(m => m.Person).ThenInclude(p => p!.ResourceType)
            .Include(p => p.Members).ThenInclude(m => m.Person).ThenInclude(p => p!.ResourcingClass)
            .Include(p => p.Platforms).ThenInclude(p => p.Platform)
            .Include(p => p.Applications).ThenInclude(a => a.SoftwareApplication)
            .OrderBy(p => p.Name).AsSplitQuery().ToListAsync(ct);
        var matches = pods.Where(p => filter.Length == 0
            || CultureInfo.InvariantCulture.CompareInfo.IndexOf(p.Name, filter, CompareOptions.IgnoreCase) >= 0
            || CultureInfo.InvariantCulture.CompareInfo.IndexOf(p.BusinessUnit!.Name, filter, CompareOptions.IgnoreCase) >= 0);
        return new(filter, matches.Select(PodReportRow.From).ToList());
    }
}
