namespace InitiativeScoping.Web.Models;

public sealed record ApplySizePreviewModel(int InitiativeId, string InitiativeName, ApplySizeModel Request,
    IReadOnlyList<ApplySizePreviewRow> Removed, IReadOnlyList<ApplySizePreviewRow> Created, string Proof, bool FixedDuration,
    IReadOnlyList<ApplySizeCostPreviewRow> Costs);

public sealed record ApplySizeCostPreviewRow(int Id, string Description, string Phase, bool PhaseRemoved,
    DateOnly? BeforeStart, DateOnly? BeforeEnd, DateOnly? AfterStart, DateOnly? AfterEnd,
    string BillingModel, int Quantity, decimal UnitCost, decimal? BeforeCost, decimal? AfterCost);

public sealed record ApplySizePreviewRow(int Id, string Phase, string ResourceType, string Seniority,
    DateOnly? Start, DateOnly? End, int Quantity, decimal? Percent, decimal Hours, string Origin);
