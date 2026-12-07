namespace InitiativeScoping.Web.Models;

public sealed record ApplySizePreviewModel(int InitiativeId, string InitiativeName, ApplySizeModel Request,
    IReadOnlyList<ApplySizePreviewRow> Removed, IReadOnlyList<ApplySizePreviewRow> Created, string Proof, bool FixedDuration);

public sealed record ApplySizePreviewRow(int Id, string Phase, string ResourceType, string Seniority,
    DateOnly? Start, DateOnly? End, int Quantity, decimal? Percent, decimal Hours, string Origin);
