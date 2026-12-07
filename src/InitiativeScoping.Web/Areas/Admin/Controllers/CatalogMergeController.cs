using System.Data;
using System.Security.Cryptography;
using InitiativeScoping.Application.Abstractions;
using InitiativeScoping.Infrastructure.Persistence;
using InitiativeScoping.Web.Areas.Admin.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace InitiativeScoping.Web.Areas.Admin.Controllers;

public class CatalogMergeController(AppDbContext db, IAuditLog audit, IDataProtectionProvider protection,
    ILogger<CatalogMergeController> logger) : AdminControllerBase
{
    private IDataProtector Protector => protection.CreateProtector("CatalogMerge.Preview.v1");

    public async Task<IActionResult> Index(string catalog, CancellationToken ct)
    {
        if (!CatalogMergePlanner.Known(catalog)) return NotFound();
        return View(await new CatalogMergePlanner(db).SelectionAsync(new CatalogMergeRequest { Catalog = catalog }, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Preview(CatalogMergeRequest request, CancellationToken ct)
    {
        if (!CatalogMergePlanner.Known(request.Catalog)) return NotFound();
        var plan = await new CatalogMergePlanner(db).BuildAsync(request, ct);
        if (!ModelState.IsValid || plan.Model.Errors.Count > 0)
        {
            foreach (var error in plan.Model.Errors) ModelState.AddModelError("", error);
            return View("Index", plan.Model);
        }
        return PreviewView(plan);
    }

    [HttpPost]
    public async Task<IActionResult> Confirm(CatalogMergeRequest request, string proof,
        [Bind(Prefix = "rateChoices")] Dictionary<int, int> rateChoices, CancellationToken ct)
    {
        if (!CatalogMergePlanner.Known(request.Catalog)) return NotFound();
        string fingerprint;
        try { fingerprint = Protector.Unprotect(proof ?? ""); }
        catch (CryptographicException) { return BadRequest("The preview is invalid. Generate a new merge preview."); }
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var plan = await new CatalogMergePlanner(db).BuildAsync(request, ct);
            if (plan.Model.Errors.Count > 0 || !string.Equals(plan.Fingerprint, fingerprint, StringComparison.Ordinal))
            {
                ModelState.Clear();
                ModelState.AddModelError("", "Data changed since this preview. Review the updated preview and confirm again.");
                return PreviewView(plan);
            }
            if (rateChoices.Count != plan.Model.Conflicts.Count ||
                plan.Model.Conflicts.Any(c => !rateChoices.TryGetValue(c.Key, out var id) || !c.Entries.Any(x => x.Id == id)))
                ModelState.AddModelError("", "Choose exactly one rate to keep for every rate-card conflict.");
            if (!ModelState.IsValid) return PreviewView(plan);
            plan.UpdateCounts(rateChoices);
            await plan.ApplyAsync(rateChoices, ct);
            audit.Record("CatalogMerge", plan.Model.IsLocation ? plan.Model.TargetName : request.TargetId, "Merge", new
            {
                request.Catalog, request.SourceIds, request.TargetId, request.SourceLocations, request.TargetLocation,
                plan.Model.SourceNames, plan.Model.TargetName, plan.Model.Counts, RateChoices = rateChoices,
                plan.Model.Collapses, plan.Model.RemovedPodApplications, plan.Model.FrozenReferences
            });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return RedirectWithSuccess($"Merged into '{plan.Model.TargetName}'. Frozen history was preserved.",
                "Index", new { controller = request.Catalog });
        }
        catch (Exception ex) when (ex is DbUpdateException or SqliteException or PostgresException)
        {
            logger.LogWarning(ex, "Catalog merge could not commit safely for {Catalog}", request.Catalog);
            db.ChangeTracker.Clear();
            ModelState.Clear();
            ModelState.AddModelError("", "The merge could not be saved safely; data may have changed. Review this fresh preview.");
            return PreviewView(await new CatalogMergePlanner(db).BuildAsync(request, ct));
        }
    }

    private IActionResult PreviewView(CatalogMergePlanner.CatalogMergePlan plan)
    {
        plan.Model.Proof = plan.Model.Errors.Count == 0 ? Protector.Protect(plan.Fingerprint) : "";
        return View("Preview", plan.Model);
    }
}
