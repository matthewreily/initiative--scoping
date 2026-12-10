using InitiativeScoping.Domain.Entities;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace InitiativeScoping.Infrastructure.Persistence;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options), IDataProtectionKeyContext
{
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();
    public DbSet<BusinessUnit> BusinessUnits => Set<BusinessUnit>();
    public DbSet<SoftwareApplication> Applications => Set<SoftwareApplication>();
    public DbSet<Platform> Platforms => Set<Platform>();
    public DbSet<PodPlatform> PodPlatforms => Set<PodPlatform>();
    public DbSet<InitiativePlatform> InitiativePlatforms => Set<InitiativePlatform>();
    public DbSet<Pod> Pods => Set<Pod>();
    public DbSet<PodMember> PodMembers => Set<PodMember>();
    public DbSet<PodApplication> PodApplications => Set<PodApplication>();
    public DbSet<InitiativeApplication> InitiativeApplications => Set<InitiativeApplication>();
    public DbSet<Discipline> Disciplines => Set<Discipline>();
    public DbSet<Vendor> Vendors => Set<Vendor>();
    public DbSet<SeniorityLevel> SeniorityLevels => Set<SeniorityLevel>();
    public DbSet<ResourcingClass> ResourcingClasses => Set<ResourcingClass>();
    public DbSet<ResourceType> ResourceTypes => Set<ResourceType>();
    public DbSet<RateCard> RateCards => Set<RateCard>();
    public DbSet<RateCardEntry> RateCardEntries => Set<RateCardEntry>();
    public DbSet<SizingConversion> SizingConversions => Set<SizingConversion>();
    public DbSet<WorkCalendarSettings> WorkCalendarSettings => Set<WorkCalendarSettings>();
    public DbSet<Holiday> Holidays => Set<Holiday>();
    public DbSet<CostCatalogItem> CostCatalogItems => Set<CostCatalogItem>();
    public DbSet<AllocationTemplate> AllocationTemplates => Set<AllocationTemplate>();
    public DbSet<AllocationTemplateLine> AllocationTemplateLines => Set<AllocationTemplateLine>();
    public DbSet<Initiative> Initiatives => Set<Initiative>();
    public DbSet<InitiativeMember> InitiativeMembers => Set<InitiativeMember>();
    public DbSet<InitiativeBusinessUnit> InitiativeBusinessUnits => Set<InitiativeBusinessUnit>();
    public DbSet<Phase> Phases => Set<Phase>();
    public DbSet<PhaseDateHistory> PhaseDateHistories => Set<PhaseDateHistory>();
    public DbSet<InitiativeAllocation> InitiativeAllocations => Set<InitiativeAllocation>();
    public DbSet<InitiativeAllocationPerson> InitiativeAllocationPeople => Set<InitiativeAllocationPerson>();
    public DbSet<InitiativeNonLaborCost> InitiativeNonLaborCosts => Set<InitiativeNonLaborCost>();
    public DbSet<ForecastBaseline> ForecastBaselines => Set<ForecastBaseline>();
    public DbSet<ForecastBaselineLine> ForecastBaselineLines => Set<ForecastBaselineLine>();
    public DbSet<ForecastBaselineNonLaborLine> ForecastBaselineNonLaborLines => Set<ForecastBaselineNonLaborLine>();
    public DbSet<RebaselineRequest> RebaselineRequests => Set<RebaselineRequest>();
    public DbSet<ChangeRequest> ChangeRequests => Set<ChangeRequest>();
    public DbSet<ActivationRequest> ActivationRequests => Set<ActivationRequest>();
    public DbSet<InitiativeNote> InitiativeNotes => Set<InitiativeNote>();
    public DbSet<Person> People => Set<Person>();
    public DbSet<InitiativeSourceMapping> InitiativeSourceMappings => Set<InitiativeSourceMapping>();
    public DbSet<ActualsImport> ActualsImports => Set<ActualsImport>();
    public DbSet<ActualEntry> ActualEntries => Set<ActualEntry>();
    public DbSet<ActualAdjustment> ActualAdjustments => Set<ActualAdjustment>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<UserAccount> UserAccounts => Set<UserAccount>();

    private const string CaseInsensitive = "case_insensitive";

    protected override void OnModelCreating(ModelBuilder b)
    {
        // Business keys compare case-insensitively on every provider (SQL Server's default);
        // PostgreSQL needs an explicit non-deterministic ICU collation, SQLite has NOCASE.
        var ciCollation = Database.IsSqlite() ? "NOCASE" : CaseInsensitive;
        if (Database.IsNpgsql())
        {
            b.HasCollation(CaseInsensitive, locale: "und-u-ks-level2", provider: "icu", deterministic: false);
        }

        b.Entity<BusinessUnit>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200).UseCollation(ciCollation);
            e.HasIndex(x => x.Name).IsUnique();
        });

        b.Entity<SoftwareApplication>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200).UseCollation(ciCollation);
            e.HasIndex(x => x.Name).IsUnique();
            e.HasOne(x => x.Platform).WithMany(x => x.Applications).HasForeignKey(x => x.PlatformId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<Platform>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200).UseCollation(ciCollation);
            e.Property(x => x.Description).HasMaxLength(2000);
            e.HasIndex(x => x.Name).IsUnique();
        });
        b.Entity<PodPlatform>().HasKey(x => new { x.PodId, x.PlatformId });
        b.Entity<PodPlatform>().HasOne(x => x.Platform).WithMany().HasForeignKey(x => x.PlatformId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<InitiativePlatform>().HasKey(x => new { x.InitiativeId, x.PlatformId });
        b.Entity<InitiativePlatform>().HasOne(x => x.Platform).WithMany().HasForeignKey(x => x.PlatformId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Pod>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200).UseCollation(ciCollation);
            e.Property(x => x.Description).HasMaxLength(2000);
            e.HasIndex(x => x.Name).IsUnique();
            e.HasOne(x => x.BusinessUnit).WithMany().HasForeignKey(x => x.BusinessUnitId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<PodMember>().HasKey(x => new { x.PodId, x.PersonId });
        b.Entity<Pod>().HasOne(x => x.ScrumMaster).WithMany().HasForeignKey(x => x.ScrumMasterId).OnDelete(DeleteBehavior.SetNull);
        b.Entity<Pod>().HasOne(x => x.ProductManager).WithMany().HasForeignKey(x => x.ProductManagerId).OnDelete(DeleteBehavior.SetNull);
        b.Entity<Pod>().HasOne(x => x.EngineeringLeader).WithMany().HasForeignKey(x => x.EngineeringLeaderId).OnDelete(DeleteBehavior.SetNull);
        b.Entity<PodMember>().Property(x => x.MembershipPercent).HasDefaultValue(100m);
        b.Entity<PodMember>().ToTable(t => t.HasCheckConstraint("CK_PodMembers_MembershipPercent", "CAST(\"MembershipPercent\" AS numeric) >= 1 AND CAST(\"MembershipPercent\" AS numeric) <= 100"));
        b.Entity<PodMember>().HasOne(x => x.Person).WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<PodApplication>().HasKey(x => new { x.PodId, x.ApplicationId });
        b.Entity<PodApplication>().HasOne(x => x.SoftwareApplication).WithMany().HasForeignKey(x => x.ApplicationId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<InitiativeApplication>().HasKey(x => new { x.InitiativeId, x.ApplicationId });
        b.Entity<InitiativeApplication>().HasOne(x => x.SoftwareApplication).WithMany().HasForeignKey(x => x.ApplicationId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<InitiativeAllocation>().HasOne(x => x.Pod).WithMany().HasForeignKey(x => x.PodId).OnDelete(DeleteBehavior.Restrict);

        b.Entity<Discipline>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(Discipline.MaxNameLength).UseCollation(ciCollation);
            e.HasIndex(x => x.Name).IsUnique();
        });

        b.Entity<UserAccount>(e =>
        {
            e.Property(x => x.ObjectId).HasMaxLength(64);
            e.HasIndex(x => x.ObjectId).IsUnique();
            e.Property(x => x.Email).HasMaxLength(320).UseCollation(ciCollation);
            e.HasIndex(x => x.Email).IsUnique();
            e.Property(x => x.DisplayName).HasMaxLength(200);
            e.Property(x => x.DecidedBy).HasMaxLength(64);
            e.Property(x => x.Note).HasMaxLength(1000);
            e.HasIndex(x => x.Status);
        });

        b.Entity<Vendor>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200).UseCollation(ciCollation);
            e.HasIndex(x => x.Name).IsUnique();
        });

        b.Entity<SeniorityLevel>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100).UseCollation(ciCollation);
            e.HasIndex(x => x.Name).IsUnique();
        });

        b.Entity<ResourcingClass>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(ResourcingClass.MaxNameLength).UseCollation(ciCollation);
            e.Property(x => x.DefaultCapexPercent).HasPrecision(5, 2);
            e.HasIndex(x => x.Name).IsUnique();
        });

        b.Entity<ResourceType>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(ResourceType.MaxNameLength).UseCollation(ciCollation);
            e.HasIndex(x => x.Name).IsUnique();
            e.HasOne(x => x.Discipline).WithMany().OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<RateCard>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.HasIndex(x => new { x.Status, x.EffectiveStart });
            e.HasMany(x => x.Entries).WithOne(x => x.RateCard).HasForeignKey(x => x.RateCardId);
        });

        b.Entity<RateCardEntry>(e =>
        {
            e.Property(x => x.Location).HasMaxLength(100).UseCollation(ciCollation);
            e.Property(x => x.HourlyRate).HasPrecision(18, 2);
            e.HasIndex(x => new { x.RateCardId, x.ResourceTypeId, x.SeniorityId, x.Location, x.ResourcingClassId, x.VendorId })
                .IsUnique();
            e.HasOne(x => x.ResourceType).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Seniority).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.ResourcingClass).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Vendor).WithMany().OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<SizingConversion>(e =>
        {
            e.Property(x => x.Key).HasMaxLength(50);
            e.Property(x => x.Hours).HasPrecision(18, 2);
            e.HasIndex(x => new { x.Method, x.Key }).IsUnique();
        });

        b.Entity<WorkCalendarSettings>(e =>
        {
            e.Property(x => x.HoursPerDay).HasPrecision(4, 2);
        });

        b.Entity<CostCatalogItem>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200).UseCollation(ciCollation);
            e.Property(x => x.Vendor).HasMaxLength(200);
            e.Property(x => x.UnitCost).HasPrecision(18, 2);
            e.Property(x => x.CapexPercent).HasPrecision(5, 2);
            e.HasIndex(x => new { x.Category, x.Name }).IsUnique();
        });

        b.Entity<Holiday>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.HasIndex(x => x.Date).IsUnique();
        });

        b.Entity<AllocationTemplate>(e =>
        {
            e.Property(x => x.SizeKey).HasMaxLength(50);
            e.Property(x => x.Name).HasMaxLength(200);
            e.HasIndex(x => new { x.Method, x.SizeKey }).IsUnique();
            e.HasMany(x => x.Lines).WithOne(x => x.AllocationTemplate).HasForeignKey(x => x.AllocationTemplateId);
        });

        b.Entity<AllocationTemplateLine>(e =>
        {
            e.Property(x => x.PhaseName).HasMaxLength(200);
            e.Property(x => x.Percent).HasPrecision(5, 2);
            e.HasOne(x => x.ResourceType).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Seniority).WithMany().OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Initiative>(e =>
        {
            e.Ignore(x => x.PendingChangeRequests);
            e.Property(x => x.Name).HasMaxLength(300);
            e.Property(x => x.SizeKey).HasMaxLength(50);
            e.Property(x => x.CreatedBy).HasMaxLength(200);
            e.Property(x => x.VarianceThresholdPct).HasPrecision(5, 2);
            e.Property(x => x.ContingencyPct).HasPrecision(5, 2);
            e.Property(x => x.ApprovedBudget).HasPrecision(18, 2);
            e.Property(x => x.BudgetFiscalYear).HasMaxLength(50);
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.ScenarioOfId);
            e.HasOne(x => x.BusinessUnit).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.ScenarioOf).WithMany(x => x.Scenarios).HasForeignKey(x => x.ScenarioOfId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.ParticipatingBusinessUnits).WithOne(x => x.Initiative).HasForeignKey(x => x.InitiativeId);
            e.HasMany(x => x.Phases).WithOne(x => x.Initiative).HasForeignKey(x => x.InitiativeId);
            e.HasMany(x => x.Allocations).WithOne(x => x.Initiative).HasForeignKey(x => x.InitiativeId);
            e.HasMany(x => x.NonLaborCosts).WithOne(x => x.Initiative).HasForeignKey(x => x.InitiativeId);
            e.HasMany(x => x.Members).WithOne(x => x.Initiative).HasForeignKey(x => x.InitiativeId);
            e.HasMany(x => x.Baselines).WithOne(x => x.Initiative).HasForeignKey(x => x.InitiativeId);
        });

        b.Entity<InitiativeMember>(e =>
        {
            e.HasKey(x => new { x.InitiativeId, x.UserId });
            e.Property(x => x.UserId).HasMaxLength(200);
        });

        b.Entity<InitiativeBusinessUnit>(e =>
        {
            e.HasKey(x => new { x.InitiativeId, x.BusinessUnitId });
            e.HasOne(x => x.BusinessUnit).WithMany().OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Phase>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.HasMany(x => x.DateHistory).WithOne(x => x.Phase).HasForeignKey(x => x.PhaseId);
        });

        b.Entity<PhaseDateHistory>(e => e.Property(x => x.ChangedBy).HasMaxLength(200));

        b.Entity<InitiativeAllocation>(e =>
        {
            e.Property(x => x.Location).HasMaxLength(100);
            e.Property(x => x.EstimatedHours).HasPrecision(18, 2);
            e.Property(x => x.AllocationPercent).HasPrecision(6, 2);
            e.Property(x => x.PodWrittenAllocationPercent).HasPrecision(6, 2);
            e.Property(x => x.PodWrittenEstimatedHours).HasPrecision(18, 2);
            e.Property(x => x.CapexPercent).HasPrecision(5, 2);
            e.HasOne(x => x.Phase).WithMany().HasForeignKey(x => x.PhaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.ResourceType).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Seniority).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.BusinessUnit).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.ResourcingClass).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Vendor).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.Ignore(x => x.IsVendor);
            e.Ignore(x => x.PersonIds);
            e.Ignore(x => x.NamedPeople);
            e.Ignore(x => x.HasNamedPeople);
            e.Ignore(x => x.UnassignedSeats);
            e.Ignore(x => x.PersonNames);
            e.HasMany(x => x.People).WithOne(x => x.Allocation).HasForeignKey(x => x.AllocationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<InitiativeAllocationPerson>(e =>
        {
            e.HasOne(x => x.Person).WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.AllocationId, x.PersonId }).IsUnique();
            e.HasIndex(x => x.PersonId);
        });

        b.Entity<InitiativeNonLaborCost>(e =>
        {
            e.Property(x => x.Description).HasMaxLength(300);
            e.Property(x => x.UnitCost).HasPrecision(18, 2);
            e.Property(x => x.CapexPercent).HasPrecision(5, 2);
            e.Property(x => x.ContractReference).HasMaxLength(200);
            e.Property(x => x.CostCenter).HasMaxLength(100);
            e.HasOne(x => x.Phase).WithMany().HasForeignKey(x => x.PhaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.CostCatalogItem).WithMany().HasForeignKey(x => x.CostCatalogItemId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<ForecastBaseline>(e =>
        {
            e.Property(x => x.SnapshotBy).HasMaxLength(200);
            e.Property(x => x.TotalHours).HasPrecision(18, 2);
            e.Property(x => x.TotalCost).HasPrecision(18, 2);
            e.Property(x => x.ContingencyPct).HasPrecision(5, 2);
            e.Property(x => x.ContingencyCost).HasPrecision(18, 2);
            e.HasIndex(x => new { x.InitiativeId, x.Version }).IsUnique();
            e.HasIndex(x => new { x.InitiativeId, x.IsCurrent });
            e.HasMany(x => x.Lines).WithOne(x => x.ForecastBaseline).HasForeignKey(x => x.ForecastBaselineId);
            e.HasMany(x => x.NonLaborLines).WithOne(x => x.ForecastBaseline).HasForeignKey(x => x.ForecastBaselineId);
        });

        b.Entity<ForecastBaselineNonLaborLine>(e =>
        {
            e.Property(x => x.Description).HasMaxLength(300);
            e.Property(x => x.PhaseName).HasMaxLength(200);
            e.Property(x => x.UnitCost).HasPrecision(18, 2);
            e.Property(x => x.CapexPercent).HasPrecision(5, 2);
            e.Property(x => x.Cost).HasPrecision(18, 2);
        });

        b.Entity<ChangeRequest>(e =>
        {
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.Description).HasMaxLength(4000);
            e.Property(x => x.Reason).HasMaxLength(2000);
            e.Property(x => x.RequestedBy).HasMaxLength(200);
            e.Property(x => x.DecidedBy).HasMaxLength(200);
            e.Property(x => x.DecisionNote).HasMaxLength(1000);
            e.Property(x => x.EstimatedCostImpact).HasPrecision(18, 2);
            e.Property(x => x.EstimatedHoursImpact).HasPrecision(18, 2);
            e.Property(x => x.ForecastHoursBefore).HasPrecision(18, 2);
            e.Property(x => x.ForecastCostBefore).HasPrecision(18, 2);
            e.Property(x => x.ForecastHoursAfter).HasPrecision(18, 2);
            e.Property(x => x.ForecastCostAfter).HasPrecision(18, 2);
            e.HasIndex(x => new { x.InitiativeId, x.Number }).IsUnique();
            e.HasIndex(x => new { x.InitiativeId, x.Status });
            e.HasOne(x => x.Initiative)
                .WithMany(i => i.ChangeRequests)
                .HasForeignKey(x => x.InitiativeId);
            e.HasOne(x => x.RebaselineRequest)
                .WithMany()
                .HasForeignKey(x => x.RebaselineRequestId)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.ResultingBaseline)
                .WithMany()
                .HasForeignKey(x => x.ResultingBaselineId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<RebaselineRequest>(e =>
        {
            e.Property(x => x.Reason).HasMaxLength(1000);
            e.Property(x => x.RequestedBy).HasMaxLength(200);
            e.Property(x => x.DecidedBy).HasMaxLength(200);
            e.Property(x => x.DecisionNote).HasMaxLength(1000);
            e.HasIndex(x => new { x.InitiativeId, x.Status });
            e.HasOne(x => x.Initiative).WithMany(i => i.RebaselineRequests).HasForeignKey(x => x.InitiativeId);
            e.HasOne(x => x.ResultingBaseline).WithMany().HasForeignKey(x => x.ResultingBaselineId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ActivationRequest>(e =>
        {
            e.Property(x => x.Reason).HasMaxLength(1000);
            e.Property(x => x.RequestedBy).HasMaxLength(200);
            e.Property(x => x.DecidedBy).HasMaxLength(200);
            e.Property(x => x.DecisionNote).HasMaxLength(1000);
            e.HasIndex(x => new { x.InitiativeId, x.Status });
            e.HasOne(x => x.Initiative).WithMany(i => i.ActivationRequests).HasForeignKey(x => x.InitiativeId);
        });

        b.Entity<InitiativeNote>(e =>
        {
            e.Property(x => x.Body).HasMaxLength(4000);
            e.Property(x => x.CreatedBy).HasMaxLength(200);
            e.HasIndex(x => new { x.InitiativeId, x.CreatedAt });
            e.HasOne(x => x.Initiative).WithMany(i => i.Notes).HasForeignKey(x => x.InitiativeId);
            e.HasOne(x => x.ForecastBaseline).WithMany().HasForeignKey(x => x.ForecastBaselineId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ForecastBaselineLine>(e =>
        {
            e.Property(x => x.Location).HasMaxLength(100);
            e.Property(x => x.CapexPercent).HasPrecision(5, 2);
            e.Property(x => x.PhaseName).HasMaxLength(200);
            e.Property(x => x.BusinessUnitName).HasMaxLength(200);
            e.Property(x => x.ResourceTypeName).HasMaxLength(200);
            e.Property(x => x.SeniorityName).HasMaxLength(200);
            e.Property(x => x.ResourcingClassName).HasMaxLength(200);
            e.Property(x => x.VendorName).HasMaxLength(200);
            e.Property(x => x.PersonName).HasMaxLength(200);
            e.Property(x => x.Hours).HasPrecision(18, 2);
            e.Property(x => x.HourlyRate).HasPrecision(18, 2);
            e.Property(x => x.Cost).HasPrecision(18, 2);
        });

        b.Entity<Person>(e =>
        {
            e.Property(x => x.DisplayName).HasMaxLength(200);
            e.Property(x => x.ExternalIds).HasMaxLength(1000);
            e.Property(x => x.Location).HasMaxLength(100);
            e.HasOne(x => x.ResourceType).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Seniority).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.BusinessUnit).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.ResourcingClass).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Vendor).WithMany().OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<InitiativeSourceMapping>(e =>
        {
            e.Property(x => x.Source).HasMaxLength(50);
            e.Property(x => x.ExternalProjectId).HasMaxLength(200);
            e.HasIndex(x => new { x.Source, x.ExternalProjectId }).IsUnique();
            e.HasOne(x => x.Initiative).WithMany(i => i.SourceMappings).HasForeignKey(x => x.InitiativeId);
        });

        b.Entity<ActualsImport>(e =>
        {
            e.Property(x => x.Source).HasMaxLength(50);
            e.Property(x => x.Status).HasMaxLength(50);
            e.Property(x => x.StartedBy).HasMaxLength(200);
            e.Property(x => x.FileName).HasMaxLength(260);
            e.HasMany(x => x.Entries).WithOne(x => x.ActualsImport).HasForeignKey(x => x.ActualsImportId);
        });

        b.Entity<ActualEntry>(e =>
        {
            e.Property(x => x.SourceReference).HasMaxLength(200).UseCollation(ciCollation);
            e.Property(x => x.ExternalProjectId).HasMaxLength(200);
            e.Property(x => x.ExternalPersonId).HasMaxLength(200);
            e.Property(x => x.Hours).HasPrecision(18, 2);
            e.Property(x => x.SourcedCost).HasPrecision(18, 2);
            e.Property(x => x.CalculatedCost).HasPrecision(18, 2);
            e.HasIndex(x => x.SourceReference);
            e.HasIndex(x => new { x.InitiativeId, x.IsUnmapped, x.WorkDate });
            e.HasIndex(x => x.IsUnmapped);
            e.HasOne(x => x.Initiative).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Person).WithMany().OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ActualAdjustment>(e =>
        {
            e.Property(x => x.Hours).HasPrecision(18, 2);
            e.Property(x => x.Cost).HasPrecision(18, 2);
            e.Property(x => x.Reason).HasMaxLength(1000);
            e.Property(x => x.CreatedBy).HasMaxLength(200);
        });

        b.Entity<AuditEvent>(e =>
        {
            e.Property(x => x.Entity).HasMaxLength(100);
            e.Property(x => x.EntityId).HasMaxLength(100);
            e.Property(x => x.Action).HasMaxLength(50);
            e.Property(x => x.UserId).HasMaxLength(200);
            e.HasIndex(x => new { x.Entity, x.EntityId });
            e.HasIndex(x => x.At);
            e.HasIndex(x => x.Action);
        });
    }
}
