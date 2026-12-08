using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Domain.Enums;

namespace InitiativeScoping.Domain.Services;

/// <summary>One initiative's line on the portfolio dashboard: live forecast, current baseline and spent-to-date side by side.</summary>
public sealed record PortfolioRow(
    Initiative Initiative,
    ForecastResult Forecast,
    VarianceResult Variance,
    MonthlyPhasing Phasing)
{
    public decimal ForecastHours => Forecast.TotalHours;
    public decimal ForecastCost => Forecast.TotalCost;
    public decimal ContingencyPct => Forecast.ContingencyPct;
    public decimal ContingencyCost => Forecast.ContingencyCost;
    public decimal ForecastCostWithContingency => Forecast.TotalCostWithContingency;
    public EstimateConfidence? Confidence => Initiative.EstimateConfidence;
    public BudgetPosition Budget => BudgetCalculator.Calculate(Initiative, Forecast, Variance);
    public decimal? ApprovedBudget => Budget.Budget;
    public decimal? BudgetRemaining => Budget.Remaining;
    public bool OverBudget => Budget.OverBudget;
    public decimal InternalForecastCost => Forecast.Lines.Where(l => !l.Allocation.IsVendor).Sum(l => l.Cost);
    public decimal VendorForecastCost => Forecast.Lines.Where(l => l.Allocation.IsVendor).Sum(l => l.Cost);
    public decimal NonLaborForecastCost => Forecast.NonLaborCost;
    public bool HasBaseline => Variance.Baseline is not null;
    public bool CanCompareActuals => HasBaseline && Variance.HasActuals;
    public int? BaselineVersion => Variance.Baseline?.Version;
    public decimal BaselineHours => Variance.BaselineHours;
    public decimal BaselineCost => Variance.BaselineCost;
    public decimal ActualHours => Variance.ActualHours;
    public decimal ActualCost => Variance.ActualCost;
    public decimal CostVariance => Variance.CostVariance;
    public decimal? CostVariancePct => Variance.CostVariancePct;
    public decimal EacCost => Variance.EacCost;
    public bool ExceedsThreshold => Variance.ExceedsThreshold;
    public bool HasUnpricedForecast => !Forecast.IsComplete;
    public int PendingChangeRequests => Initiative.ChangeRequests.Count(c => c.Status == ChangeRequestStatus.Pending);
    public int ApprovedChangeRequests => Initiative.ChangeRequests.Count(c => c.Status == ChangeRequestStatus.Approved);
    public int ImplementedChangeRequests => Initiative.ChangeRequests.Count(c => c.Status == ChangeRequestStatus.Implemented);
    /// <summary>Sum of requester estimates on change requests still awaiting a decision; null when none carry an estimate.</summary>
    public decimal? PendingChangeCostImpact
    {
        get
        {
            var estimates = Initiative.ChangeRequests.Where(c => c.Status == ChangeRequestStatus.Pending && c.EstimatedCostImpact is not null).Select(c => c.EstimatedCostImpact!.Value).ToList();
            return estimates.Count == 0 ? null : estimates.Sum();
        }
    }
    public bool HasUnpricedActuals => Variance.UnpricedEntries > 0;

    /// <summary>Spent as a share of baseline (or of the live forecast for un-baselined initiatives), capped at 100 for rendering.</summary>
    public decimal BurnPct
    {
        get
        {
            var denominator = HasBaseline ? BaselineCost : ForecastCost;
            return denominator <= 0 ? 0 : Math.Min(100m, Math.Round(ActualCost / denominator * 100m, 1));
        }
    }
}

public sealed record PortfolioGroup(string Label, int Count, decimal ForecastCost, decimal BaselineCost, decimal ActualCost, int OverThreshold)
{
    public int WithActuals { get; init; }
    public int ComparableActuals { get; init; }
    public decimal ComparableActualCost { get; init; }
    public decimal ActualsBaselineCost { get; init; }
    public decimal? CostVariance => ComparableActuals == 0 ? null : ComparableActualCost - ActualsBaselineCost;
    public decimal? CostVariancePct => CostVariance is { } variance && ActualsBaselineCost != 0 ? Math.Round(variance / ActualsBaselineCost * 100m, 1) : null;
}

/// <summary>Labor forecast split by who supplies the resources; an initiative contributes to every group it draws from.</summary>
public sealed record LaborSplitGroup(string Label, int Initiatives, decimal Hours, decimal ForecastCost, bool HasUnpriced);

public sealed record PortfolioResult(IReadOnlyList<PortfolioRow> Rows)
{
    public int Count => Rows.Count;
    public decimal ForecastHours => Rows.Sum(r => r.ForecastHours);
    public decimal ForecastCost => Rows.Sum(r => r.ForecastCost);
    public decimal ContingencyCost => Rows.Sum(r => r.ContingencyCost);
    public decimal ForecastCostWithContingency => Rows.Sum(r => r.ForecastCostWithContingency);
    public int LowConfidence => Rows.Count(r => r.Confidence == EstimateConfidence.Low);
    public int UnratedConfidence => Rows.Count(r => r.Confidence is null);
    public int Budgeted => Rows.Count(r => r.Budget.HasBudget);
    public decimal ApprovedBudget => Rows.Sum(r => r.ApprovedBudget ?? 0m);
    /// <summary>Budget minus expected cost, summed over budgeted initiatives only.</summary>
    public decimal BudgetRemaining => Rows.Sum(r => r.BudgetRemaining ?? 0m);
    public int OverBudget => Rows.Count(r => r.OverBudget);
    public decimal InternalForecastCost => Rows.Sum(r => r.InternalForecastCost);
    public decimal VendorForecastCost => Rows.Sum(r => r.VendorForecastCost);
    public decimal NonLaborForecastCost => Rows.Sum(r => r.NonLaborForecastCost);
    public decimal BaselineHours => Rows.Sum(r => r.BaselineHours);
    public decimal BaselineCost => Rows.Sum(r => r.BaselineCost);
    public int WithActuals => Rows.Count(r => r.Variance.HasActuals);
    public int ComparableActuals => Rows.Count(r => r.CanCompareActuals);
    public decimal ActualsBaselineCost => Rows.Where(r => r.CanCompareActuals).Sum(r => r.BaselineCost);
    public decimal ActualHours => Rows.Where(r => r.Variance.HasActuals).Sum(r => r.ActualHours);
    public decimal EacCost => Rows.Where(r => r.CanCompareActuals).Sum(r => r.EacCost);
    public decimal ActualCost => Rows.Where(r => r.Variance.HasActuals).Sum(r => r.ActualCost);
    public decimal? CostVariance => ComparableActuals == 0 ? null : Rows.Where(r => r.CanCompareActuals).Sum(r => r.CostVariance);
    public decimal? CostVariancePct => CostVariance is { } variance && ActualsBaselineCost != 0 ? Math.Round(variance / ActualsBaselineCost * 100m, 1) : null;
    public int Baselined => Rows.Count(r => r.HasBaseline);
    public int OverThreshold => Rows.Count(r => r.ExceedsThreshold);
    public int Unpriced => Rows.Count(r => r.HasUnpricedForecast || r.HasUnpricedActuals);

    /// <summary>Forecast, baseline and actual cost of the whole portfolio month by month.</summary>
    public MonthlyPhasing ByMonth => MonthlyPhasing.Combine(Rows.Select(r => r.Phasing));

    public IReadOnlyList<PortfolioGroup> ByBusinessUnit =>
        Group(r => r.Initiative.BusinessUnit?.Name ?? "?").OrderByDescending(g => g.ForecastCost).ToList();

    /// <summary>Labor forecast by the allocation's resourcing BU (sponsor rollup above attributes the whole initiative to its sponsor).</summary>
    public IReadOnlyList<LaborSplitGroup> ByResourcingBusinessUnit =>
        SplitLabor(l => l.Allocation.BusinessUnit?.Name ?? "?", _ => true);

    /// <summary>Labor forecast for vendor resources, by vendor.</summary>
    public IReadOnlyList<LaborSplitGroup> ByVendor =>
        SplitLabor(l => l.Allocation.Vendor?.Name ?? "(no vendor)", l => l.Allocation.IsVendor);

    private IReadOnlyList<LaborSplitGroup> SplitLabor(Func<ForecastLine, string> key, Func<ForecastLine, bool> filter) =>
        Rows.SelectMany(r => r.Forecast.Lines.Where(filter).Select(l => (Row: r, Line: l)))
            .GroupBy(x => key(x.Line))
            .Select(g => new LaborSplitGroup(g.Key, g.Select(x => x.Row.Initiative.Id).Distinct().Count(),
                g.Sum(x => x.Line.Hours), g.Sum(x => x.Line.Cost), g.Any(x => x.Line.IsUnpriced)))
            .OrderByDescending(g => g.ForecastCost)
            .ToList();

    public IReadOnlyList<PortfolioGroup> ByStatus =>
        Rows.GroupBy(r => r.Initiative.Status).OrderBy(g => g.Key).Select(g => ToGroup(g.Key.ToString(), g)).ToList();

    private IEnumerable<PortfolioGroup> Group(Func<PortfolioRow, string> key) => Rows.GroupBy(key).Select(g => ToGroup(g.Key, g));

    private static PortfolioGroup ToGroup(string label, IEnumerable<PortfolioRow> rows)
    {
        var list = rows.ToList();
        return new PortfolioGroup(label, list.Count,
            list.Sum(r => r.ForecastCost), list.Sum(r => r.BaselineCost), list.Where(r => r.Variance.HasActuals).Sum(r => r.ActualCost),
            list.Count(r => r.ExceedsThreshold))
        {
            WithActuals = list.Count(r => r.Variance.HasActuals),
            ComparableActuals = list.Count(r => r.CanCompareActuals),
            ComparableActualCost = list.Where(r => r.CanCompareActuals).Sum(r => r.ActualCost),
            ActualsBaselineCost = list.Where(r => r.CanCompareActuals).Sum(r => r.BaselineCost)
        };
    }
}

public static class PortfolioCalculator
{
    /// <summary>
    /// Rolls every initiative up with the same rules as its own pages: live forecast via <see cref="ForecastCalculator"/>,
    /// spent-to-date vs. current baseline via <see cref="VarianceCalculator"/>. Unmapped entries are excluded; unpriced ones count as $0 and are flagged.
    /// </summary>
    public static PortfolioResult Calculate(
        IReadOnlyList<Initiative> initiatives,
        IReadOnlyCollection<RateCard> rateCards,
        IReadOnlyList<ActualEntry> entries,
        IReadOnlyList<ActualAdjustment> adjustments,
        IReadOnlyDictionary<int, string> resourceTypeNames,
        decimal? defaultThresholdPct)
    {
        var entriesByInitiative = entries.Where(e => e.InitiativeId is not null).ToLookup(e => e.InitiativeId!.Value);
        var adjustmentsByInitiative = adjustments.ToLookup(a => a.InitiativeId);

        var rows = initiatives.Select(i =>
            {
                var entriesFor = entriesByInitiative[i.Id].ToList();
                var adjustmentsFor = adjustmentsByInitiative[i.Id].ToList();
                var forecast = ForecastCalculator.Calculate(i, rateCards);
                return new PortfolioRow(
                    i,
                    forecast,
                    VarianceCalculator.Calculate(i, entriesFor, adjustmentsFor, resourceTypeNames, defaultThresholdPct),
                    MonthlyPhasingCalculator.Calculate(i, forecast, i.CurrentBaseline, entriesFor, adjustmentsFor));
            })
            .ToList();

        return new PortfolioResult(rows);
    }
}
