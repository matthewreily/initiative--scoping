using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace InitiativeScoping.Infrastructure.Persistence;

public static class DbSeeder
{
    private static readonly (string Key, string Name)[] TShirtTemplates =
    [
        ("S", "Small feature - standard squad"),
        ("M", "Medium feature - standard squad"),
        ("L", "Large feature - standard squad"),
        ("XL", "Extra-large feature - standard squad")
    ];

    /// <summary>Default career ladder; the Seniority migration inserts the same rows (ids 1-5) into existing databases.</summary>
    public static readonly string[] DefaultSeniorityLevels = ["Associate", "Mid", "Senior", "Staff", "Principal"];

    /// <summary>Default resourcing classes; the ResourcingClasses migration inserts the same rows (ids 1-2) into existing databases.</summary>
    public static IEnumerable<ResourcingClass> DefaultResourcingClasses() =>
    [
        new() { Name = ResourcingClass.InternalName, IsVendor = false, DefaultCapexPercent = 70, SortOrder = 1 },
        new() { Name = ResourcingClass.VendorName, IsVendor = true, DefaultCapexPercent = 100, SortOrder = 2 }
    ];

    public static async Task SeedAsync(AppDbContext db, CancellationToken ct = default)
    {
        if (!await db.ResourcingClasses.AnyAsync(ct))
        {
            db.ResourcingClasses.AddRange(DefaultResourcingClasses());
            await db.SaveChangesAsync(ct);
        }

        if (!await db.SeniorityLevels.AnyAsync(ct))
        {
            db.SeniorityLevels.AddRange(DefaultSeniorityLevels.Select((n, i) => new SeniorityLevel { Name = n, SortOrder = i + 1 }));
            await db.SaveChangesAsync(ct);
        }

        if (await db.ResourceTypes.AnyAsync(ct))
        {
            await BackfillTemplatesAsync(db, ct);
            await SeedPodsAsync(db, ct);
            return;
        }

        var levels = await db.SeniorityLevels.OrderBy(s => s.SortOrder).ToListAsync(ct);
        var internalClass = await db.ResourcingClasses.FirstAsync(c => !c.IsVendor, ct);
        var vendorClass = await db.ResourcingClasses.FirstAsync(c => c.IsVendor, ct);
        var mid = levels.First(s => s.Name == "Mid");
        var senior = levels.First(s => s.Name == "Senior");

        db.BusinessUnits.Add(new BusinessUnit { Name = "Boarding" });

        var engineering = new Discipline { Name = "Engineering" };
        var qa = new Discipline { Name = "QA" };
        var product = new Discipline { Name = "Product" };
        var pm = new Discipline { Name = "PM" };
        var design = new Discipline { Name = "Design" };
        db.Disciplines.AddRange(engineering, qa, product, pm, design);

        var types = new[]
        {
            new ResourceType { Name = "Software Engineer", Discipline = engineering },
            new ResourceType { Name = "QA Analyst", Discipline = qa },
            new ResourceType { Name = "Product Manager", Discipline = product },
            new ResourceType { Name = "Project Manager", Discipline = pm },
            new ResourceType { Name = "UX Designer", Discipline = design }
        };
        db.ResourceTypes.AddRange(types);

        db.SizingConversions.AddRange(
            new SizingConversion { Method = SizingMethod.TShirt, Key = "S", Hours = 120 },
            new SizingConversion { Method = SizingMethod.TShirt, Key = "M", Hours = 240 },
            new SizingConversion { Method = SizingMethod.TShirt, Key = "L", Hours = 480 },
            new SizingConversion { Method = SizingMethod.TShirt, Key = "XL", Hours = 960 });

        foreach (var (key, name) in TShirtTemplates)
        {
            db.AllocationTemplates.Add(StandardSquadTemplate(key, name, types[0], types[1], types[2], types[3], types[4], mid, senior));
        }

        var card = new RateCard
        {
            Name = $"{DateTime.UtcNow.Year} Rate Card",
            EffectiveStart = new DateOnly(DateTime.UtcNow.Year, 1, 1),
            Status = RateCardStatus.Published
        };
        foreach (var t in types)
        {
            foreach (var s in levels)
            {
                card.Entries.Add(new RateCardEntry
                {
                    ResourceType = t, Seniority = s, Location = "Onshore",
                    ResourcingClass = internalClass, HourlyRate = 60 + 20 * s.SortOrder
                });
                card.Entries.Add(new RateCardEntry
                {
                    ResourceType = t, Seniority = s, Location = "Onshore",
                    ResourcingClass = vendorClass, HourlyRate = 90 + 25 * s.SortOrder
                });
            }
        }
        db.RateCards.Add(card);

        await db.SaveChangesAsync(ct);
        await SeedPodsAsync(db, ct);
    }

    private static async Task SeedPodsAsync(AppDbContext db, CancellationToken ct)
    {
        if (await db.Applications.AnyAsync(ct) || await db.Pods.AnyAsync(ct)) return;
        var bu = await db.BusinessUnits.FirstOrDefaultAsync(ct);
        var type = await db.ResourceTypes.FirstOrDefaultAsync(ct);
        var level = await db.SeniorityLevels.OrderBy(x => x.SortOrder).FirstOrDefaultAsync(ct);
        var cls = await db.ResourcingClasses.FirstOrDefaultAsync(x => !x.IsVendor, ct);
        if (bu is null || type is null || level is null || cls is null) return;
        var portal = new SoftwareApplication { Name = "Customer Portal" };
        var platform = new Platform { Name = "Integration Platform", Description = "Shared integration services" };
        portal.Platform = platform;
        var engineer = new Person { DisplayName = "Sample Pod Engineer", BusinessUnitId = bu.Id, ResourceTypeId = type.Id, SeniorityId = level.Id, Location = "Onshore", ResourcingClassId = cls.Id };
        var analyst = new Person { DisplayName = "Sample Platform Engineer", BusinessUnitId = bu.Id, ResourceTypeId = type.Id, SeniorityId = level.Id, Location = "Onshore", ResourcingClassId = cls.Id };
        db.Pods.AddRange(
            new Pod { Name = "Portal Pod", BusinessUnitId = bu.Id, Description = "Sample customer portal delivery pod", Members = [new PodMember { Person = engineer }], Platforms = [new PodPlatform { Platform = platform }], Applications = [new PodApplication { SoftwareApplication = portal }] },
            new Pod { Name = "Platform Pod", BusinessUnitId = bu.Id, Description = "Sample integration platform delivery pod", Members = [new PodMember { Person = analyst }, new PodMember { Person = engineer }], Platforms = [new PodPlatform { Platform = platform }] });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Databases seeded before S/XL templates existed only have M/L. Add the missing seeded sizes
    /// when the seeded resource types are still present, so every seeded conversion is selectable.
    /// </summary>
    private static async Task BackfillTemplatesAsync(AppDbContext db, CancellationToken ct)
    {
        var existing = await db.AllocationTemplates
            .Where(t => t.Method == SizingMethod.TShirt)
            .Select(t => t.SizeKey)
            .ToListAsync(ct);
        var missing = TShirtTemplates.Where(t => !existing.Contains(t.Key, StringComparer.Ordinal)).ToArray();
        if (missing.Length == 0)
        {
            return;
        }

        var types = await db.ResourceTypes.ToDictionaryAsync(t => t.Name, StringComparer.OrdinalIgnoreCase, ct);
        if (!types.TryGetValue("Software Engineer", out var eng) || !types.TryGetValue("QA Analyst", out var qa)
            || !types.TryGetValue("Product Manager", out var product) || !types.TryGetValue("Project Manager", out var pm)
            || !types.TryGetValue("UX Designer", out var ux))
        {
            return;
        }

        var levels = await db.SeniorityLevels.ToDictionaryAsync(s => s.Name, StringComparer.OrdinalIgnoreCase, ct);
        if (!levels.TryGetValue("Mid", out var mid) || !levels.TryGetValue("Senior", out var senior))
        {
            return;
        }

        foreach (var (key, name) in missing)
        {
            if (!await db.SizingConversions.AnyAsync(c => c.Method == SizingMethod.TShirt && c.Key == key, ct))
            {
                continue;
            }

            db.AllocationTemplates.Add(StandardSquadTemplate(key, name, eng, qa, product, pm, ux, mid, senior));
        }

        await db.SaveChangesAsync(ct);
    }

    private static AllocationTemplate StandardSquadTemplate(
        string key, string name, ResourceType eng, ResourceType qa, ResourceType product, ResourceType pm, ResourceType ux,
        SeniorityLevel mid, SeniorityLevel senior) => new()
    {
        Method = SizingMethod.TShirt, SizeKey = key, Name = name,
        Lines =
        [
            new AllocationTemplateLine { PhaseName = "Discovery", ResourceType = product, Seniority = senior, Percent = 10 },
            new AllocationTemplateLine { PhaseName = "Discovery", ResourceType = ux, Seniority = mid, Percent = 10 },
            new AllocationTemplateLine { PhaseName = "Build", ResourceType = eng, Seniority = senior, Percent = 45 },
            new AllocationTemplateLine { PhaseName = "Build", ResourceType = qa, Seniority = mid, Percent = 15 },
            new AllocationTemplateLine { PhaseName = "Build", ResourceType = pm, Seniority = mid, Percent = 10 },
            new AllocationTemplateLine { PhaseName = "Launch", ResourceType = eng, Seniority = senior, Percent = 10 }
        ]
    };
}
