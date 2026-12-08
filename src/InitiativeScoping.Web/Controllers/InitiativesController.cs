using InitiativeScoping.Application;
using InitiativeScoping.Application.Abstractions;
using InitiativeScoping.Application.Initiatives;
using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Domain.Enums;
using InitiativeScoping.Domain.Services;
using InitiativeScoping.Infrastructure.Persistence;
using InitiativeScoping.Web.Models;
using InitiativeScoping.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace InitiativeScoping.Web.Controllers;

[Authorize(Policy = AppPolicies.CanView)]
[AutoValidateAntiforgeryToken]
public partial class InitiativesController(AppDbContext db, ICurrentUser currentUser, IAuditLog audit, TimeProvider clock, IConfiguration config, IWorkCalendar workCalendar, IUserDirectory users, IDirectorySearch directorySearch) : Controller
{
    private const string Entity = nameof(Initiative);
    private const string ScopeLockedMessage = "Scope is locked; it can only change in Draft or during an approved re-baseline.";

    // ----- List / create / edit -----

    public async Task<IActionResult> Index(InitiativeStatus? status, int? businessUnitId, string? search, CancellationToken ct, bool mine = false)
    {
        var query = db.Initiatives.Where(i => i.ScenarioOfId == null)
            .Include(i => i.BusinessUnit).Include(i => i.Phases).Include(i => i.Allocations).Include(i => i.NonLaborCosts).AsSplitQuery().AsQueryable();
        if (mine) query = query.Where(i => i.CreatedBy == currentUser.UserId || i.Members.Any(m => m.UserId == currentUser.UserId));
        ViewData["Mine"] = mine;
        if (status is not null)
        {
            query = query.Where(i => i.Status == status);
        }

        if (businessUnitId is not null)
        {
            query = query.Where(i => i.BusinessUnitId == businessUnitId);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(i => i.Name.ToLower().Contains(term));
        }

        var initiatives = await query.OrderByDescending(i => i.Id).ToListAsync(ct);
        var cards = await LoadRateCardsAsync(ct);
        var items = initiatives.Select(i =>
        {
            var forecast = ForecastCalculator.Calculate(i, cards);
            return new InitiativeListItem
            {
                Initiative = i, PhaseCount = i.Phases.Count,
                TotalHours = forecast.TotalHours, TotalCost = forecast.TotalCost, IsComplete = forecast.IsComplete,
                RunRate = RunRateCalculator.Calculate(i, forecast.TotalCost)
            };
        }).ToList();

        return View(new InitiativeIndexModel
        {
            Items = items, Status = status, BusinessUnitId = businessUnitId, Search = search,
            BusinessUnits = await BusinessUnitListAsync(ct, includeInactive: true),
            CanCreate = InitiativeAccess.CanCreate(currentUser)
        });
    }

    [Authorize(Policy = AppPolicies.CanEdit)]
    public async Task<IActionResult> Create(CancellationToken ct)
    {
        await PopulateEditLists(ct);
        return View("Edit", new InitiativeEditModel());
    }

    [HttpPost, Authorize(Policy = AppPolicies.CanEdit)]
    public async Task<IActionResult> Create(InitiativeEditModel model, CancellationToken ct)
    {
        await ValidateInitiative(model, ct);
        if (!ModelState.IsValid)
        {
            await PopulateEditLists(ct);
            return View("Edit", model);
        }

        var initiative = new Initiative
        {
            Name = model.Name.Trim(),
            Description = model.Description?.Trim(),
            BusinessUnitId = model.BusinessUnitId,
            SponsoringTeam = model.SponsoringTeam?.Trim(),
            SizingMethod = model.SizingMethod,
            SizeKey = model.SizingMethod == SizingMethod.Direct ? null : model.SizeKey?.Trim(),
            PlanningMode = model.PlanningMode,
            TargetStart = model.TargetStart,
            TargetEnd = model.PlanningMode == PlanningMode.FixedDuration ? model.TargetEnd : null,
            VarianceThresholdPct = model.VarianceThresholdPct,
            ContingencyPct = model.ContingencyPct,
            EstimateConfidence = model.EstimateConfidence,
            ApprovedBudget = model.ApprovedBudget,
            BudgetFiscalYear = NormalizeFiscalYear(model.BudgetFiscalYear),
            CreatedBy = currentUser.UserId,
            CreatedAt = clock.GetUtcNow()
        };
        initiative.Members.Add(new InitiativeMember { UserId = currentUser.UserId, Role = InitiativeMemberRole.Owner });
        SyncParticipants(initiative, model.ParticipatingBusinessUnitIds);
        db.Initiatives.Add(initiative);
        await db.SaveChangesAsync(ct);
        audit.Record(Entity, initiative.Id, AuditActions.Create, new { initiative.Name, initiative.BusinessUnitId, ParticipatingBusinessUnitIds = initiative.ParticipatingBusinessUnitIds.ToList(), initiative.SizingMethod, initiative.SizeKey, initiative.PlanningMode, initiative.TargetStart, initiative.TargetEnd, initiative.ApprovedBudget, initiative.BudgetFiscalYear });
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess($"Initiative '{initiative.Name}' created. Add phases and allocations to build the forecast.", initiative.Id);
    }

    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var initiative = await LoadAsync(id, ct);
        if (initiative is null)
        {
            return NotFound();
        }

        if (!InitiativeAccess.CanEdit(currentUser, initiative))
        {
            return Forbid();
        }

        await PopulateEditLists(ct);
        return View(new InitiativeEditModel
        {
            Id = initiative.Id, Name = initiative.Name, Description = initiative.Description, BusinessUnitId = initiative.BusinessUnitId,
            ParticipatingBusinessUnitIds = initiative.ParticipatingBusinessUnits.Select(p => p.BusinessUnitId).ToList(),
            SponsoringTeam = initiative.SponsoringTeam, SizingMethod = initiative.SizingMethod, SizeKey = initiative.SizeKey,
            PlanningMode = initiative.PlanningMode, TargetStart = initiative.TargetStart, TargetEnd = initiative.TargetEnd,
            VarianceThresholdPct = initiative.VarianceThresholdPct, ContingencyPct = initiative.ContingencyPct, EstimateConfidence = initiative.EstimateConfidence,
            ApprovedBudget = initiative.ApprovedBudget, BudgetFiscalYear = initiative.BudgetFiscalYear
        });
    }

    [HttpPost]
    public async Task<IActionResult> Edit(int id, InitiativeEditModel model, CancellationToken ct)
    {
        var initiative = await LoadAsync(id, ct);
        if (initiative is null)
        {
            return NotFound();
        }

        if (!InitiativeAccess.CanEdit(currentUser, initiative))
        {
            return Forbid();
        }

        model.Id = id;
        await ValidateInitiative(model, ct);
        var removedParticipants = initiative.ParticipatingBusinessUnitIds
            .Except(model.ParticipatingBusinessUnitIds.Append(model.BusinessUnitId))
            .ToList();
        var orphaned = initiative.Allocations.Where(a => removedParticipants.Contains(a.BusinessUnitId)).ToList();
        if (orphaned.Count > 0)
        {
            var names = await db.BusinessUnits.Where(b => orphaned.Select(a => a.BusinessUnitId).Contains(b.Id)).Select(b => b.Name).ToListAsync(ct);
            ModelState.AddModelError(nameof(model.ParticipatingBusinessUnitIds),
                $"{orphaned.Count} allocation(s) are resourced from {string.Join(", ", names)}; reassign or remove them before dropping that business unit.");
        }

        if (removedParticipants.Count > 0 && !InitiativeAccess.IsScopeEditable(initiative))
        {
            ModelState.AddModelError(nameof(model.ParticipatingBusinessUnitIds), ScopeLockedMessage);
        }

        var scheduleChanged = initiative.PlanningMode != model.PlanningMode || initiative.TargetStart != model.TargetStart || initiative.TargetEnd != model.TargetEnd;
        if (scheduleChanged && !InitiativeAccess.IsScopeEditable(initiative))
        {
            ModelState.AddModelError(nameof(model.TargetStart), ScopeLockedMessage);
        }

        if (model.PlanningMode == PlanningMode.FixedDuration && model.TargetEnd is not null && initiative.Phases.Count > 0)
        {
            var tiling = DurationCalculator.ValidateTiling(model.TargetStart, model.TargetEnd.Value, initiative.Phases);
            if (tiling is not null)
            {
                ModelState.AddModelError(nameof(model.TargetEnd), $"Existing phases must tile the new window: {tiling} Adjust the phases first.");
            }
        }

        if (!ModelState.IsValid)
        {
            await PopulateEditLists(ct);
            return View(model);
        }

        var before = Snapshot(initiative);
        initiative.Name = model.Name.Trim();
        initiative.Description = model.Description?.Trim();
        initiative.BusinessUnitId = model.BusinessUnitId;
        SyncParticipants(initiative, model.ParticipatingBusinessUnitIds);
        initiative.SponsoringTeam = model.SponsoringTeam?.Trim();
        initiative.SizingMethod = model.SizingMethod;
        initiative.SizeKey = model.SizingMethod == SizingMethod.Direct ? null : model.SizeKey?.Trim();
        initiative.PlanningMode = model.PlanningMode;
        initiative.TargetStart = model.TargetStart;
        initiative.TargetEnd = model.PlanningMode == PlanningMode.FixedDuration ? model.TargetEnd : null;
        initiative.VarianceThresholdPct = model.VarianceThresholdPct;
        initiative.ContingencyPct = model.ContingencyPct;
        initiative.EstimateConfidence = model.EstimateConfidence;
        initiative.ApprovedBudget = model.ApprovedBudget;
        initiative.BudgetFiscalYear = NormalizeFiscalYear(model.BudgetFiscalYear);
        var recomputed = 0;
        if (scheduleChanged && initiative.PlanningMode == PlanningMode.FixedDuration)
        {
            var calendar = await workCalendar.GetAsync(ct);
            // Allocations created in effort-driven mode keep their hours: derive the staffing % that reproduces them.
            foreach (var allocation in initiative.Allocations.Where(a => a.AllocationPercent is null))
            {
                var phase = initiative.Phases.First(p => p.Id == allocation.PhaseId);
                allocation.AllocationPercent = DurationCalculator.PercentFor(
                    allocation.EstimatedHours,
                    DurationCalculator.WorkingDays(phase.PlannedStart, phase.PlannedEnd, calendar.Holidays), calendar.HoursPerDay);
            }

            recomputed = RecomputeFixedDurationHours(initiative, initiative.Allocations, calendar);
        }
        else if (scheduleChanged && initiative.PlanningMode == PlanningMode.EffortDriven)
        {
            foreach (var allocation in initiative.Allocations)
            {
                allocation.AllocationPercent = null;
            }
        }

        audit.Record(Entity, initiative.Id, AuditActions.Update, new { Before = before, After = Snapshot(initiative), RecomputedAllocations = recomputed });
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess(recomputed > 0 ? $"Initiative updated; {recomputed} allocation hour value(s) recomputed from the fixed-duration schedule." : "Initiative updated.", id);
    }

    [HttpPost]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var initiative = await LoadAsync(id, ct);
        if (initiative is null)
        {
            return NotFound();
        }

        if (!InitiativeAccess.CanManage(currentUser, initiative))
        {
            return Forbid();
        }

        if (!InitiativeLifecycle.CanDelete(initiative.Status))
        {
            return RedirectWithError("Only Draft or Cancelled initiatives can be deleted; cancel it first.", id);
        }

        if (await db.ActualEntries.AnyAsync(a => a.InitiativeId == id, ct) || await db.ActualAdjustments.AnyAsync(a => a.InitiativeId == id, ct))
        {
            return RedirectWithError("This initiative has recorded actuals and cannot be deleted; keep it Cancelled for the financial record.", id);
        }

        var scenarios = await db.Initiatives.Where(s => s.ScenarioOfId == id)
            .Include(s => s.Allocations).Include(s => s.Phases).Include(s => s.NonLaborCosts).Include(s => s.ParticipatingBusinessUnits)
            .AsSplitQuery().ToListAsync(ct);
        foreach (var scenario in scenarios)
        {
            db.InitiativeAllocations.RemoveRange(scenario.Allocations);
            db.InitiativeNonLaborCosts.RemoveRange(scenario.NonLaborCosts);
            db.Phases.RemoveRange(scenario.Phases);
            db.InitiativeBusinessUnits.RemoveRange(scenario.ParticipatingBusinessUnits);
            db.Initiatives.Remove(scenario);
            audit.Record(Entity, scenario.Id, AuditActions.Delete, new { scenario.Name, Scenario = true, ParentDeleted = id });
        }

        db.ChangeRequests.RemoveRange(await db.ChangeRequests.Where(c => c.InitiativeId == id).ToListAsync(ct));
        db.InitiativeNotes.RemoveRange(await db.InitiativeNotes.Where(n => n.InitiativeId == id).ToListAsync(ct));
        db.RebaselineRequests.RemoveRange(initiative.RebaselineRequests);
        db.ActivationRequests.RemoveRange(initiative.ActivationRequests);
        db.ForecastBaselines.RemoveRange(initiative.Baselines);
        db.InitiativeAllocations.RemoveRange(initiative.Allocations);
        db.InitiativeNonLaborCosts.RemoveRange(initiative.NonLaborCosts);
        db.Phases.RemoveRange(initiative.Phases);
        db.InitiativeBusinessUnits.RemoveRange(initiative.ParticipatingBusinessUnits);
        db.Initiatives.Remove(initiative);
        audit.Record(Entity, initiative.Id, AuditActions.Delete, new { initiative.Name, initiative.Status, Baselines = initiative.Baselines.Count });
        await db.SaveChangesAsync(ct);
        TempData["Success"] = $"Initiative '{initiative.Name}' deleted.";
        return initiative.ScenarioOfId is { } parentId
            ? RedirectToAction(nameof(Details), new { id = parentId })
            : RedirectToAction(nameof(Index));
    }

    // ----- Details -----

    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        var initiative = await LoadAsync(id, ct, includeHistory: true);
        if (initiative is null)
        {
            return NotFound();
        }

        var cards = await LoadRateCardsAsync(ct);
        var forecast = ForecastCalculator.Calculate(initiative, cards);
        var typeNames = await db.ResourceTypes.ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var phaseNames = initiative.Phases.ToDictionary(p => p.Id, p => p.Name);
        var orderedPhases = initiative.Phases.OrderBy(p => p.Sequence).ThenBy(p => p.PlannedStart).ToList();
        var actuals = await db.LoadActualsAsync(initiative, config.GetValue<decimal?>(ActualsQueries.DefaultThresholdKey), ct);
        var unmappedForProjects = await db.ActualEntries.CountAsync(e => e.InitiativeId == id && e.IsUnmapped, ct);
        var calendar = await workCalendar.GetAsync(ct);
        var fixedDuration = initiative.PlanningMode == PlanningMode.FixedDuration && initiative.TargetEnd is not null
            ? BuildFixedDurationSummary(initiative, orderedPhases, forecast, calendar)
            : null;
        var nextPhaseStart = orderedPhases.LastOrDefault()?.PlannedEnd.AddDays(1) ?? initiative.TargetStart;
        var nextPhaseEnd = initiative.PlanningMode == PlanningMode.FixedDuration && initiative.TargetEnd is not null && initiative.TargetEnd.Value >= nextPhaseStart
            ? initiative.TargetEnd.Value
            : nextPhaseStart.AddDays(29);

        var model = new InitiativeDetailsModel
        {
            Initiative = initiative,
            Forecast = forecast,
            ByPhase = Rollup(forecast, l => phaseNames.GetValueOrDefault(l.Allocation.PhaseId, "?"),
                orderedPhases.Select(p => p.Name)),
            ByResourceType = Rollup(forecast, l => typeNames.GetValueOrDefault(l.Allocation.ResourceTypeId, "?")),
            ByClass = Rollup(forecast, l => ClassLabel(l.Allocation)),
            ByBusinessUnit = Rollup(forecast, l => l.Allocation.BusinessUnit?.Name ?? "?"),
            ByVendor = Rollup(new ForecastResult(forecast.Lines.Where(l => l.Allocation.IsVendor).ToList(), []), l => l.Allocation.Vendor?.Name ?? "(no vendor)"),
            Gantt = BuildGantt(orderedPhases),
            FixedDuration = fixedDuration,
            ResourceTypeNames = typeNames,
            NewPhase = new PhaseEditModel
            {
                InitiativeId = id,
                PlannedStart = nextPhaseStart,
                PlannedEnd = nextPhaseEnd
            },
            NewAllocation = NewAllocationModel(id, initiative.BusinessUnitId, await ActiveClassesAsync(ct)),
            NewNonLaborCost = new NonLaborCostEditModel { InitiativeId = id },
            CatalogOptions = await CatalogOptionsAsync(ct),
            CostPreviewWindows = CostPreviewWindows(initiative),
            NewMember = new MemberEditModel { InitiativeId = id },
            ApplySize = new ApplySizeModel
            {
                InitiativeId = id,
                Method = initiative.SizingMethod == SizingMethod.Direct ? SizingMethod.TShirt : initiative.SizingMethod,
                SizeKey = initiative.SizeKey ?? string.Empty,
                BusinessUnitId = initiative.BusinessUnitId
            },
            Phases = new SelectList(orderedPhases, "Id", "Name"),
            RateOptions = await BuildRateOptionsAsync(initiative, cards, ct),
            SizeOptions = await SizeOptionsAsync(ct),
            CanEdit = InitiativeAccess.CanEdit(currentUser, initiative),
            CanManage = InitiativeAccess.CanManage(currentUser, initiative),
            ScopeEditable = InitiativeAccess.IsScopeEditable(initiative),
            StaffingEditable = InitiativeAccess.IsStaffingEditable(initiative),
            CanApproveRebaseline = InitiativeAccess.CanApproveRebaseline(currentUser),
            CanApproveActivation = InitiativeAccess.CanApproveActivation(currentUser),
            CanAddNote = InitiativeAccess.CanAddNote(currentUser),
            ActivationBlockers = initiative.Status == InitiativeStatus.Draft ? InitiativeLifecycle.BaselineBlockers(initiative, forecast) : [],
            StatusTransitions = InitiativeLifecycle.AllowedTransitions(initiative.Status)
                .Where(s => !(initiative.Status == InitiativeStatus.Draft && s == InitiativeStatus.Active)).ToList(),
            Variance = actuals.Variance,
            Phasing = MonthlyPhasingCalculator.Calculate(initiative, forecast, initiative.CurrentBaseline, actuals.Entries, actuals.Adjustments),
            Fiscal = calendar.Fiscal,
            UnmappedForMappedProjects = unmappedForProjects
        };
        return View(model);
    }

    /// <summary>Read-only "why this number" page: every forecast figure traced back to its allocations, rate cards and dates.</summary>
    public async Task<IActionResult> Explain(int id, CancellationToken ct)
    {
        var initiative = await LoadAsync(id, ct);
        if (initiative is null)
        {
            return NotFound();
        }

        var cards = await LoadRateCardsAsync(ct);
        var forecast = ForecastCalculator.Calculate(initiative, cards);
        var calendar = await workCalendar.GetAsync(ct);
        var phases = initiative.Phases.OrderBy(p => p.Sequence).ThenBy(p => p.PlannedStart).ToList();
        return View(new InitiativeExplainModel
        {
            Initiative = initiative,
            Forecast = forecast,
            Phases = phases,
            ResourceTypeNames = await db.ResourceTypeNamesAsync(ct),
            HoursPerDay = calendar.HoursPerDay,
            PhaseWorkingDays = phases.ToDictionary(p => p.Id, p => DurationCalculator.WorkingDays(p.PlannedStart, p.PlannedEnd, calendar.Holidays)),
            CurrentBaseline = initiative.CurrentBaseline
        });
    }

    /// <summary>Print-friendly one-page summary (status, schedule, forecast vs. baseline/actuals, budget, cost by month) for steering packs; the browser's Print → Save as PDF produces the PDF.</summary>
    public async Task<IActionResult> OnePager(int id, CancellationToken ct)
    {
        var initiative = await LoadAsync(id, ct, includeHistory: true);
        if (initiative is null)
        {
            return NotFound();
        }

        var cards = await LoadRateCardsAsync(ct);
        var forecast = ForecastCalculator.Calculate(initiative, cards);
        var typeNames = await db.ResourceTypes.ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var phaseNames = initiative.Phases.ToDictionary(p => p.Id, p => p.Name);
        var phases = initiative.Phases.OrderBy(p => p.Sequence).ThenBy(p => p.PlannedStart).ToList();
        var actuals = await db.LoadActualsAsync(initiative, config.GetValue<decimal?>(ActualsQueries.DefaultThresholdKey), ct);
        return View(new InitiativeOnePagerModel
        {
            Initiative = initiative,
            Forecast = forecast,
            Phases = phases,
            ByPhase = Rollup(forecast, l => phaseNames.GetValueOrDefault(l.Allocation.PhaseId, "?"), phases.Select(p => p.Name)),
            ByResourceType = Rollup(forecast, l => typeNames.GetValueOrDefault(l.Allocation.ResourceTypeId, "?")),
            ByClass = Rollup(forecast, l => ClassLabel(l.Allocation)),
            ByPerson = RollupByPerson(forecast),
            Variance = actuals.Variance,
            Phasing = MonthlyPhasingCalculator.Calculate(initiative, forecast, initiative.CurrentBaseline, actuals.Entries, actuals.Adjustments),
            Fiscal = (await workCalendar.GetAsync(ct)).Fiscal,
            GeneratedAt = DateTimeOffset.UtcNow
        });
    }

    // ----- Phases -----

    [HttpPost]
    public async Task<IActionResult> AddPhase(int id, PhaseEditModel model, CancellationToken ct)
    {
        var initiative = await LoadAsync(id, ct);
        if (initiative is null)
        {
            return NotFound();
        }

        if (!InitiativeAccess.CanEdit(currentUser, initiative))
        {
            return Forbid();
        }

        if (!InitiativeAccess.IsScopeEditable(initiative))
        {
            return RedirectWithError(ScopeLockedMessage, id);
        }

        ValidatePhase(model, initiative);
        var phase = new Phase
        {
            Name = model.Name.Trim(),
            Sequence = (initiative.Phases.Count == 0 ? 0 : initiative.Phases.Max(p => p.Sequence)) + 1,
            PlannedStart = model.PlannedStart,
            PlannedEnd = model.PlannedEnd
        };
        ValidateFixedDurationTiling(initiative, initiative.Phases.Append(phase));
        if (!ModelState.IsValid)
        {
            return RedirectWithFormErrors("add-phase-form", id);
        }

        initiative.Phases.Add(phase);
        await db.SaveChangesAsync(ct);
        audit.Record(nameof(Phase), phase.Id, AuditActions.Create, new { initiative.Id, phase.Name, phase.PlannedStart, phase.PlannedEnd });
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess($"Phase '{phase.Name}' added.", id);
    }

    public async Task<IActionResult> EditPhase(int id, CancellationToken ct)
    {
        var phase = await db.Phases.Include(p => p.Initiative!).ThenInclude(i => i.Members).Include(p => p.Initiative!).ThenInclude(i => i.RebaselineRequests).Include(p => p.DateHistory).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (phase is null)
        {
            return NotFound();
        }

        if (!InitiativeAccess.CanEdit(currentUser, phase.Initiative!))
        {
            return Forbid();
        }

        ViewBag.Initiative = phase.Initiative;
        ViewBag.History = phase.DateHistory.OrderByDescending(h => h.ChangedAt).ToList();
        return View(new PhaseEditModel
        {
            Id = phase.Id, InitiativeId = phase.InitiativeId, Name = phase.Name, PlannedStart = phase.PlannedStart, PlannedEnd = phase.PlannedEnd
        });
    }

    [HttpPost]
    public async Task<IActionResult> EditPhase(int id, PhaseEditModel model, CancellationToken ct)
    {
        var phase = await db.Phases.Include(p => p.Initiative!).ThenInclude(i => i.Members).Include(p => p.Initiative!).ThenInclude(i => i.RebaselineRequests).Include(p => p.Initiative!).ThenInclude(i => i.Phases)
            .Include(p => p.DateHistory).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (phase is null)
        {
            return NotFound();
        }

        var initiative = phase.Initiative!;
        if (!InitiativeAccess.CanEdit(currentUser, initiative))
        {
            return Forbid();
        }

        if (!InitiativeAccess.IsScopeEditable(initiative))
        {
            return RedirectWithError(ScopeLockedMessage, initiative.Id);
        }

        model.Id = id;
        model.InitiativeId = initiative.Id;
        ValidatePhase(model, initiative);
        ValidateFixedDurationTiling(initiative, initiative.Phases.Select(p => p.Id == id
            ? new Phase { Name = model.Name.Trim(), Sequence = p.Sequence, PlannedStart = model.PlannedStart, PlannedEnd = model.PlannedEnd }
            : p));
        if (!ModelState.IsValid)
        {
            ViewBag.Initiative = initiative;
            ViewBag.History = phase.DateHistory.OrderByDescending(h => h.ChangedAt).ToList();
            return View(model);
        }

        var datesChanged = phase.PlannedStart != model.PlannedStart || phase.PlannedEnd != model.PlannedEnd;
        if (datesChanged)
        {
            phase.DateHistory.Add(new PhaseDateHistory
            {
                OldStart = phase.PlannedStart, OldEnd = phase.PlannedEnd,
                NewStart = model.PlannedStart, NewEnd = model.PlannedEnd,
                ChangedBy = currentUser.UserId, ChangedAt = clock.GetUtcNow(), Reason = model.Reason?.Trim()
            });
        }

        var before = new { phase.Name, phase.PlannedStart, phase.PlannedEnd };
        phase.Name = model.Name.Trim();
        phase.PlannedStart = model.PlannedStart;
        phase.PlannedEnd = model.PlannedEnd;
        var recomputed = 0;
        if (datesChanged && initiative.PlanningMode == PlanningMode.FixedDuration)
        {
            var allocations = await db.InitiativeAllocations.Where(a => a.PhaseId == id).ToListAsync(ct);
            recomputed = RecomputeFixedDurationHours(initiative, allocations, await workCalendar.GetAsync(ct));
        }

        audit.Record(nameof(Phase), phase.Id, AuditActions.Update, new { initiative.Id, Before = before, After = new { phase.Name, phase.PlannedStart, phase.PlannedEnd }, model.Reason, RecomputedAllocations = recomputed });
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess(recomputed > 0 ? $"Phase '{phase.Name}' updated; {recomputed} allocation hour value(s) recomputed." : $"Phase '{phase.Name}' updated.", initiative.Id);
    }

    [HttpPost]
    public async Task<IActionResult> DeletePhase(int id, CancellationToken ct)
    {
        var phase = await db.Phases.Include(p => p.Initiative!).ThenInclude(i => i.Members).Include(p => p.Initiative!).ThenInclude(i => i.RebaselineRequests).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (phase is null)
        {
            return NotFound();
        }

        var initiative = phase.Initiative!;
        if (!InitiativeAccess.CanEdit(currentUser, initiative))
        {
            return Forbid();
        }

        if (!InitiativeAccess.IsScopeEditable(initiative))
        {
            return RedirectWithError(ScopeLockedMessage, initiative.Id);
        }

        if (await db.InitiativeAllocations.AnyAsync(a => a.PhaseId == id, ct))
        {
            return RedirectWithError($"Phase '{phase.Name}' has allocations; remove or move them first.", initiative.Id);
        }

        if (await db.InitiativeNonLaborCosts.AnyAsync(l => l.PhaseId == id, ct))
        {
            return RedirectWithError($"Phase '{phase.Name}' has non-labor costs; remove or move them first.", initiative.Id);
        }

        db.Phases.Remove(phase);
        audit.Record(nameof(Phase), phase.Id, AuditActions.Delete, new { initiative.Id, phase.Name });
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess($"Phase '{phase.Name}' deleted.", initiative.Id);
    }

    // ----- Allocations -----

    public async Task<IActionResult> AddAllocation(int id, CancellationToken ct)
    {
        var initiative = await LoadAsync(id, ct);
        if (initiative is null)
        {
            return NotFound();
        }

        if (!InitiativeAccess.CanEdit(currentUser, initiative))
        {
            return Forbid();
        }

        if (!InitiativeAccess.IsScopeEditable(initiative))
        {
            return RedirectWithError(ScopeLockedMessage, id);
        }

        await PopulateAllocationLists(initiative, ct);
        var model = NewAllocationModel(id, initiative.BusinessUnitId, await ActiveClassesAsync(ct));
        if (initiative.PlanningMode == PlanningMode.FixedDuration)
        {
            model.AllocationPercent = 100;
        }

        return View(nameof(EditAllocation), model);
    }

    [HttpPost]
    public async Task<IActionResult> AddAllocation(int id, AllocationEditModel model, CancellationToken ct)
    {
        var initiative = await LoadAsync(id, ct);
        if (initiative is null)
        {
            return NotFound();
        }

        if (!InitiativeAccess.CanEdit(currentUser, initiative))
        {
            return Forbid();
        }

        if (!InitiativeAccess.IsScopeEditable(initiative))
        {
            return RedirectWithError(ScopeLockedMessage, id);
        }

        await ValidateAllocation(model, initiative, ct);
        if (!ModelState.IsValid)
        {
            if (!SidePanel.IsPanelRequest(Request))
            {
                return RedirectWithError(FirstError(), id);
            }

            model.Id = 0;
            model.InitiativeId = id;
            await PopulateAllocationLists(initiative, ct);
            ViewBag.CurrentSeniority = await db.SeniorityLevels.FindAsync([model.SeniorityId], ct);
            return View(nameof(EditAllocation), model);
        }

        var allocation = new InitiativeAllocation
        {
            PhaseId = model.PhaseId, BusinessUnitId = model.BusinessUnitId, ResourceTypeId = model.ResourceTypeId, SeniorityId = model.SeniorityId,
            Location = model.Location.Trim(), ResourcingClassId = model.ResourcingClassId, VendorId = await VendorForAsync(model, ct), People = SeatsFor(model), Quantity = model.Quantity,
            EstimatedHours = model.EstimatedHours, CapexPercent = model.CapexPercent, ContractReference = model.ContractReference?.Trim(), CostCenter = model.CostCenter?.Trim()
        };
        await ApplyAllocationEffortAsync(initiative, allocation, model, ct);
        initiative.Allocations.Add(allocation);
        await db.SaveChangesAsync(ct);
        audit.Record(nameof(InitiativeAllocation), allocation.Id, AuditActions.Create, AllocationSnapshot(allocation));
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess("Allocation added.", id);
    }

    public async Task<IActionResult> CopyAllocations(int id, int? targetPhaseId, CancellationToken ct)
    {
        var initiative = await LoadAsync(id, ct);
        if (initiative is null)
        {
            return NotFound();
        }

        if (!InitiativeAccess.CanEdit(currentUser, initiative))
        {
            return Forbid();
        }

        await PopulateCopyAllocationLists(initiative, ct);
        return View(new CopyAllocationsModel
        {
            InitiativeId = id,
            TargetPhaseId = targetPhaseId ?? initiative.Phases.OrderBy(p => p.Sequence).Select(p => p.Id).FirstOrDefault(),
            SourcePhaseId = initiative.Phases.OrderBy(p => p.Sequence).Where(p => p.Id != targetPhaseId).Select(p => p.Id).FirstOrDefault()
        });
    }

    /// <summary>Copies every allocation line of the source phase (any initiative the user can see) onto a phase of this initiative as new lines. Each line goes through the same validation as Add allocation; lines that would not be valid here (business unit not participating, unpriced, inactive class) are skipped and reported rather than failing the whole copy. People are only copied on request and only when they still match.</summary>
    [HttpPost]
    public async Task<IActionResult> CopyAllocations(int id, CopyAllocationsModel model, CancellationToken ct)
    {
        var initiative = await LoadAsync(id, ct);
        if (initiative is null)
        {
            return NotFound();
        }

        if (!InitiativeAccess.CanEdit(currentUser, initiative))
        {
            return Forbid();
        }

        if (!InitiativeAccess.IsScopeEditable(initiative))
        {
            return RedirectWithError(ScopeLockedMessage, id);
        }

        var target = initiative.Phases.FirstOrDefault(p => p.Id == model.TargetPhaseId);
        if (target is null)
        {
            ModelState.AddModelError(nameof(model.TargetPhaseId), "Select a phase of this initiative to copy into.");
        }

        var source = await db.Phases.AsNoTracking().Include(p => p.Initiative).FirstOrDefaultAsync(p => p.Id == model.SourcePhaseId && (p.Initiative!.ScenarioOfId == null || p.InitiativeId == id), ct);
        var sourceLines = source is null
            ? []
            : await db.InitiativeAllocations.AsNoTracking().Include(a => a.People).Include(a => a.ResourceType).Where(a => a.PhaseId == source.Id).OrderBy(a => a.Id).ToListAsync(ct);
        if (source is null)
        {
            ModelState.AddModelError(nameof(model.SourcePhaseId), "Select the phase to copy from.");
        }
        else if (source.Id == model.TargetPhaseId)
        {
            ModelState.AddModelError(nameof(model.SourcePhaseId), "Source and target are the same phase.");
        }
        else if (sourceLines.Count == 0)
        {
            ModelState.AddModelError(nameof(model.SourcePhaseId), "That phase has no allocations to copy.");
        }

        if (!ModelState.IsValid)
        {
            await PopulateCopyAllocationLists(initiative, ct);
            return View(model);
        }

        var src = source!;
        var dest = target!;
        var copied = new List<InitiativeAllocation>();
        var skipped = new List<string>();
        var peopleDropped = 0;
        foreach (var line in sourceLines)
        {
            var lineModel = new AllocationEditModel
            {
                InitiativeId = id, PhaseId = dest.Id, BusinessUnitId = line.BusinessUnitId, ResourceTypeId = line.ResourceTypeId, SeniorityId = line.SeniorityId,
                Location = line.Location, ResourcingClassId = line.ResourcingClassId, VendorId = line.VendorId, Quantity = line.Quantity, EstimatedHours = line.EstimatedHours,
                AllocationPercent = line.AllocationPercent ?? 100m, CapexPercent = line.CapexPercent, ContractReference = line.ContractReference, CostCenter = line.CostCenter,
                PersonIds = model.IncludePeople ? line.PersonIds.ToList() : []
            };
            var label = $"{line.ResourceType?.Name} × {line.Quantity}";

            ModelState.Clear();
            await ValidateAllocation(lineModel, initiative, ct);
            if (!ModelState.IsValid && lineModel.PersonIds.Count > 0 && ModelState.Keys.All(k => k == nameof(lineModel.PersonIds)))
            {
                peopleDropped += lineModel.PersonIds.Count;
                lineModel.PersonIds = [];
                ModelState.Clear();
                await ValidateAllocation(lineModel, initiative, ct);
            }

            if (!ModelState.IsValid)
            {
                skipped.Add($"{label}: {string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage))}");
                continue;
            }

            var allocation = new InitiativeAllocation
            {
                PhaseId = dest.Id, BusinessUnitId = lineModel.BusinessUnitId, ResourceTypeId = lineModel.ResourceTypeId, SeniorityId = lineModel.SeniorityId,
                Location = lineModel.Location.Trim(), ResourcingClassId = lineModel.ResourcingClassId, VendorId = await VendorForAsync(lineModel, ct), People = SeatsFor(lineModel),
                Quantity = lineModel.Quantity, EstimatedHours = lineModel.EstimatedHours, CapexPercent = lineModel.CapexPercent, ContractReference = lineModel.ContractReference?.Trim(),
                CostCenter = lineModel.CostCenter?.Trim()
            };
            await ApplyAllocationEffortAsync(initiative, allocation, lineModel, ct);
            initiative.Allocations.Add(allocation);
            copied.Add(allocation);
        }

        ModelState.Clear();
        if (copied.Count == 0)
        {
            ModelState.AddModelError(string.Empty, "Nothing could be copied: " + string.Join(" · ", skipped));
            await PopulateCopyAllocationLists(initiative, ct);
            return View(model);
        }

        await db.SaveChangesAsync(ct);
        var sourceIds = sourceLines.Select(a => a.Id).ToList();
        foreach (var allocation in copied)
        {
            audit.Record(nameof(InitiativeAllocation), allocation.Id, AuditActions.Create,
                new { Snapshot = AllocationSnapshot(allocation), CopiedFromPhase = src.Id, CopiedFromInitiative = src.InitiativeId });
        }

        audit.Record(Entity, id, AuditActions.Update,
            new { CopiedAllocations = copied.Count, FromPhase = src.Id, FromInitiative = src.InitiativeId, ToPhase = dest.Id, Skipped = skipped, PeopleDropped = peopleDropped, SourceAllocationIds = sourceIds });
        await db.SaveChangesAsync(ct);

        var message = $"{copied.Count} allocation(s) copied from {(src.InitiativeId == id ? string.Empty : src.Initiative!.Name + " › ")}{src.Name} into {dest.Name}.";
        if (peopleDropped > 0)
        {
            message += $" {peopleDropped} named person(s) left unassigned (not matching here).";
        }

        return skipped.Count == 0
            ? RedirectWithSuccess(message, id)
            : RedirectWithError($"{message} Skipped {skipped.Count}: {string.Join(" · ", skipped)}", id);
    }

    public async Task<IActionResult> EditAllocation(int id, CancellationToken ct)
    {
        var allocation = await db.InitiativeAllocations.Include(a => a.Initiative!).ThenInclude(i => i.Members).Include(a => a.Initiative!).ThenInclude(i => i.RebaselineRequests)
            .Include(a => a.People).Include(a => a.Initiative!).ThenInclude(i => i.Phases).Include(a => a.Initiative!).ThenInclude(i => i.ParticipatingBusinessUnits).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (allocation is null)
        {
            return NotFound();
        }

        if (!InitiativeAccess.CanEdit(currentUser, allocation.Initiative!))
        {
            return Forbid();
        }

        await PopulateAllocationLists(allocation.Initiative!, ct, allocation);
        ViewBag.CurrentSeniority = await db.SeniorityLevels.FindAsync([allocation.SeniorityId], ct);
        ViewBag.StaffingOnly = !InitiativeAccess.IsScopeEditable(allocation.Initiative!) && InitiativeAccess.IsStaffingEditable(allocation.Initiative!);
        return View(new AllocationEditModel
        {
            Id = allocation.Id, InitiativeId = allocation.InitiativeId, PhaseId = allocation.PhaseId, BusinessUnitId = allocation.BusinessUnitId, ResourceTypeId = allocation.ResourceTypeId,
            SeniorityId = allocation.SeniorityId, Location = allocation.Location, ResourcingClassId = allocation.ResourcingClassId, VendorId = allocation.VendorId,
            PersonIds = allocation.PersonIds.ToList(), Quantity = allocation.Quantity, EstimatedHours = allocation.EstimatedHours, AllocationPercent = allocation.AllocationPercent,
            CapexPercent = allocation.CapexPercent, ContractReference = allocation.ContractReference, CostCenter = allocation.CostCenter
        });
    }

    [HttpPost]
    public async Task<IActionResult> EditAllocation(int id, AllocationEditModel model, CancellationToken ct)
    {
        var allocation = await db.InitiativeAllocations.Include(a => a.Initiative!).ThenInclude(i => i.Members).Include(a => a.Initiative!).ThenInclude(i => i.RebaselineRequests)
            .Include(a => a.People).Include(a => a.Initiative!).ThenInclude(i => i.Phases).Include(a => a.Initiative!).ThenInclude(i => i.ParticipatingBusinessUnits).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (allocation is null)
        {
            return NotFound();
        }

        var initiative = allocation.Initiative!;
        if (!InitiativeAccess.CanEdit(currentUser, initiative))
        {
            return Forbid();
        }

        if (!InitiativeAccess.IsScopeEditable(initiative))
        {
            return RedirectWithError(ScopeLockedMessage, initiative.Id);
        }

        model.Id = id;
        model.InitiativeId = initiative.Id;
        await ValidateAllocation(model, initiative, ct, allocation);
        if (!ModelState.IsValid)
        {
            await PopulateAllocationLists(initiative, ct, allocation);
            ViewBag.CurrentSeniority = await db.SeniorityLevels.FindAsync([model.SeniorityId], ct)
                ?? await db.SeniorityLevels.FindAsync([allocation.SeniorityId], ct);
            return View(model);
        }

        var before = AllocationSnapshot(allocation);
        allocation.PhaseId = model.PhaseId;
        allocation.BusinessUnitId = model.BusinessUnitId;
        allocation.ResourceTypeId = model.ResourceTypeId;
        allocation.SeniorityId = model.SeniorityId;
        allocation.Location = model.Location.Trim();
        allocation.ResourcingClassId = model.ResourcingClassId;
        allocation.VendorId = await VendorForAsync(model, ct);
        allocation.People.RemoveAll(s => !model.PersonIds.Contains(s.PersonId));
        allocation.People.AddRange(SeatsFor(model).Where(s => allocation.People.All(e => e.PersonId != s.PersonId)));
        allocation.Quantity = model.Quantity;
        allocation.EstimatedHours = model.EstimatedHours;
        await ApplyAllocationEffortAsync(initiative, allocation, model, ct);
        allocation.CapexPercent = model.CapexPercent;
        allocation.ContractReference = model.ContractReference?.Trim();
        allocation.CostCenter = model.CostCenter?.Trim();
        audit.Record(nameof(InitiativeAllocation), allocation.Id, AuditActions.Update, new { Before = before, After = AllocationSnapshot(allocation) });
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess("Allocation updated.", initiative.Id);
    }

    /// <summary>Changes only who fills the seats of an allocation (people in / out / swapped) while the initiative is Active or On hold. Quantity, hours and cost are untouched, so the current baseline stays valid and no re-baseline is needed.</summary>
    [HttpPost]
    public async Task<IActionResult> ReassignPeople(int id, AllocationEditModel model, CancellationToken ct)
    {
        var allocation = await db.InitiativeAllocations.Include(a => a.Initiative!).ThenInclude(i => i.Members).Include(a => a.Initiative!).ThenInclude(i => i.RebaselineRequests)
            .Include(a => a.People).ThenInclude(p => p.Person).Include(a => a.Initiative!).ThenInclude(i => i.Phases).Include(a => a.Initiative!).ThenInclude(i => i.ParticipatingBusinessUnits).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (allocation is null)
        {
            return NotFound();
        }

        var initiative = allocation.Initiative!;
        if (!InitiativeAccess.CanEdit(currentUser, initiative))
        {
            return Forbid();
        }

        if (!InitiativeAccess.IsStaffingEditable(initiative))
        {
            return RedirectWithError($"People cannot be reassigned while the initiative is {initiative.Status}.", initiative.Id);
        }

        var staffing = new AllocationEditModel
        {
            Id = allocation.Id, InitiativeId = initiative.Id, PhaseId = allocation.PhaseId, BusinessUnitId = allocation.BusinessUnitId, ResourceTypeId = allocation.ResourceTypeId,
            SeniorityId = allocation.SeniorityId, Location = allocation.Location, ResourcingClassId = allocation.ResourcingClassId, VendorId = allocation.VendorId,
            PersonIds = model.PersonIds, Quantity = allocation.Quantity, EstimatedHours = allocation.EstimatedHours, AllocationPercent = allocation.AllocationPercent,
            CapexPercent = allocation.CapexPercent, ContractReference = allocation.ContractReference, CostCenter = allocation.CostCenter
        };
        ModelState.Clear();
        await ValidateAllocationPersonAsync(staffing, initiative, allocation, ct);
        if (!ModelState.IsValid)
        {
            await PopulateAllocationLists(initiative, ct, allocation);
            ViewBag.CurrentSeniority = await db.SeniorityLevels.FindAsync([allocation.SeniorityId], ct);
            ViewBag.StaffingOnly = true;
            return View(nameof(EditAllocation), staffing);
        }

        var before = AllocationSnapshot(allocation);
        var removed = allocation.People.Where(s => !staffing.PersonIds.Contains(s.PersonId)).ToList();
        var addedIds = staffing.PersonIds.Where(pid => allocation.People.All(s => s.PersonId != pid)).ToList();
        if (removed.Count == 0 && addedIds.Count == 0)
        {
            return RedirectWithSuccess("No staffing change.", initiative.Id);
        }

        db.InitiativeAllocationPeople.RemoveRange(removed);
        allocation.People.RemoveAll(s => removed.Contains(s));
        allocation.People.AddRange(addedIds.Select(pid => new InitiativeAllocationPerson { PersonId = pid }));
        audit.Record(nameof(InitiativeAllocation), allocation.Id, AuditActions.Update, new { Before = before, After = AllocationSnapshot(allocation), Reassigned = true, initiative.Status });
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess($"People reassigned ({addedIds.Count} in, {removed.Count} out); seats, hours and baseline unchanged.", initiative.Id);
    }

    /// <summary>Frees one named seat: the person is removed from the allocation, the quantity is unchanged so the seat becomes unassigned.</summary>
    [HttpPost]
    public async Task<IActionResult> UnassignPerson(int id, int personId, CancellationToken ct)
    {
        var allocation = await db.InitiativeAllocations.Include(a => a.Initiative!).ThenInclude(i => i.Members).Include(a => a.Initiative!).ThenInclude(i => i.RebaselineRequests)
            .Include(a => a.People).ThenInclude(p => p.Person).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (allocation is null)
        {
            return NotFound();
        }

        var initiative = allocation.Initiative!;
        if (!InitiativeAccess.CanEdit(currentUser, initiative))
        {
            return Forbid();
        }

        if (!InitiativeAccess.IsStaffingEditable(initiative))
        {
            return RedirectWithError($"People cannot be unassigned while the initiative is {initiative.Status}.", initiative.Id);
        }

        var seat = allocation.People.FirstOrDefault(p => p.PersonId == personId);
        if (seat is null)
        {
            return RedirectWithError("That person is not assigned to this allocation.", initiative.Id);
        }

        var before = AllocationSnapshot(allocation);
        var name = seat.Person?.DisplayName ?? $"Person #{personId}";
        allocation.People.Remove(seat);
        db.InitiativeAllocationPeople.Remove(seat);
        audit.Record(nameof(InitiativeAllocation), allocation.Id, AuditActions.Update, new { Before = before, After = AllocationSnapshot(allocation) });
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess($"{name} unassigned; the seat is now unassigned.", initiative.Id);
    }

    [HttpPost]
    public async Task<IActionResult> DeleteAllocation(int id, CancellationToken ct)
    {
        var allocation = await db.InitiativeAllocations.Include(a => a.Initiative!).ThenInclude(i => i.Members).Include(a => a.Initiative!).ThenInclude(i => i.RebaselineRequests).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (allocation is null)
        {
            return NotFound();
        }

        var initiative = allocation.Initiative!;
        if (!InitiativeAccess.CanEdit(currentUser, initiative))
        {
            return Forbid();
        }

        if (!InitiativeAccess.IsScopeEditable(initiative))
        {
            return RedirectWithError(ScopeLockedMessage, initiative.Id);
        }

        db.InitiativeAllocations.Remove(allocation);
        audit.Record(nameof(InitiativeAllocation), allocation.Id, AuditActions.Delete, AllocationSnapshot(allocation));
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess("Allocation removed.", initiative.Id);
    }

    [HttpPost]
    public async Task<IActionResult> BulkDeleteAllocations(int id, int[] allocationIds, CancellationToken ct)
    {
        var initiative = await LoadAsync(id, ct);
        if (initiative is null)
        {
            return NotFound();
        }

        var guard = GuardBulkScopeEdit(initiative, allocationIds);
        if (guard is not null)
        {
            return guard;
        }

        var ids = allocationIds.Distinct().ToHashSet();
        var selected = initiative.Allocations.Where(a => ids.Contains(a.Id)).ToList();
        if (selected.Count == 0)
        {
            return RedirectWithError("The selected allocations no longer exist; refresh and try again.", id);
        }

        foreach (var allocation in selected)
        {
            db.InitiativeAllocations.Remove(allocation);
            audit.Record(nameof(InitiativeAllocation), allocation.Id, AuditActions.Delete, AllocationSnapshot(allocation));
        }

        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess($"{selected.Count} allocation{(selected.Count == 1 ? "" : "s")} removed.", id);
    }

    private IActionResult? GuardBulkScopeEdit(Initiative initiative, int[] selectedIds)
    {
        if (!InitiativeAccess.CanEdit(currentUser, initiative))
        {
            return Forbid();
        }

        if (!InitiativeAccess.IsScopeEditable(initiative))
        {
            return RedirectWithError(ScopeLockedMessage, initiative.Id);
        }

        return selectedIds.Length == 0 ? RedirectWithError("Select at least one row.", initiative.Id) : null;
    }

    // ----- Non-labor costs -----

    [HttpPost]
    public async Task<IActionResult> AddNonLaborCost(int id, NonLaborCostEditModel model, CancellationToken ct)
    {
        var initiative = await LoadAsync(id, ct);
        if (initiative is null)
        {
            return NotFound();
        }

        if (!InitiativeAccess.CanEdit(currentUser, initiative))
        {
            return Forbid();
        }

        if (!InitiativeAccess.IsScopeEditable(initiative))
        {
            return RedirectWithError(ScopeLockedMessage, id);
        }

        await ValidateNonLaborCost(model, initiative, ct);
        if (!ModelState.IsValid)
        {
            return RedirectWithFormErrors("nl-form", id);
        }

        var line = new InitiativeNonLaborCost { Description = model.Description.Trim() };
        ApplyNonLaborCost(line, model);
        initiative.NonLaborCosts.Add(line);
        await db.SaveChangesAsync(ct);
        audit.Record(nameof(InitiativeNonLaborCost), line.Id, AuditActions.Create, NonLaborSnapshot(line));
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess("Non-labor cost added.", id);
    }

    public async Task<IActionResult> EditNonLaborCost(int id, CancellationToken ct)
    {
        var line = await LoadNonLaborCostAsync(id, ct);
        if (line is null)
        {
            return NotFound();
        }

        if (!InitiativeAccess.CanEdit(currentUser, line.Initiative!))
        {
            return Forbid();
        }

        await PopulateNonLaborLists(line.Initiative!, ct);
        return View(new NonLaborCostEditModel
        {
            Id = line.Id, InitiativeId = line.InitiativeId, PhaseId = line.PhaseId, CostCatalogItemId = line.CostCatalogItemId,
            Category = line.Category, Description = line.Description, BillingModel = line.BillingModel, Quantity = line.Quantity,
            UnitCost = line.UnitCost, StartDate = line.StartDate, EndDate = line.EndDate, CapexPercent = line.CapexPercent,
            ContractReference = line.ContractReference, CostCenter = line.CostCenter
        });
    }

    [HttpPost]
    public async Task<IActionResult> EditNonLaborCost(int id, NonLaborCostEditModel model, CancellationToken ct)
    {
        var line = await LoadNonLaborCostAsync(id, ct);
        if (line is null)
        {
            return NotFound();
        }

        var initiative = line.Initiative!;
        if (!InitiativeAccess.CanEdit(currentUser, initiative))
        {
            return Forbid();
        }

        if (!InitiativeAccess.IsScopeEditable(initiative))
        {
            return RedirectWithError(ScopeLockedMessage, initiative.Id);
        }

        model.Id = id;
        model.InitiativeId = initiative.Id;
        await ValidateNonLaborCost(model, initiative, ct);
        if (!ModelState.IsValid)
        {
            await PopulateNonLaborLists(initiative, ct);
            return View(model);
        }

        var before = NonLaborSnapshot(line);
        ApplyNonLaborCost(line, model);
        audit.Record(nameof(InitiativeNonLaborCost), line.Id, AuditActions.Update, new { Before = before, After = NonLaborSnapshot(line) });
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess("Non-labor cost updated.", initiative.Id);
    }

    [HttpPost]
    public async Task<IActionResult> DeleteNonLaborCost(int id, CancellationToken ct)
    {
        var line = await LoadNonLaborCostAsync(id, ct);
        if (line is null)
        {
            return NotFound();
        }

        var initiative = line.Initiative!;
        if (!InitiativeAccess.CanEdit(currentUser, initiative))
        {
            return Forbid();
        }

        if (!InitiativeAccess.IsScopeEditable(initiative))
        {
            return RedirectWithError(ScopeLockedMessage, initiative.Id);
        }

        db.InitiativeNonLaborCosts.Remove(line);
        audit.Record(nameof(InitiativeNonLaborCost), line.Id, AuditActions.Delete, NonLaborSnapshot(line));
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess("Non-labor cost removed.", initiative.Id);
    }

    [HttpPost]
    public async Task<IActionResult> BulkDeleteNonLaborCosts(int id, int[] lineIds, CancellationToken ct)
    {
        var initiative = await LoadAsync(id, ct);
        if (initiative is null)
        {
            return NotFound();
        }

        var guard = GuardBulkScopeEdit(initiative, lineIds);
        if (guard is not null)
        {
            return guard;
        }

        var ids = lineIds.Distinct().ToHashSet();
        var selected = initiative.NonLaborCosts.Where(c => ids.Contains(c.Id)).ToList();
        if (selected.Count == 0)
        {
            return RedirectWithError("The selected cost lines no longer exist; refresh and try again.", id);
        }

        foreach (var line in selected)
        {
            db.InitiativeNonLaborCosts.Remove(line);
            audit.Record(nameof(InitiativeNonLaborCost), line.Id, AuditActions.Delete, NonLaborSnapshot(line));
        }

        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess($"{selected.Count} non-labor cost{(selected.Count == 1 ? "" : "s")} removed.", id);
    }

    // ----- Relative sizing -----

    private async Task<IActionResult> ApplySizeCore(int id, ApplySizeModel model, string? expectedFingerprint, CancellationToken ct, bool forcePreview = false, string? previewError = null)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var initiative = await LoadAsync(id, ct);
        if (initiative is null)
        {
            return NotFound();
        }

        if (!InitiativeAccess.CanEdit(currentUser, initiative))
        {
            return Forbid();
        }

        if (!InitiativeAccess.IsScopeEditable(initiative))
        {
            return RedirectWithError(ScopeLockedMessage, id);
        }

        if (!ModelState.IsValid)
        {
            return RedirectWithError(FirstError(), id);
        }

        var key = model.SizeKey.Trim();
        var conversion = await db.SizingConversions.FirstOrDefaultAsync(c => c.Method == model.Method && c.Key == key, ct);
        if (conversion is null)
        {
            return RedirectWithError($"No sizing conversion for {model.Method} '{key}'. Ask an administrator to add one.", id);
        }

        var template = await db.AllocationTemplates.Include(t => t.Lines).ThenInclude(l => l.ResourceType)
            .Include(t => t.Lines).ThenInclude(l => l.Seniority).FirstOrDefaultAsync(t => t.Method == model.Method && t.SizeKey == key, ct);
        if (template is null || template.Lines.Count == 0)
        {
            return RedirectWithError($"No allocation template for {model.Method} '{key}' ({conversion.Hours}h). Add allocations manually or ask an administrator to add a template.", id);
        }

        var lines = template.Lines.OrderBy(l => l.Id).ToList();
        if (model.BusinessUnitId == 0)
        {
            model.BusinessUnitId = initiative.BusinessUnitId;
        }

        if (!initiative.ParticipatingBusinessUnitIds.Contains(model.BusinessUnitId))
        {
            return RedirectWithError("Select one of the initiative's participating business units.", id);
        }

        var resourcingClass = await db.ResourcingClasses.FirstOrDefaultAsync(c => c.Id == model.ResourcingClassId, ct);
        var vendorError = ValidateVendor(resourcingClass, model.VendorId, await VendorExistsAsync(model.VendorId, ct));
        if (vendorError is not null || resourcingClass is null)
        {
            return RedirectWithError(vendorError ?? "Select a resourcing class.", id);
        }

        var vendorId = resourcingClass.IsVendor ? model.VendorId : null;
        var location = model.Location.Trim();
        model.SizeKey = key;
        model.Location = location;
        var calendar = await workCalendar.GetAsync(ct);
        var fingerprint = SizingFingerprint(id, model, calendar);
        var phaseCosts = initiative.NonLaborCosts.Where(c => c.Phase is not null).Select(c => new
        {
            Cost = c, Phase = c.Phase!, Start = c.Phase!.PlannedStart, End = c.Phase!.PlannedEnd,
            Window = NonLaborCostCalculator.Window(c, initiative)
        }).ToArray();
        var removed = model.Replace ? SizingRows(initiative.Allocations, false) : [];
        if (model.Replace)
        {
            db.InitiativeAllocations.RemoveRange(initiative.Allocations);
            initiative.Allocations.Clear();
        }
        var sizedLines = SizingApplier.Apply(conversion.Hours, lines);
        int createdPhases;
        string modeNote;
        if (initiative.PlanningMode == PlanningMode.FixedDuration)
        {
            if (initiative.TargetEnd is null)
            {
                return RedirectWithError("Set a target end date before applying a size to a fixed-duration initiative.", id);
            }

            var phaseNames = SizingApplier.PhaseNames(lines);
            var phasesByName = initiative.Phases.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
            createdPhases = 0;
            if (model.Replace)
            {
                // Re-tile the fixed window across the template phases, weighted by each phase's share of the template hours.
                // Existing phases with a matching name are re-dated (history recorded); others are removed (their allocations were just cleared).
                var weights = phaseNames.Select(n => lines.Where(l => string.Equals(l.PhaseName, n, StringComparison.OrdinalIgnoreCase)).Sum(l => l.Percent)).ToList();
                var windows = DurationCalculator.SplitWindow(initiative.TargetStart, initiative.TargetEnd.Value, weights);
                var obsolete = initiative.Phases.Where(p => !phaseNames.Contains(p.Name, StringComparer.OrdinalIgnoreCase)).ToList();
                db.Phases.RemoveRange(obsolete);
                foreach (var p in obsolete)
                {
                    initiative.Phases.Remove(p);
                }

                for (var i = 0; i < phaseNames.Count; i++)
                {
                    if (phasesByName.TryGetValue(phaseNames[i], out var existing))
                    {
                        existing.Sequence = i + 1;
                        if (existing.PlannedStart != windows[i].Start || existing.PlannedEnd != windows[i].End)
                        {
                            existing.DateHistory.Add(new PhaseDateHistory
                            {
                                OldStart = existing.PlannedStart, OldEnd = existing.PlannedEnd, NewStart = windows[i].Start, NewEnd = windows[i].End,
                                ChangedBy = currentUser.UserId, ChangedAt = clock.GetUtcNow(), Reason = $"Apply size {model.Method} '{key}' (fixed duration)"
                            });
                            existing.PlannedStart = windows[i].Start;
                            existing.PlannedEnd = windows[i].End;
                        }

                        continue;
                    }

                    var phase = new Phase { Name = phaseNames[i], Sequence = i + 1, PlannedStart = windows[i].Start, PlannedEnd = windows[i].End };
                    initiative.Phases.Add(phase);
                    phasesByName[phase.Name] = phase;
                    createdPhases++;
                }
            }
            else if (phaseNames.Any(n => !phasesByName.ContainsKey(n)))
            {
                return RedirectWithError("Template phases don't match the existing phases. Tick 'Replace existing allocations' to re-tile the schedule from the template, or rename phases to match.", id);
            }

            var zeroDayPhases = new List<string>();
            foreach (var sized in sizedLines)
            {
                var phase = phasesByName[sized.PhaseName];
                var workingDays = DurationCalculator.WorkingDays(phase.PlannedStart, phase.PlannedEnd, calendar.Holidays);
                var percent = DurationCalculator.PercentFor(sized.Hours, workingDays, calendar.HoursPerDay);
                if (workingDays == 0)
                {
                    zeroDayPhases.Add(phase.Name);
                }

                initiative.Allocations.Add(new InitiativeAllocation
                {
                    Phase = phase, BusinessUnitId = model.BusinessUnitId, ResourceTypeId = sized.ResourceTypeId, SeniorityId = sized.SeniorityId,
                    Location = location, ResourcingClassId = resourcingClass.Id, VendorId = vendorId, Quantity = 1,
                    CapexPercent = resourcingClass.DefaultCapexPercent,
                    AllocationPercent = percent,
                    EstimatedHours = DurationCalculator.Hours(percent, workingDays, calendar.HoursPerDay)
                });
            }

            var totalWorkingDays = DurationCalculator.WorkingDays(initiative.TargetStart, initiative.TargetEnd.Value, calendar.Holidays);
            modeNote = $" Staffing % set so the {totalWorkingDays} working days from {initiative.TargetStart:yyyy-MM-dd} to {initiative.TargetEnd:yyyy-MM-dd} deliver ~{conversion.Hours}h.";
            if (zeroDayPhases.Count > 0)
            {
                modeNote += $" Warning: phase(s) {string.Join(", ", zeroDayPhases.Distinct())} have no working days, so their allocations are 0%.";
            }
        }
        else
        {
            var capexPercent = resourcingClass.DefaultCapexPercent;
            var phasesByName = initiative.Phases.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
            var nextSequence = (initiative.Phases.Count == 0 ? 0 : initiative.Phases.Max(p => p.Sequence)) + 1;
            var nextStart = initiative.Phases.Count == 0 ? initiative.TargetStart : initiative.Phases.Max(p => p.PlannedEnd).AddDays(1);
            createdPhases = 0;
            foreach (var name in SizingApplier.PhaseNames(lines))
            {
                if (phasesByName.ContainsKey(name))
                {
                    continue;
                }

                var phase = new Phase { Name = name, Sequence = nextSequence++, PlannedStart = nextStart, PlannedEnd = nextStart.AddDays(29) };
                nextStart = phase.PlannedEnd.AddDays(1);
                initiative.Phases.Add(phase);
                phasesByName[name] = phase;
                createdPhases++;
            }

            foreach (var sized in sizedLines)
            {
                initiative.Allocations.Add(new InitiativeAllocation
                {
                    Phase = phasesByName[sized.PhaseName], BusinessUnitId = model.BusinessUnitId, ResourceTypeId = sized.ResourceTypeId, SeniorityId = sized.SeniorityId,
                    Location = location, ResourcingClassId = resourcingClass.Id, VendorId = vendorId, Quantity = 1, EstimatedHours = sized.Hours,
                    CapexPercent = capexPercent
                });
            }

            modeNote = string.Empty;
        }

        var costs = phaseCosts.Select(before =>
        {
            var phase = initiative.Phases.FirstOrDefault(p => p.Id == before.Phase.Id);
            if (phase is not null && phase.PlannedStart == before.Start && phase.PlannedEnd == before.End)
                return null;
            var line = before.Cost;
            var window = NonLaborCostCalculator.Window(new InitiativeNonLaborCost
            {
                Description = line.Description, Phase = phase, PhaseId = phase?.Id,
                StartDate = line.StartDate, EndDate = line.EndDate
            }, initiative);
            return new ApplySizeCostPreviewRow(line.Id, line.Description, before.Phase.Name, phase is null,
                before.Window?.Start, before.Window?.End, window?.Start, window?.End,
                line.BillingModel.ToString(), line.Quantity, line.UnitCost,
                before.Window is { } oldWindow ? NonLaborCostCalculator.Cost(line.BillingModel, line.UnitCost, line.Quantity, oldWindow.Start, oldWindow.End) : null,
                window is { } newWindow ? NonLaborCostCalculator.Cost(line.BillingModel, line.UnitCost, line.Quantity, newWindow.Start, newWindow.End) : null);
        }).OfType<ApplySizeCostPreviewRow>().ToList();

        if (forcePreview || expectedFingerprint != fingerprint && (expectedFingerprint is not null || removed.Count > 0 || costs.Count > 0))
        {
            if (expectedFingerprint is not null)
            {
                ModelState.Clear();
                ModelState.AddModelError("", "Data changed since this preview. Review the updated preview and confirm again.");
            }
            if (previewError is not null)
                ModelState.AddModelError("", previewError);
            return View("ApplySizePreview", new ApplySizePreviewModel(id, initiative.Name, model,
                removed, SizingRows(db.ChangeTracker.Entries<InitiativeAllocation>().Where(e => e.State == EntityState.Added).Select(e => e.Entity), true),
                SizingProtector.Protect(fingerprint), initiative.PlanningMode == PlanningMode.FixedDuration, costs));
        }

        initiative.SizingMethod = model.Method;
        initiative.SizeKey = key;
        audit.Record(Entity, initiative.Id, AuditActions.Update, new
        {
            Action = "ApplySize", model.Method, SizeKey = key, conversion.Hours, TemplateId = template.Id, model.BusinessUnitId, VendorId = vendorId, model.Replace, PhasesCreated = createdPhases, Lines = lines.Count, initiative.PlanningMode
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return RedirectWithSuccess($"Applied {model.Method} '{key}' ({conversion.Hours}h) using template '{template.Name}': {lines.Count} allocation(s), {createdPhases} new phase(s).{modeNote} Adjust as needed.", id);
    }

    // ----- Members -----

    /// <summary>Team picker source: active app users (excluding current members), plus directory people when a directory is configured and the term is specific enough.</summary>
    [HttpGet]
    public async Task<IActionResult> SearchUsers(int id, string? q, CancellationToken ct)
    {
        var initiative = await LoadAsync(id, ct);
        if (initiative is null)
        {
            return NotFound();
        }

        if (!InitiativeAccess.CanManage(currentUser, initiative))
        {
            return Forbid();
        }

        var term = (q ?? string.Empty).Trim();
        var members = initiative.Members.Select(m => m.UserId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var known = users.ActiveUsers()
            .Where(u => !members.Contains(u.UserId))
            .Where(u => term.Length == 0
                || u.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || u.Email.Contains(term, StringComparison.OrdinalIgnoreCase))
            .Take(20)
            .Select(u => new UserPickerOption(u.UserId, u.DisplayName, u.Email, "app"))
            .ToList();

        string? error = null;
        if (directorySearch.IsAvailable && term.Length >= 2)
        {
            var result = await directorySearch.SearchAsync(term, ct);
            error = result.Error;
            var ids = result.Users.Select(u => u.ObjectId).ToList();
            var emails = result.Users.Select(u => u.Email).ToList();
            var accounts = await db.UserAccounts.AsNoTracking()
                .Where(a => (a.ObjectId != null && ids.Contains(a.ObjectId)) || emails.Contains(a.Email))
                .Select(a => new { a.ObjectId, a.Email })
                .ToListAsync(ct);
            var seenIds = accounts.Where(a => a.ObjectId != null).Select(a => a.ObjectId!).Concat(members).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var seenEmails = accounts.Select(a => a.Email).ToHashSet(StringComparer.OrdinalIgnoreCase);
            known.AddRange(result.Users
                .Where(u => !seenIds.Contains(u.ObjectId) && !seenEmails.Contains(u.Email))
                .Select(u => new UserPickerOption(u.ObjectId, u.DisplayName, u.Email, "directory")));
        }

        return Json(new UserPickerResult(known, error, directorySearch.IsAvailable));
    }

    [HttpPost]
    public async Task<IActionResult> AddMember(int id, MemberEditModel model, CancellationToken ct)
    {
        var initiative = await LoadAsync(id, ct);
        if (initiative is null)
        {
            return NotFound();
        }

        if (!InitiativeAccess.CanManage(currentUser, initiative))
        {
            return Forbid();
        }

        if (!ModelState.IsValid)
        {
            return RedirectWithError(FirstError(), id);
        }

        var userId = model.UserId.Trim();
        var existing = initiative.Members.FirstOrDefault(m => m.UserId == userId);
        if (existing is null)
        {
            initiative.Members.Add(new InitiativeMember { UserId = userId, Role = model.Role });
        }
        else
        {
            existing.Role = model.Role;
        }

        var invited = await EnsureUserAccountAsync(userId, model, initiative, ct);
        audit.Record(Entity, initiative.Id, AuditActions.Update, new { Action = "AddMember", UserId = userId, model.Role });
        await db.SaveChangesAsync(ct);
        if (invited)
        {
            users.Invalidate();
        }

        var note = invited ? " They have not signed in yet; an Admin can approve their access under Admin → Users." : string.Empty;
        return RedirectWithSuccess($"{users.Display(userId)} is now {model.Role}.{note}", id);
    }

    /// <summary>A directory person picked on the Team tab gets a Pending account so their name shows instead of an object id and Admins see them to approve.</summary>
    private async Task<bool> EnsureUserAccountAsync(string userId, MemberEditModel model, Initiative initiative, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(model.DisplayName) || string.IsNullOrWhiteSpace(model.Email))
        {
            return false;
        }

        var email = model.Email.Trim();
        if (await db.UserAccounts.AnyAsync(a => a.ObjectId == userId || a.Email == email, ct))
        {
            return false;
        }

        db.UserAccounts.Add(new UserAccount
        {
            ObjectId = userId,
            Email = email,
            DisplayName = model.DisplayName.Trim(),
            Role = AppRole.Viewer,
            Status = UserAccountStatus.Pending,
            CreatedAt = clock.GetUtcNow(),
            Note = $"Added to the team of '{initiative.Name}' by {users.Display(currentUser.UserId)}"
        });
        return true;
    }

    [HttpPost]
    public async Task<IActionResult> RemoveMember(int id, string userId, CancellationToken ct)
    {
        var initiative = await LoadAsync(id, ct);
        if (initiative is null)
        {
            return NotFound();
        }

        if (!InitiativeAccess.CanManage(currentUser, initiative))
        {
            return Forbid();
        }

        var member = initiative.Members.FirstOrDefault(m => m.UserId == userId);
        if (member is null)
        {
            return NotFound();
        }

        if (member.Role == InitiativeMemberRole.Owner && initiative.Members.Count(m => m.Role == InitiativeMemberRole.Owner) == 1)
        {
            return RedirectWithError("An initiative must keep at least one Owner.", id);
        }

        initiative.Members.Remove(member);
        db.InitiativeMembers.Remove(member);
        audit.Record(Entity, initiative.Id, AuditActions.Update, new { Action = "RemoveMember", UserId = userId });
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess($"{users.Display(userId)} removed.", id);
    }

    // ----- Source mappings -----

    [HttpPost]
    public async Task<IActionResult> AddSourceMapping(int id, string source, string externalProjectId, CancellationToken ct)
    {
        var initiative = await LoadAsync(id, ct);
        if (initiative is null)
        {
            return NotFound();
        }

        if (!InitiativeAccess.CanManage(currentUser, initiative))
        {
            return Forbid();
        }

        if (initiative.IsScenario)
        {
            return RedirectWithError("Source mappings belong to the live initiative, not to what-if scenarios.", id);
        }

        if (!ActualsSources.All.Contains(source) || string.IsNullOrWhiteSpace(externalProjectId))
        {
            return RedirectWithError("Choose a source and enter the external project id.", id);
        }

        externalProjectId = externalProjectId.Trim();
        var taken = await db.InitiativeSourceMappings
            .FirstOrDefaultAsync(m => m.Source == source && m.ExternalProjectId.ToLower() == externalProjectId.ToLower(), ct);
        if (taken is not null)
        {
            return RedirectWithError(taken.InitiativeId == id
                ? "That mapping already exists."
                : $"{source} project '{externalProjectId}' is already mapped to another initiative.", id);
        }

        initiative.SourceMappings.Add(new InitiativeSourceMapping { Source = source, ExternalProjectId = externalProjectId });
        audit.Record(Entity, initiative.Id, AuditActions.Update, new { Action = "AddSourceMapping", Source = source, ExternalProjectId = externalProjectId });
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess($"Mapped {source} project '{externalProjectId}'. Future imports for it will land here; existing unmapped entries can be assigned from the Actuals page.", id);
    }

    [HttpPost]
    public async Task<IActionResult> RemoveSourceMapping(int id, int mappingId, CancellationToken ct)
    {
        var initiative = await LoadAsync(id, ct);
        if (initiative is null)
        {
            return NotFound();
        }

        if (!InitiativeAccess.CanManage(currentUser, initiative))
        {
            return Forbid();
        }

        var mapping = initiative.SourceMappings.FirstOrDefault(m => m.Id == mappingId);
        if (mapping is null)
        {
            return NotFound();
        }

        initiative.SourceMappings.Remove(mapping);
        db.InitiativeSourceMappings.Remove(mapping);
        audit.Record(Entity, initiative.Id, AuditActions.Update, new { Action = "RemoveSourceMapping", mapping.Source, mapping.ExternalProjectId });
        await db.SaveChangesAsync(ct);
        return RedirectWithSuccess($"Mapping to {mapping.Source} '{mapping.ExternalProjectId}' removed.", id);
    }

    // ----- Helpers -----

    private Task<Initiative?> LoadAsync(int id, CancellationToken ct, bool includeHistory = false)
    {
        IQueryable<Initiative> query = db.Initiatives
            .Include(i => i.BusinessUnit)
            .Include(i => i.ParticipatingBusinessUnits).ThenInclude(p => p.BusinessUnit)
            .Include(i => i.Members)
            .Include(i => i.Phases)
            .Include(i => i.Allocations).ThenInclude(a => a.ResourceType)
            .Include(i => i.Allocations).ThenInclude(a => a.BusinessUnit)
            .Include(i => i.Allocations).ThenInclude(a => a.Pod)
            .Include(i => i.Allocations).ThenInclude(a => a.Vendor)
            .Include(i => i.Allocations).ThenInclude(a => a.ResourcingClass)
            .Include(i => i.Allocations).ThenInclude(a => a.Seniority)
            .Include(i => i.Allocations).ThenInclude(a => a.People).ThenInclude(p => p.Person)
            .Include(i => i.NonLaborCosts).ThenInclude(c => c.CostCatalogItem)
            .Include(i => i.Baselines).ThenInclude(b => b.Lines)
            .Include(i => i.Baselines).ThenInclude(b => b.NonLaborLines)
            .Include(i => i.RebaselineRequests)
            .Include(i => i.ActivationRequests)
            .Include(i => i.SourceMappings)
            .Include(i => i.ScenarioOf)
            .Include(i => i.Scenarios)
            .AsSplitQuery();
        if (includeHistory)
        {
            query = query.Include(i => i.Phases).ThenInclude(p => p.DateHistory)
                .Include(i => i.Notes).ThenInclude(n => n.ForecastBaseline)
                .Include(i => i.ChangeRequests).ThenInclude(c => c.ResultingBaseline);
        }

        return query.FirstOrDefaultAsync(i => i.Id == id, ct);
    }

    private Task<List<RateCard>> LoadRateCardsAsync(CancellationToken ct) => db.PricingRateCardsAsync(ct);

    private async Task PopulateEditLists(CancellationToken ct)
    {
        ViewBag.BusinessUnits = await BusinessUnitListAsync(ct, includeInactive: false);
        ViewBag.AllBusinessUnits = await db.BusinessUnits.Where(b => b.IsActive).OrderBy(b => b.Name).Select(b => new NamedId(b.Id, b.Name)).ToListAsync(ct);
        ViewBag.SizeOptions = await SizeOptionsAsync(ct);
    }

    /// <summary>Makes the join rows match the posted list; the sponsor is implied and never stored twice.</summary>
    private void SyncParticipants(Initiative initiative, IEnumerable<int> requested)
    {
        var wanted = requested.Where(id => id != initiative.BusinessUnitId).Distinct().ToHashSet();
        foreach (var stale in initiative.ParticipatingBusinessUnits.Where(p => !wanted.Contains(p.BusinessUnitId)).ToList())
        {
            initiative.ParticipatingBusinessUnits.Remove(stale);
            if (stale.InitiativeId != 0)
            {
                db.InitiativeBusinessUnits.Remove(stale);
            }
        }

        foreach (var id in wanted.Where(id => initiative.ParticipatingBusinessUnits.All(p => p.BusinessUnitId != id)))
        {
            initiative.ParticipatingBusinessUnits.Add(new InitiativeBusinessUnit { BusinessUnitId = id });
        }
    }

    private static string ClassLabel(InitiativeAllocation allocation) =>
        allocation.ResourcingClass?.Name ?? $"Class #{allocation.ResourcingClassId}";

    private async Task<IReadOnlyList<ResourcingClass>> ActiveClassesAsync(CancellationToken ct) =>
        await db.ResourcingClasses.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(ct);

    /// <summary>Blank Add-allocation row: first active class (Internal by default) with that class's labor Capex % default.</summary>
    private static AllocationEditModel NewAllocationModel(int initiativeId, int businessUnitId, IReadOnlyList<ResourcingClass> classes)
    {
        var first = classes.FirstOrDefault(c => !c.IsVendor) ?? classes.FirstOrDefault();
        return new AllocationEditModel
        {
            InitiativeId = initiativeId,
            BusinessUnitId = businessUnitId,
            ResourcingClassId = first?.Id ?? ResourcingClass.InternalId,
            CapexPercent = first?.DefaultCapexPercent ?? 0
        };
    }

    /// <summary>The vendor to store: only vendor-backed classes carry one.</summary>
    private async Task<int?> VendorForAsync(AllocationEditModel model, CancellationToken ct) =>
        await db.ResourcingClasses.AnyAsync(c => c.Id == model.ResourcingClassId && c.IsVendor, ct) ? model.VendorId : null;

    private Task<bool> VendorExistsAsync(int? vendorId, CancellationToken ct) =>
        vendorId is null ? Task.FromResult(false) : db.Vendors.AnyAsync(v => v.Id == vendorId, ct);

    private static string? ValidateVendor(ResourcingClass? cls, int? vendorId, bool vendorExists)
    {
        if (cls is null)
        {
            return "Select a resourcing class.";
        }

        if (!cls.IsVendor)
        {
            return null;
        }

        if (vendorId is null)
        {
            return "Select a vendor for vendor-supplied resources.";
        }

        return vendorExists ? null : "Select a vendor from the catalog.";
    }

    // Only sizes backed by an allocation template are selectable; conversions just annotate them with hours.
    private async Task<IReadOnlyList<SizeOption>> SizeOptionsAsync(CancellationToken ct)
    {
        var templates = await db.AllocationTemplates.Select(t => new { t.Method, t.SizeKey }).Distinct().ToListAsync(ct);
        var conversions = await db.SizingConversions.ToListAsync(ct);
        return templates
            .Select(t => new SizeOption(t.Method, t.SizeKey,
                conversions.FirstOrDefault(c => c.Method == t.Method && c.Key == t.SizeKey)?.Hours))
            .OrderBy(o => o.Method).ThenBy(o => o.Hours ?? decimal.MaxValue).ThenBy(o => o.Key)
            .ToList();
    }

    private async Task<SelectList> BusinessUnitListAsync(CancellationToken ct, bool includeInactive)
    {
        var query = includeInactive ? db.BusinessUnits : db.BusinessUnits.Where(b => b.IsActive);
        return new SelectList(await query.OrderBy(b => b.Name).ToListAsync(ct), "Id", "Name");
    }

    /// <summary>Source phases grouped by initiative (this one first, then every other non-scenario initiative), plus this initiative's phases as targets.</summary>
    private async Task PopulateCopyAllocationLists(Initiative initiative, CancellationToken ct)
    {
        ViewBag.Initiative = initiative;
        ViewBag.TargetPhases = new SelectList(initiative.Phases.OrderBy(p => p.Sequence), "Id", "Name");

        var phases = await db.Phases.AsNoTracking()
            .Where(p => p.Initiative!.ScenarioOfId == null || p.InitiativeId == initiative.Id)
            .Where(p => db.InitiativeAllocations.Any(a => a.PhaseId == p.Id))
            .Select(p => new { p.Id, p.Name, p.InitiativeId, InitiativeName = p.Initiative!.Name, p.Initiative.Status, p.Sequence, Lines = db.InitiativeAllocations.Count(a => a.PhaseId == p.Id) })
            .ToListAsync(ct);
        var groups = phases.GroupBy(p => p.InitiativeId).ToDictionary(
            g => g.Key,
            g => new SelectListGroup { Name = g.Key == initiative.Id ? $"{g.First().InitiativeName} (this initiative)" : $"{g.First().InitiativeName} · {g.First().Status}" });
        ViewBag.SourcePhases = phases
            .OrderBy(p => p.InitiativeId == initiative.Id ? 0 : 1).ThenBy(p => p.InitiativeName).ThenBy(p => p.Sequence)
            .Select(p => new SelectListItem($"{p.Name} ({p.Lines} line{(p.Lines == 1 ? string.Empty : "s")})", p.Id.ToString()) { Group = groups[p.InitiativeId] })
            .ToList();
    }

    private async Task PopulateAllocationLists(Initiative initiative, CancellationToken ct, InitiativeAllocation? existing = null)
    {
        ViewBag.Initiative = initiative;
        ViewBag.Phases = new SelectList(initiative.Phases.OrderBy(p => p.Sequence), "Id", "Name");
        var options = await BuildRateOptionsAsync(initiative, await LoadRateCardsAsync(ct), ct);
        ViewBag.PodAllocation = existing?.PodId is not null;
        if (existing?.PodId is not null)
        {
            var bu = await db.BusinessUnits.FindAsync([existing.BusinessUnitId], ct);
            if (bu is not null && options.BusinessUnits.All(b => b.Id != bu.Id))
                options = options with { BusinessUnits = options.BusinessUnits.Append(new NamedId(bu.Id, bu.Name)).ToList() };
            var people = await db.People.Where(p => p.IsActive || existing.PersonIds.Contains(p.Id)).OrderBy(p => p.DisplayName)
                .Select(p => new PersonOption(p.Id, p.DisplayName, p.ResourceTypeId, p.SeniorityId, p.BusinessUnitId, p.ResourcingClassId, p.VendorId)).ToListAsync(ct);
            options = options with { People = people };
        }
        ViewBag.RateOptions = options;
        ViewBag.CurrentVendor = existing?.VendorId is int vendorId && options.Vendors.All(v => v.Id != vendorId)
            ? await db.Vendors.FindAsync([vendorId], ct)
            : null;
        ViewBag.CurrentSeniority = null;
        if (initiative.PlanningMode == PlanningMode.FixedDuration)
        {
            var calendar = await workCalendar.GetAsync(ct);
            ViewBag.HoursPerDay = calendar.HoursPerDay;
            ViewBag.PhaseWorkingDays = initiative.Phases.ToDictionary(p => p.Id, p => DurationCalculator.WorkingDays(p.PlannedStart, p.PlannedEnd, calendar.Holidays));
        }
    }

    private async Task ValidateInitiative(InitiativeEditModel model, CancellationToken ct)
    {
        if (!await db.BusinessUnits.AnyAsync(b => b.Id == model.BusinessUnitId && b.IsActive, ct))
        {
            ModelState.AddModelError(nameof(model.BusinessUnitId), "Select an active business unit.");
        }

        var participants = model.ParticipatingBusinessUnitIds.Where(id => id != model.BusinessUnitId).Distinct().ToList();
        if (participants.Count > 0)
        {
            var known = await db.BusinessUnits.Where(b => participants.Contains(b.Id)).Select(b => b.Id).ToListAsync(ct);
            if (known.Count != participants.Count)
            {
                ModelState.AddModelError(nameof(model.ParticipatingBusinessUnitIds), "Select participating business units from the list.");
            }
        }

        ValidateSchedule(model);

        if (model.SizingMethod == SizingMethod.Direct)
        {
            return;
        }

        var key = model.SizeKey?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            ModelState.AddModelError(nameof(model.SizeKey), "Size is required for relative sizing.");
        }
        else if (!await db.AllocationTemplates.AnyAsync(t => t.Method == model.SizingMethod && t.SizeKey == key, ct))
        {
            ModelState.AddModelError(nameof(model.SizeKey), $"'{key}' is not a defined {model.SizingMethod} size. Choose a size that has an allocation template.");
        }
    }

    private void ValidateSchedule(InitiativeEditModel model)
    {
        if (model.PlanningMode != PlanningMode.FixedDuration)
        {
            return;
        }

        if (model.TargetEnd is null)
        {
            ModelState.AddModelError(nameof(model.TargetEnd), "Target end is required for fixed-duration initiatives.");
        }
        else if (model.TargetEnd < model.TargetStart)
        {
            ModelState.AddModelError(nameof(model.TargetEnd), "Target end must be on or after target start.");
        }
    }

    private void ValidateFixedDurationTiling(Initiative initiative, IEnumerable<Phase> phases)
    {
        if (initiative.PlanningMode != PlanningMode.FixedDuration || initiative.TargetEnd is null)
        {
            return;
        }

        var error = DurationCalculator.ValidateTiling(initiative.TargetStart, initiative.TargetEnd.Value, phases);
        if (error is not null)
        {
            ModelState.AddModelError(nameof(PhaseEditModel.PlannedStart), $"Fixed-duration phases must tile the target window contiguously. {error}");
        }
    }

    /// <summary>In fixed-duration mode hours are derived from AllocationPercent × working days; in effort-driven mode they are as entered.</summary>
    private async Task ApplyAllocationEffortAsync(Initiative initiative, InitiativeAllocation allocation, AllocationEditModel model, CancellationToken ct)
    {
        if (initiative.PlanningMode != PlanningMode.FixedDuration)
        {
            allocation.AllocationPercent = null;
            return;
        }

        var phase = initiative.Phases.First(p => p.Id == allocation.PhaseId);
        var calendar = await workCalendar.GetAsync(ct);
        allocation.AllocationPercent = model.AllocationPercent;
        allocation.EstimatedHours = DurationCalculator.Hours(allocation, phase, calendar.Holidays, calendar.HoursPerDay);
    }

    private static int RecomputeFixedDurationHours(Initiative initiative, IEnumerable<InitiativeAllocation> allocations, WorkCalendar calendar)
    {
        var phases = initiative.Phases.ToDictionary(p => p.Id);
        var changed = 0;
        foreach (var allocation in allocations)
        {
            if (allocation.AllocationPercent is null || !phases.TryGetValue(allocation.PhaseId, out var phase))
            {
                continue;
            }

            var hours = DurationCalculator.Hours(allocation, phase, calendar.Holidays, calendar.HoursPerDay);
            if (hours != allocation.EstimatedHours)
            {
                allocation.EstimatedHours = hours;
                changed++;
            }
        }

        return changed;
    }

    private static FixedDurationSummary BuildFixedDurationSummary(Initiative initiative, IReadOnlyList<Phase> phases, ForecastResult forecast, WorkCalendar calendar)
    {
        var end = initiative.TargetEnd!.Value;
        var workingDays = DurationCalculator.WorkingDays(initiative.TargetStart, end, calendar.Holidays);
        var capacity = workingDays * calendar.HoursPerDay;
        return new FixedDurationSummary(
            initiative.TargetStart, end,
            Math.Max(0, end.DayNumber - initiative.TargetStart.DayNumber + 1),
            workingDays, calendar.HoursPerDay,
            capacity <= 0 ? 0 : Math.Round(forecast.TotalHours / capacity, 2, MidpointRounding.AwayFromZero),
            phases.ToDictionary(p => p.Id, p => DurationCalculator.WorkingDays(p.PlannedStart, p.PlannedEnd, calendar.Holidays)));
    }

    private void ValidatePhase(PhaseEditModel model, Initiative initiative)
    {
        if (model.PlannedEnd < model.PlannedStart)
        {
            ModelState.AddModelError(nameof(model.PlannedEnd), "Planned end must be on or after planned start.");
        }

        var name = model.Name?.Trim() ?? "";
        if (name.Length > 0 && initiative.Phases.Any(p => p.Id != model.Id && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            ModelState.AddModelError(nameof(model.Name), $"A phase named '{name}' already exists.");
        }
    }

    /// <summary>Priced (type, seniority, location, class, vendor) combinations per published card, plus fallbacks for when nothing is priced yet.</summary>
    private async Task<RateOptionsData> BuildRateOptionsAsync(Initiative initiative, IReadOnlyList<RateCard> cards, CancellationToken ct)
    {
        var types = await db.ResourceTypes.Where(t => t.IsActive).OrderBy(t => t.Name).Select(t => new NamedId(t.Id, t.Name)).ToListAsync(ct);
        var typeNames = types.ToDictionary(t => t.Id, t => t.Name);
        var participantIds = initiative.ParticipatingBusinessUnitIds.ToHashSet();
        var businessUnits = await db.BusinessUnits.Where(b => participantIds.Contains(b.Id)).OrderBy(b => b.Name).Select(b => new NamedId(b.Id, b.Name)).ToListAsync(ct);
        var vendors = await db.Vendors.Where(v => v.IsActive).OrderBy(v => v.Name).Select(v => new NamedId(v.Id, v.Name)).ToListAsync(ct);
        var seniorities = await db.SeniorityLevels.Where(s => s.IsActive).OrderBy(s => s.SortOrder).ThenBy(s => s.Name).Select(s => new NamedId(s.Id, s.Name)).ToListAsync(ct);
        var seniorityOrder = seniorities.Select((s, i) => (s.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var cardOptions = cards
            .Where(RateResolver.IsPricing)
            .OrderBy(c => c.EffectiveStart).ThenBy(c => c.Id)
            .Select(c => new RateCardOptions(c.Id, c.EffectiveStart, c.EffectiveEnd, c.Entries
                .Where(e => typeNames.ContainsKey(e.ResourceTypeId))
                .OrderBy(e => typeNames[e.ResourceTypeId]).ThenBy(e => seniorityOrder.GetValueOrDefault(e.SeniorityId, int.MaxValue)).ThenBy(e => e.Location).ThenBy(e => e.ResourcingClassId).ThenBy(e => e.VendorId)
                .Select(e => new RateOption(e.ResourceTypeId, typeNames[e.ResourceTypeId], e.SeniorityId, e.Location, e.ResourcingClassId, e.VendorId, e.HourlyRate))
                .ToList()))
            .ToList();
        var locations = cards.SelectMany(c => c.Entries.Select(e => e.Location))
            .Append("Onshore")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(l => l, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var assignedIds = await db.InitiativeAllocationPeople.Where(s => s.Allocation!.InitiativeId == initiative.Id).Select(s => s.PersonId).ToListAsync(ct);
        var people = await db.People.AsNoTracking()
            .Where(p => (p.IsActive && participantIds.Contains(p.BusinessUnitId)) || assignedIds.Contains(p.Id))
            .OrderBy(p => p.DisplayName)
            .Select(p => new PersonOption(p.Id, p.DisplayName, p.ResourceTypeId, p.SeniorityId, p.BusinessUnitId, p.ResourcingClassId, p.VendorId))
            .ToListAsync(ct);
        var usedClassIds = initiative.Allocations.Select(a => a.ResourcingClassId).ToHashSet();
        var classes = await db.ResourcingClasses.AsNoTracking()
            .Where(c => c.IsActive || usedClassIds.Contains(c.Id))
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .Select(c => new ClassOption(c.Id, c.Name, c.IsVendor, c.DefaultCapexPercent))
            .ToListAsync(ct);
        return new RateOptionsData(
            businessUnits,
            initiative.BusinessUnitId,
            cardOptions,
            initiative.Phases.ToDictionary(p => p.Id, p => p.PlannedStart),
            types,
            locations,
            vendors,
            seniorities,
            people,
            classes);
    }

    /// <summary>Named people must be active, in a participating BU and match the allocation's type / seniority / BU / class / vendor; each person fills one of the <see cref="AllocationEditModel.Quantity"/> seats.</summary>
    private async Task ValidateAllocationPersonAsync(AllocationEditModel model, Initiative initiative, InitiativeAllocation? existing, CancellationToken ct)
    {
        model.PersonIds = model.PersonIds.Distinct().ToList();
        if (model.PersonIds.Count == 0)
        {
            return;
        }

        if (model.PersonIds.Count > model.Quantity)
        {
            ModelState.AddModelError(nameof(model.Quantity), $"{model.PersonIds.Count} people are named but the quantity is {model.Quantity}; raise the quantity or remove people.");
        }

        var vendorId = await VendorForAsync(model, ct);
        var people = await db.People.AsNoTracking().Where(p => model.PersonIds.Contains(p.Id)).ToListAsync(ct);
        if (people.Count != model.PersonIds.Count)
        {
            ModelState.AddModelError(nameof(model.PersonIds), "Select people from the roster or leave the seats unassigned.");
            return;
        }

        foreach (var person in people)
        {
            if (!person.IsActive && existing?.PersonIds.Contains(person.Id) != true)
            {
                ModelState.AddModelError(nameof(model.PersonIds), $"{person.DisplayName} is inactive on the roster.");
            }

            if (existing?.PodId is null && (!initiative.ParticipatingBusinessUnitIds.Contains(person.BusinessUnitId) || person.BusinessUnitId != model.BusinessUnitId))
            {
                ModelState.AddModelError(nameof(model.PersonIds), $"{person.DisplayName} belongs to a different business unit than this allocation.");
            }

            if (person.ResourceTypeId != model.ResourceTypeId || person.SeniorityId != model.SeniorityId
                || person.ResourcingClassId != model.ResourcingClassId || person.VendorId != vendorId)
            {
                ModelState.AddModelError(nameof(model.PersonIds), $"{person.DisplayName}'s roster resource type / seniority / class (and vendor) do not match this allocation. Change the allocation or the roster entry.");
            }
        }
    }

    private static List<InitiativeAllocationPerson> SeatsFor(AllocationEditModel model) =>
        model.PersonIds.Distinct().Select(id => new InitiativeAllocationPerson { PersonId = id }).ToList();

    private async Task ValidateAllocation(AllocationEditModel model, Initiative initiative, CancellationToken ct, InitiativeAllocation? existing = null)
    {
        if (model.BusinessUnitId == 0)
        {
            model.BusinessUnitId = initiative.BusinessUnitId;
        }

        var phase = initiative.Phases.FirstOrDefault(p => p.Id == model.PhaseId);
        if (phase is null)
        {
            ModelState.AddModelError(nameof(model.PhaseId), initiative.Phases.Count == 0
                ? "Add a phase before adding allocations."
                : "Select a phase that belongs to this initiative.");
        }

        var participates = initiative.ParticipatingBusinessUnitIds.Contains(model.BusinessUnitId);
        if (!participates && !(existing?.PodId is not null && existing.BusinessUnitId == model.BusinessUnitId))
        {
            ModelState.AddModelError(nameof(model.BusinessUnitId), "Select one of the initiative's participating business units.");
        }

        var resourcingClass = await db.ResourcingClasses.AsNoTracking().FirstOrDefaultAsync(c => c.Id == model.ResourcingClassId, ct);
        var vendorError = ValidateVendor(resourcingClass, model.VendorId, await VendorExistsAsync(model.VendorId, ct));
        if (vendorError is not null)
        {
            ModelState.AddModelError(resourcingClass is null ? nameof(model.ResourcingClassId) : nameof(model.VendorId), vendorError);
        }
        else if (!resourcingClass!.IsActive && existing?.ResourcingClassId != resourcingClass.Id)
        {
            ModelState.AddModelError(nameof(model.ResourcingClassId), $"{resourcingClass.Name} is inactive; pick an active resourcing class.");
        }

        if (!await db.ResourceTypes.AnyAsync(t => t.Id == model.ResourceTypeId, ct))
        {
            ModelState.AddModelError(nameof(model.ResourceTypeId), "Select a resource type.");
        }

        await ValidateAllocationPersonAsync(model, initiative, existing, ct);

        if (!await db.SeniorityLevels.AnyAsync(s => s.Id == model.SeniorityId, ct))
        {
            ModelState.AddModelError(nameof(model.SeniorityId), "Select a seniority level.");
        }
        else if (phase is not null && participates && vendorError is null)
        {
            var priced = RateResolver.PricedEntries(await LoadRateCardsAsync(ct), phase.PlannedStart);
            var location = model.Location.Trim();
            var vendorId = resourcingClass!.IsVendor ? model.VendorId : null;
            var unchanged = existing is not null
                && existing.ResourceTypeId == model.ResourceTypeId && existing.SeniorityId == model.SeniorityId
                && existing.ResourcingClassId == model.ResourcingClassId && existing.VendorId == vendorId
                && string.Equals(existing.Location, location, StringComparison.OrdinalIgnoreCase);
            if (priced.Count > 0 && !unchanged && !priced.Any(e =>
                    e.ResourceTypeId == model.ResourceTypeId && e.SeniorityId == model.SeniorityId && e.ResourcingClassId == model.ResourcingClassId
                    && RateResolver.VendorMatches(e.VendorId, vendorId)
                    && string.Equals(e.Location, location, StringComparison.OrdinalIgnoreCase)))
            {
                ModelState.AddModelError(nameof(model.ResourceTypeId),
                    $"No published rate for that resource type / seniority / location / class{(vendorId is null ? string.Empty : " / vendor")} on {phase.PlannedStart:yyyy-MM-dd}. Pick a priced combination or add it to the rate card.");
            }
        }

        if (initiative.PlanningMode == PlanningMode.FixedDuration)
        {
            if (model.AllocationPercent is null)
            {
                ModelState.AddModelError(nameof(model.AllocationPercent), "Allocation % is required for fixed-duration initiatives; hours are computed from it.");
            }
        }
        else if (model.EstimatedHours < 0.25m)
        {
            ModelState.AddModelError(nameof(model.EstimatedHours), "Hours must be at least 0.25.");
        }
    }

    private Task<InitiativeNonLaborCost?> LoadNonLaborCostAsync(int id, CancellationToken ct) =>
        db.InitiativeNonLaborCosts
            .Include(c => c.Initiative!).ThenInclude(i => i.Members)
            .Include(c => c.Initiative!).ThenInclude(i => i.RebaselineRequests)
            .Include(c => c.Initiative!).ThenInclude(i => i.Phases)
            .AsSplitQuery()
            .FirstOrDefaultAsync(c => c.Id == id, ct);

    private Task<List<CatalogOption>> CatalogOptionsAsync(CancellationToken ct) =>
        db.CostCatalogItems.Where(i => i.IsActive).OrderBy(i => i.Category).ThenBy(i => i.Name)
            .Select(i => new CatalogOption(i.Id, i.Category, i.Name, i.Vendor, i.BillingModel, i.UnitCost, i.CapexPercent))
            .ToListAsync(ct);

    private static Dictionary<int, (DateOnly Start, DateOnly End)> CostPreviewWindows(Initiative initiative)
    {
        var windows = initiative.Phases.ToDictionary(p => p.Id, p => (p.PlannedStart, p.PlannedEnd));
        windows[0] = (initiative.TargetStart, NonLaborCostCalculator.InitiativeEnd(initiative));
        return windows;
    }

    private async Task PopulateNonLaborLists(Initiative initiative, CancellationToken ct)
    {
        ViewBag.Initiative = initiative;
        ViewBag.Phases = new SelectList(initiative.Phases.OrderBy(p => p.Sequence), "Id", "Name");
        ViewBag.CatalogOptions = await CatalogOptionsAsync(ct);
        ViewBag.CostPreviewWindows = CostPreviewWindows(initiative);
    }

    private async Task ValidateNonLaborCost(NonLaborCostEditModel model, Initiative initiative, CancellationToken ct)
    {
        if (model.Category == CostCategory.Labor)
        {
            ModelState.AddModelError(nameof(model.Category), "Labor is planned through allocations; pick a non-labor category.");
        }

        if (model.PhaseId is { } phaseId && initiative.Phases.All(p => p.Id != phaseId))
        {
            ModelState.AddModelError(nameof(model.PhaseId), "Select a phase that belongs to this initiative, or leave blank for the whole initiative.");
        }

        if (model.CostCatalogItemId is { } catalogId && !await db.CostCatalogItems.AnyAsync(i => i.Id == catalogId, ct))
        {
            ModelState.AddModelError(nameof(model.CostCatalogItemId), "Select a catalog item.");
        }

        if (model.StartDate is null != model.EndDate is null)
        {
            ModelState.AddModelError(nameof(model.EndDate), "Enter both start and end dates, or leave both blank to use the phase/initiative window.");
        }
        else if (model.EndDate < model.StartDate)
        {
            ModelState.AddModelError(nameof(model.EndDate), "End must be on or after start.");
        }
    }

    private static void ApplyNonLaborCost(InitiativeNonLaborCost line, NonLaborCostEditModel model)
    {
        line.PhaseId = model.PhaseId;
        line.CostCatalogItemId = model.CostCatalogItemId;
        line.Category = model.Category;
        line.Description = model.Description.Trim();
        line.BillingModel = model.BillingModel;
        line.Quantity = model.Quantity;
        line.UnitCost = model.UnitCost!.Value;
        line.StartDate = model.StartDate;
        line.EndDate = model.EndDate;
        line.CapexPercent = model.CapexPercent;
        line.ContractReference = string.IsNullOrWhiteSpace(model.ContractReference) ? null : model.ContractReference.Trim();
        line.CostCenter = string.IsNullOrWhiteSpace(model.CostCenter) ? null : model.CostCenter.Trim();
    }

    private static object NonLaborSnapshot(InitiativeNonLaborCost c) =>
        new { c.InitiativeId, c.PhaseId, c.CostCatalogItemId, c.Category, c.Description, c.BillingModel, c.Quantity, c.UnitCost, c.StartDate, c.EndDate, c.CapexPercent, c.ContractReference, c.CostCenter };

    private string FirstError() =>
        ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).FirstOrDefault(m => !string.IsNullOrEmpty(m)) ?? "Invalid input.";

    private IActionResult RedirectWithSuccess(string message, int id)
    {
        TempData["Success"] = message;
        return RedirectToAction(nameof(Details), new { id });
    }

    private IActionResult RedirectWithError(string message, int id)
    {
        TempData["Error"] = message;
        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>Redirect to Details with ModelState errors and the posted values for the inline form <paramref name="formId"/>, so it redisplays them field by field.</summary>
    private IActionResult RedirectWithFormErrors(string formId, int id)
    {
        TempData["Error"] = FirstError();
        TempData[InlineFormErrors.Key] = InlineFormErrors.Serialize(formId, ModelState, Request.Form);
        return RedirectToAction(nameof(Details), new { id });
    }

    private static object Snapshot(Initiative i) =>
        new { i.Name, i.Description, i.BusinessUnitId, ParticipatingBusinessUnitIds = i.ParticipatingBusinessUnitIds.ToList(), i.SponsoringTeam, i.SizingMethod, i.SizeKey, i.PlanningMode, i.TargetStart, i.TargetEnd, i.VarianceThresholdPct, i.ContingencyPct, i.EstimateConfidence, i.ApprovedBudget, i.BudgetFiscalYear };

    private static string? NormalizeFiscalYear(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static object AllocationSnapshot(InitiativeAllocation a) =>
        new { a.InitiativeId, a.PhaseId, a.BusinessUnitId, a.ResourceTypeId, a.SeniorityId, a.Location, a.ResourcingClassId, a.VendorId, PersonIds = a.PersonIds.ToList(), a.Quantity, a.AllocationPercent, a.EstimatedHours, a.CapexPercent, a.ContractReference, a.CostCenter };

    private static List<RollupRow> Rollup(ForecastResult forecast, Func<ForecastLine, string> key, IEnumerable<string>? order = null)
    {
        var rows = forecast.Lines.GroupBy(key)
            .Select(g => new RollupRow(g.Key, g.Sum(l => l.Hours), g.Sum(l => l.Cost), g.Any(l => l.IsUnpriced)))
            .ToList();
        if (order is null)
        {
            return rows.OrderByDescending(r => r.Cost).ToList();
        }

        var rank = order.Select((name, idx) => (name, idx)).ToDictionary(x => x.name, x => x.idx);
        return rows.OrderBy(r => rank.GetValueOrDefault(r.Label, int.MaxValue)).ToList();
    }

    /// <summary>Hours / cost per named person, one seat each (a line's total divided by its quantity).</summary>
    private static List<RollupRow> RollupByPerson(ForecastResult forecast) =>
        forecast.Lines
            .SelectMany(l => l.Allocation.NamedPeople.Select(p => (p.DisplayName, l)))
            .GroupBy(x => x.DisplayName)
            .Select(g => new RollupRow(g.Key, g.Sum(x => x.l.HoursPerSeat), g.Sum(x => x.l.CostPerSeat), g.Any(x => x.l.IsUnpriced)))
            .OrderByDescending(r => r.Cost)
            .ToList();

    private static List<GanttBar> BuildGantt(IReadOnlyList<Phase> phases)
    {
        if (phases.Count == 0)
        {
            return [];
        }

        var start = phases.Min(p => p.PlannedStart);
        var end = phases.Max(p => p.PlannedEnd);
        var span = Math.Max(1, end.DayNumber - start.DayNumber + 1);
        return phases.Select(p => new GanttBar(
            p,
            100.0 * (p.PlannedStart.DayNumber - start.DayNumber) / span,
            Math.Max(1.0, 100.0 * (p.PlannedEnd.DayNumber - p.PlannedStart.DayNumber + 1) / span))).ToList();
    }
}
