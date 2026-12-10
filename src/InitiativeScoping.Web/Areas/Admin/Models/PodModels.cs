using System.ComponentModel.DataAnnotations;
using InitiativeScoping.Domain.Entities;

namespace InitiativeScoping.Web.Areas.Admin.Models;

public class CatalogEditModel
{
    public int Id { get; set; }
    [Required, StringLength(200)] public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
}

public class PlatformEditModel : CatalogEditModel
{
    [StringLength(2000)] public string? Description { get; set; }
}

public class ApplicationEditModel : CatalogEditModel
{
    public int? PlatformId { get; set; }
    public List<Platform> Platforms { get; set; } = [];
}

public class PodEditModel : CatalogEditModel
{
    [Display(Name = "Scrum master")] public int? ScrumMasterId { get; set; }
    [Display(Name = "Product manager")] public int? ProductManagerId { get; set; }
    [Display(Name = "Engineering leader")] public int? EngineeringLeaderId { get; set; }
    public Dictionary<string, int?> OriginalLeaderIds { get; set; } = [];
    public Dictionary<int, string> LeadershipLabels { get; set; } = [];
    public List<Person> ScrumMasters { get; set; } = [];
    public List<Person> ProductManagers { get; set; } = [];
    public List<Person> EngineeringLeaders { get; set; } = [];
    [Range(1, int.MaxValue)] public int BusinessUnitId { get; set; }
    [StringLength(2000)] public string? Description { get; set; }
    public int[] PersonIds { get; set; } = [];
    public Dictionary<int, decimal> MembershipPercents { get; set; } = [];
    public List<string> MembershipWarnings { get; set; } = [];
    public int[] ApplicationIds { get; set; } = [];
    public int[] PlatformIds { get; set; } = [];
    public List<Platform> Platforms { get; set; } = [];
    public List<BusinessUnit> BusinessUnits { get; set; } = [];
    public List<Person> People { get; set; } = [];
    public List<SoftwareApplication> Applications { get; set; } = [];
}
