namespace InitiativeScoping.Domain.Entities;

public class SoftwareApplication
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public bool IsActive { get; set; } = true;
    public int? PlatformId { get; set; }
    public Platform? Platform { get; set; }
}

public class Platform
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Description { get; set; }
    public List<SoftwareApplication> Applications { get; set; } = [];
}

public class Pod
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public int BusinessUnitId { get; set; }
    public BusinessUnit? BusinessUnit { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Description { get; set; }
    public List<PodMember> Members { get; set; } = [];
    public int? ScrumMasterId { get; set; }
    public Person? ScrumMaster { get; set; }
    public int? ProductManagerId { get; set; }
    public Person? ProductManager { get; set; }
    public int? EngineeringLeaderId { get; set; }
    public Person? EngineeringLeader { get; set; }
    public List<PodApplication> Applications { get; set; } = [];
    public List<PodPlatform> Platforms { get; set; } = [];
}

public class PodMember
{
    public decimal MembershipPercent { get; set; } = 100;
    public int PodId { get; set; }
    public Pod? Pod { get; set; }
    public int PersonId { get; set; }
    public Person? Person { get; set; }
}

public class PodApplication
{
    public int PodId { get; set; }
    public Pod? Pod { get; set; }
    public int ApplicationId { get; set; }
    public SoftwareApplication? SoftwareApplication { get; set; }
}

public class InitiativeApplication
{
    public int InitiativeId { get; set; }
    public Initiative? Initiative { get; set; }
    public int ApplicationId { get; set; }
    public SoftwareApplication? SoftwareApplication { get; set; }
}

public class PodPlatform
{
    public int PodId { get; set; }
    public Pod? Pod { get; set; }
    public int PlatformId { get; set; }
    public Platform? Platform { get; set; }
}

public class InitiativePlatform
{
    public int InitiativeId { get; set; }
    public Initiative? Initiative { get; set; }
    public int PlatformId { get; set; }
    public Platform? Platform { get; set; }
}
