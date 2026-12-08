using System.Text;
using InitiativeScoping.Application.Exports;
using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Domain.Enums;
using InitiativeScoping.Domain.Services;

namespace InitiativeScoping.Domain.Tests;

public class PortfolioCalculatorTests
{
    private static readonly Dictionary<int, string> TypeNames = new() { [1] = "Software Engineer" };

    private static RateCard Card() => new()
    {
        Id = 1, Name = "c", EffectiveStart = new DateOnly(2026, 1, 1), Status = RateCardStatus.Published,
        Entries = [new RateCardEntry { ResourceTypeId = 1, SeniorityId = 3, Location = "Onshore", ResourcingClassId = ResourcingClass.InternalId, HourlyRate = 100m }]
    };

    private static Initiative Initiative(int id, string bu, InitiativeStatus status, bool vendor = false, decimal? baselineCost = null, decimal? threshold = null)
    {
        var i = new Initiative
        {
            Id = id, Name = $"I{id}", BusinessUnitId = 1, BusinessUnit = new BusinessUnit { Id = 1, Name = bu }, Status = status,
            TargetStart = new DateOnly(2026, 3, 1), CreatedBy = "u", VarianceThresholdPct = threshold
        };
        i.Phases.Add(new Phase { Id = id * 10, InitiativeId = id, Name = "Build", Sequence = 1, PlannedStart = new DateOnly(2026, 3, 1), PlannedEnd = new DateOnly(2026, 3, 31) });
        i.Allocations.Add(new InitiativeAllocation { Id = id * 100, InitiativeId = id, PhaseId = id * 10, BusinessUnitId = 1, BusinessUnit = i.BusinessUnit, ResourceTypeId = 1, SeniorityId = 3, Location = "Onshore", ResourcingClassId = vendor ? ResourcingClass.VendorId : ResourcingClass.InternalId, ResourcingClass = vendor ? TestClasses.Vendor : TestClasses.Internal, Quantity = 1, EstimatedHours = 100m });
        if (baselineCost is not null)
        {
            i.Baselines.Add(new ForecastBaseline
            {
                Id = id, InitiativeId = id, Version = 1, IsCurrent = true, SnapshotBy = "u", TotalHours = 100m, TotalCost = baselineCost.Value,
                Lines = [new ForecastBaselineLine { PhaseName = "Phase", BusinessUnitName = "BU", ResourceTypeName = "Type", SeniorityName = "Senior", ResourcingClassName = "Internal", PhaseId = id * 10, ResourceTypeId = 1, Location = "Onshore", Hours = 100m, HourlyRate = baselineCost.Value / 100m, Cost = baselineCost.Value }]
            });
        }
        return i;
    }

    private static ActualEntry Entry(int initiativeId, decimal hours, decimal cost, bool unmapped = false) => new()
    {
        InitiativeId = initiativeId, ExternalProjectId = "P", SourceReference = Guid.NewGuid().ToString(), WorkDate = new DateOnly(2026, 3, 10),
        Hours = hours, CalculatedCost = cost, IsUnmapped = unmapped, PersonId = 1, Person = new Person { Id = 1, DisplayName = "p", ResourceTypeId = 1, Location = "Onshore" }
    };

    [Fact]
    public void Rolls_up_forecast_baseline_and_actuals_per_initiative_and_in_total()
    {
        var a = Initiative(1, "Boarding", InitiativeStatus.Active, baselineCost: 10_000m);
        var b = Initiative(2, "Boarding", InitiativeStatus.Active, true, baselineCost: 10_000m, threshold: 10m);
        var c = Initiative(3, "Payments", InitiativeStatus.Draft);
        var entries = new List<ActualEntry> { Entry(1, 10, 1_000m), Entry(2, 50, 12_000m), Entry(2, 5, 999m, unmapped: true), Entry(3, 1, 100m) };
        var adjustments = new List<ActualAdjustment> { new() { InitiativeId = 1, Hours = 0, Cost = 500m, Reason = "r", CreatedBy = "u" } };

        var result = PortfolioCalculator.Calculate([a, b, c], [Card()], entries, adjustments, TypeNames, defaultThresholdPct: 10m);

        Assert.Equal(3, result.Count);
        Assert.Equal(2, result.Baselined);
        Assert.Equal(10_000m, result.Rows[0].ForecastCost);
        Assert.Equal(0m, result.Rows[0].VendorForecastCost);
        Assert.Equal(1_500m, result.Rows[0].ActualCost);
        Assert.Equal(-85.0m, result.Rows[0].CostVariancePct);
        Assert.False(result.Rows[0].ExceedsThreshold);
        Assert.Equal(15.0m, result.Rows[0].BurnPct);

        // Vendor allocation has no rate -> unpriced forecast; unmapped entry excluded; +20% breaches 10% threshold.
        Assert.True(result.Rows[1].HasUnpricedForecast);
        Assert.Equal(12_000m, result.Rows[1].ActualCost);
        Assert.Equal(20.0m, result.Rows[1].CostVariancePct);
        Assert.True(result.Rows[1].ExceedsThreshold);
        Assert.Equal(100m, result.Rows[1].BurnPct);

        // Draft with no baseline: variance % undefined, burn measured against forecast.
        Assert.False(result.Rows[2].HasBaseline);
        Assert.Null(result.Rows[2].CostVariancePct);
        Assert.Equal(1.0m, result.Rows[2].BurnPct);

        Assert.Equal(20_000m, result.ForecastCost);
        Assert.Equal(20_000m, result.BaselineCost);
        Assert.Equal(13_600m, result.ActualCost);
        Assert.Equal(-32.5m, result.CostVariancePct);
        Assert.Equal(1, result.OverThreshold);
        Assert.Equal(1, result.Unpriced);
    }

    [Fact]
    public void Groups_by_business_unit_and_status()
    {
        var a = Initiative(1, "Boarding", InitiativeStatus.Active, baselineCost: 10_000m);
        var b = Initiative(2, "Payments", InitiativeStatus.Active, baselineCost: 10_000m, threshold: 5m);
        var c = Initiative(3, "Payments", InitiativeStatus.OnHold);
        var entries = new List<ActualEntry> { Entry(2, 10, 11_000m) };

        var result = PortfolioCalculator.Calculate([a, b, c], [Card()], entries, [], TypeNames, null);

        var payments = Assert.Single(result.ByBusinessUnit, g => g.Label == "Payments");
        Assert.Equal(2, payments.Count);
        Assert.Equal(20_000m, payments.ForecastCost);
        Assert.Equal(10_000m, payments.BaselineCost);
        Assert.Equal(11_000m, payments.ActualCost);
        Assert.Equal(10.0m, payments.CostVariancePct);
        Assert.Equal(1, payments.OverThreshold);

        Assert.Equal(["Active", "OnHold"], result.ByStatus.Select(g => g.Label));
        Assert.Equal(2, result.ByStatus[0].Count);
        Assert.Null(result.ByStatus[1].CostVariancePct);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Actuals_comparison_totals_cover_only_recorded_initiatives_including_recorded_zero(int recorded)
    {
        var initiatives = Enumerable.Range(1, 3).Select(id => Initiative(id, "BU", InitiativeStatus.Active, baselineCost: id * 1000m)).ToList();
        var entries = Enumerable.Range(1, recorded).Select(id => Entry(id, id == 1 ? 0 : 5, id == 1 ? 0 : 500)).ToList();
        var result = PortfolioCalculator.Calculate(initiatives, [Card()], entries, [], TypeNames, null);
        var covered = result.Rows.Where(r => r.Variance.HasActuals).ToList();
        var comparisonBaseline = covered.Sum(r => r.BaselineCost);
        Assert.Equal(recorded, result.WithActuals);
        Assert.Equal(6000, result.BaselineCost);
        Assert.Equal(comparisonBaseline, result.ActualsBaselineCost);
        Assert.Equal(entries.Sum(e => e.Hours), result.ActualHours);
        Assert.Equal(entries.Sum(e => e.CalculatedCost!.Value), result.ActualCost);
        Assert.Equal(covered.Sum(r => r.EacCost), result.EacCost);
        Assert.Equal(recorded == 0 ? (decimal?)null : result.ActualCost - comparisonBaseline, result.CostVariance);
        Assert.Equal(comparisonBaseline == 0 ? (decimal?)null : Math.Round(result.CostVariance!.Value / comparisonBaseline * 100m, 1), result.CostVariancePct);
        foreach (var group in result.ByBusinessUnit.Concat(result.ByStatus))
        {
            Assert.Equal(6000, group.BaselineCost);
            Assert.Equal(recorded, group.WithActuals);
            Assert.Equal(result.CostVariance, group.CostVariance);
            Assert.Equal(result.CostVariancePct, group.CostVariancePct);
        }
    }

    [Fact]
    public void Empty_portfolio_has_no_actuals_comparison()
    {
        var result = PortfolioCalculator.Calculate([], [], [], [], TypeNames, null);
        Assert.Equal(0, result.WithActuals);
        Assert.Null(result.CostVariance);
        Assert.Equal(0, result.EacCost);
        Assert.Null(result.CostVariancePct);
    }

    [Theory]
    [InlineData(false, 1000)]
    [InlineData(true, 1000)]
    [InlineData(true, 0)]
    public void Comparison_eligibility_requires_both_a_baseline_and_recorded_actuals(bool eligible, int baselineCost)
    {
        var baselined = Initiative(1, "BU", InitiativeStatus.Active, baselineCost: baselineCost);
        var unbaselined = Initiative(2, "BU", InitiativeStatus.Active);
        var missing = Initiative(3, "BU", InitiativeStatus.Active, baselineCost: 9999);
        var adjustments = new List<ActualAdjustment> { new() { InitiativeId = 2, Cost = 500, Reason = "unbaselined", CreatedBy = "seed" } };
        if (eligible) adjustments.Add(new ActualAdjustment { InitiativeId = 1, Cost = 0, Reason = "recorded zero", CreatedBy = "seed" });
        var result = PortfolioCalculator.Calculate([baselined, unbaselined, missing], [Card()], [], adjustments, TypeNames, null);
        Assert.Equal(eligible ? 2 : 1, result.WithActuals);
        Assert.Equal(eligible ? 1 : 0, result.ComparableActuals);
        Assert.Equal(500, result.ActualCost);
        Assert.Equal(baselineCost + 9999, result.BaselineCost);
        Assert.Equal(eligible ? -baselineCost : (decimal?)null, result.CostVariance);
        Assert.Equal(eligible ? result.Rows[0].EacCost : 0, result.EacCost);
        Assert.Equal(eligible && baselineCost > 0 ? -100m : (decimal?)null, result.CostVariancePct);
        foreach (var group in result.ByBusinessUnit.Concat(result.ByStatus))
        {
            Assert.Equal(result.WithActuals, group.WithActuals);
            Assert.Equal(result.ComparableActuals, group.ComparableActuals);
            Assert.Equal(result.CostVariance, group.CostVariance);
            Assert.Equal(result.CostVariancePct, group.CostVariancePct);
        }
    }

    [Fact]
    public void Portfolio_export_has_one_row_per_initiative_and_group_tables()
    {
        var a = Initiative(1, "Boarding", InitiativeStatus.Active, baselineCost: 10_000m);
        a.ChangeRequests.Add(new ChangeRequest { Id = 1, InitiativeId = 1, Number = 1, Type = ChangeRequestType.Scope, Title = "Add QA", Description = "d", Reason = "r", RequestedBy = "u", EstimatedCostImpact = 2_000m, ForecastCostBefore = 10_000m, ForecastHoursBefore = 100m });
        a.ChangeRequests.Add(new ChangeRequest { Id = 2, InitiativeId = 1, Number = 2, Type = ChangeRequestType.Cost, Title = "Cheaper vendor", Description = "d", Reason = "r", RequestedBy = "u", Status = ChangeRequestStatus.Pending, ForecastCostBefore = 10_000m, ForecastHoursBefore = 100m });
        a.ChangeRequests.Add(new ChangeRequest { Id = 3, InitiativeId = 1, Number = 3, Type = ChangeRequestType.Schedule, Title = "Slip", Description = "d", Reason = "r", RequestedBy = "u", Status = ChangeRequestStatus.Implemented, ForecastCostBefore = 8_000m, ForecastHoursBefore = 80m, ForecastCostAfter = 10_000m, ForecastHoursAfter = 100m, ResultingBaseline = a.Baselines[0] });
        var result = PortfolioCalculator.Calculate([a], [Card()], [], [], TypeNames, null);

        var tables = PortfolioExport.Build(result);

        Assert.Equal(["Initiatives", "Change requests", "By sponsor business unit", "By status", "By resourcing business unit", "By vendor", "By month", "By fiscal period", "Initiative by month", "Initiative by fiscal period"], tables.Select(t => t.Name));
        var row = Assert.Single(tables[0].Rows);
        Assert.Equal(tables[0].Headers.Count, row.Count);
        Assert.Equal("I1", row[1]);
        Assert.Equal(10_000m, row[tables[0].Headers.ToList().IndexOf("Forecast cost")]);
        Assert.Equal(false, row[tables[0].Headers.ToList().IndexOf("Over threshold")]);
        Assert.Equal(2, row[tables[0].Headers.ToList().IndexOf("Pending change requests")]);
        Assert.Equal(1, row[tables[0].Headers.ToList().IndexOf("Implemented change requests")]);
        Assert.Equal(2_000m, row[tables[0].Headers.ToList().IndexOf("Pending change cost impact")]);

        var changes = tables[1];
        Assert.Equal(3, changes.Rows.Count);
        Assert.All(changes.Rows, r => Assert.Equal(changes.Headers.Count, r.Count));
        var implemented = changes.Rows.Single(r => Equals(r[changes.Headers.ToList().IndexOf("Code")], "CR-3"));
        Assert.Equal(2_000m, implemented[changes.Headers.ToList().IndexOf("Actual cost impact")]);
        Assert.Equal(20m, implemented[changes.Headers.ToList().IndexOf("Actual hours impact")]);
        Assert.Equal(1, implemented[changes.Headers.ToList().IndexOf("Resulting baseline version")]);
    }

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(false, true, 1000)]
    [InlineData(true, false, 0)]
    [InlineData(true, true, 0)]
    [InlineData(true, true, 1000)]
    public void Group_exports_leave_unmeasured_variance_blank_but_preserve_measured_zero(bool recorded, bool baselined, int baselineCost)
    {
        var initiative = Initiative(1, "BU", InitiativeStatus.Active, baselineCost: baselined ? baselineCost : null);
        var adjustments = recorded ? new List<ActualAdjustment> { new() { InitiativeId = 1, Cost = 0, Reason = "recorded zero", CreatedBy = "seed" } } : [];
        var result = PortfolioCalculator.Calculate([initiative], [Card()], [], adjustments, TypeNames, null);
        decimal? expected = recorded && baselined ? -baselineCost : null;
        Assert.Equal(expected, result.CostVariance);
        foreach (var group in result.ByBusinessUnit.Concat(result.ByStatus)) Assert.Equal(expected, group.CostVariance);
        foreach (var table in PortfolioExport.Build(result).Where(t => t.Name is "By sponsor business unit" or "By status"))
        {
            var column = table.Headers.ToList().IndexOf("Cost variance");
            Assert.Equal(expected, Assert.Single(table.Rows)[column]);
            var csv = Encoding.UTF8.GetString(new CsvExportWriter().Write([table]));
            var cells = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries)[1].TrimEnd('\r').Split(',');
            Assert.Equal(expected?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "", cells[column]);
        }
    }
}

public class CsvExportWriterTests
{
    [Fact]
    public void Writes_invariant_values_and_separates_multiple_tables()
    {
        var tables = new List<ExportTable>
        {
            new("Main", ["Name", "Cost", "Date", "Flag", "Note"], [["A, Inc", 1234.5m, new DateOnly(2026, 3, 2), true, null]]),
            new("Groups", ["Group", "Count"], [["G", 2]])
        };

        var text = Encoding.UTF8.GetString(new CsvExportWriter().Write(tables));

        Assert.Equal(
            "# Main\r\nName,Cost,Date,Flag,Note\r\n\"A, Inc\",1234.5,2026-03-02,Yes,\r\n\r\n# Groups\r\nGroup,Count\r\nG,2\r\n",
            text);
    }

    [Fact]
    public void Single_table_has_no_marker()
    {
        var text = Encoding.UTF8.GetString(new CsvExportWriter().Write([new ExportTable("Only", ["A"], [["x"]])]));
        Assert.Equal("A\r\nx\r\n", text);
    }

    [Fact]
    public void Safe_file_name_strips_invalid_characters()
    {
        Assert.Equal("Q3-Launch-v2", ExportFormats.SafeFileName(" Q3 Launch/v2 "));
        Assert.Equal("export", ExportFormats.SafeFileName("///"));
    }
}
