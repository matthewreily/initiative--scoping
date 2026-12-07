using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using InitiativeScoping.Application.Abstractions;
using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Web.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace InitiativeScoping.Web.Controllers;

public partial class InitiativesController
{
    private IDataProtector SizingProtector => HttpContext.RequestServices.GetRequiredService<IDataProtectionProvider>()
        .CreateProtector("ApplySize.Preview.v1");

    [HttpPost]
    public Task<IActionResult> ApplySize(int id, ApplySizeModel model, CancellationToken ct) =>
        ApplySizeCore(id, model, null, ct);

    [HttpPost]
    public async Task<IActionResult> ConfirmApplySize(int id, ApplySizeModel model, string proof, CancellationToken ct)
    {
        string fingerprint;
        try { fingerprint = SizingProtector.Unprotect(proof ?? ""); }
        catch (CryptographicException) { return BadRequest("The preview is invalid. Generate a new Apply Size preview."); }
        try
        {
            return await ApplySizeCore(id, model, fingerprint, ct);
        }
        catch (Exception ex) when (ex is DbUpdateException or SqliteException or PostgresException)
        {
            HttpContext.RequestServices.GetRequiredService<ILogger<InitiativesController>>()
                .LogWarning(ex, "Apply Size could not commit safely for initiative {InitiativeId}", id);
            db.ChangeTracker.Clear();
            ModelState.Clear();
            ModelState.AddModelError("", "The plan could not be saved safely; data may have changed. Review this fresh preview.");
            return await ApplySizeCore(id, model, null, ct, forcePreview: true);
        }
    }

    private string SizingFingerprint(int id, ApplySizeModel request, WorkCalendar calendar)
    {
        var rows = db.ChangeTracker.Entries()
            .Where(e => e.Entity is Initiative or Phase or InitiativeAllocation or InitiativeAllocationPerson
                or InitiativeBusinessUnit or AllocationTemplate or AllocationTemplateLine or SizingConversion
                or ResourceType or SeniorityLevel or ResourcingClass or Vendor or Pod or InitiativeNonLaborCost)
            .Select(e => new
            {
                Type = e.Metadata.Name,
                Values = JsonSerializer.Serialize(e.Properties.OrderBy(p => p.Metadata.Name, StringComparer.Ordinal)
                    .ToDictionary(p => p.Metadata.Name, p => p.CurrentValue))
            })
            .OrderBy(e => e.Type, StringComparer.Ordinal).ThenBy(e => e.Values, StringComparer.Ordinal).ToArray();
        var json = JsonSerializer.Serialize(new
        {
            id, currentUser.UserId, request.Method, request.SizeKey, request.Location, request.BusinessUnitId,
            request.ResourcingClassId, request.VendorId, request.Replace, calendar.HoursPerDay,
            Holidays = calendar.Holidays.Order().ToArray(), Rows = rows
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    private static List<ApplySizePreviewRow> SizingRows(IEnumerable<InitiativeAllocation> allocations, bool created) =>
        allocations.OrderBy(a => a.Phase?.Sequence).ThenBy(a => a.Phase?.Name, StringComparer.Ordinal)
            .ThenBy(a => a.ResourceType?.Name, StringComparer.Ordinal).ThenBy(a => a.Seniority?.Name, StringComparer.Ordinal)
            .ThenBy(a => a.Id)
            .Select(a => new ApplySizePreviewRow(a.Id, a.Phase?.Name ?? $"Phase #{a.PhaseId}",
                a.ResourceType?.Name ?? $"Resource type #{a.ResourceTypeId}", a.Seniority?.Name ?? $"Seniority #{a.SeniorityId}",
                a.Phase?.PlannedStart, a.Phase?.PlannedEnd, a.Quantity, a.AllocationPercent, a.EstimatedHours,
                created ? "Template" : a.PodId is null ? "Manual / template (edit history unavailable)"
                : $"Pod: {a.Pod?.Name ?? a.PodId.ToString()}" + (a.PodWrittenAllocationPercent is null || a.PodWrittenEstimatedHours is null
                    ? " · edit history unknown" : a.AllocationPercent != a.PodWrittenAllocationPercent || a.EstimatedHours != a.PodWrittenEstimatedHours
                        ? " · hand-edited hours/%" : ""))).ToList();
}
