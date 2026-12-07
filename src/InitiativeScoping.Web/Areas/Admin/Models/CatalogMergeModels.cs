namespace InitiativeScoping.Web.Areas.Admin.Models;

public sealed class CatalogMergeRequest
{
    public string Catalog { get; set; } = "";
    public int[] SourceIds { get; set; } = [];
    public int TargetId { get; set; }
    public string[] SourceLocations { get; set; } = [];
    public string? TargetLocation { get; set; }
}

public sealed record MergeOption(int Id, string Name, bool IsActive, bool Protected, bool? IsVendor);
public sealed record LocationUsage(string Value, int Rates, int People, int Allocations, int Frozen)
{
    public int Live => Rates + People + Allocations;
}
public sealed record MergeCount(string Area, int Repointed, int Removed);
public sealed record MergeCollapse(string Area, string Kept, string Removed);
public sealed record MergeRate(int Id, string Description, decimal Rate, bool IsTarget, bool WillRepoint);
public sealed record MergeRateConflict(int Key, IReadOnlyList<MergeRate> Entries)
{
    public int DefaultId => Entries.FirstOrDefault(e => e.IsTarget)?.Id ?? Entries[0].Id;
}

public sealed class CatalogMergeModel
{
    public CatalogMergeRequest Request { get; set; } = new();
    public string Label { get; set; } = "";
    public IReadOnlyList<MergeOption> Options { get; set; } = [];
    public IReadOnlyList<LocationUsage> Locations { get; set; } = [];
    public List<MergeCount> Counts { get; set; } = [];
    public List<MergeCollapse> Collapses { get; set; } = [];
    public List<string> RemovedPodApplications { get; set; } = [];
    public List<MergeRateConflict> Conflicts { get; set; } = [];
    public List<string> Errors { get; set; } = [];
    public string TargetName { get; set; } = "";
    public List<string> SourceNames { get; set; } = [];
    public string Proof { get; set; } = "";
    public int FrozenReferences { get; set; }
    public bool IsLocation => Request.Catalog == "Locations";
}
