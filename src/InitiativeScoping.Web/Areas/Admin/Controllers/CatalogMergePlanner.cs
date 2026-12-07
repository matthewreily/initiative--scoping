using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Infrastructure.Persistence;
using InitiativeScoping.Web.Areas.Admin.Models;
using Microsoft.EntityFrameworkCore;

namespace InitiativeScoping.Web.Areas.Admin.Controllers;

public sealed class CatalogMergePlanner(AppDbContext db)
{
    public static readonly IReadOnlyDictionary<string, (Type Type, string Property, string Label)> Catalogs =
        new Dictionary<string, (Type, string, string)>
        {
            ["Seniorities"] = (typeof(SeniorityLevel), "SeniorityId", "Seniority levels"),
            ["ResourceTypes"] = (typeof(ResourceType), "ResourceTypeId", "Resource types"),
            ["ResourcingClasses"] = (typeof(ResourcingClass), "ResourcingClassId", "Resourcing classes"),
            ["BusinessUnits"] = (typeof(BusinessUnit), "BusinessUnitId", "Business units"),
            ["Vendors"] = (typeof(Vendor), "VendorId", "Vendors"),
            ["Disciplines"] = (typeof(Discipline), "DisciplineId", "Disciplines"),
            ["Platforms"] = (typeof(Platform), "PlatformId", "Platforms"),
            ["Applications"] = (typeof(SoftwareApplication), "ApplicationId", "Applications"),
            ["Locations"] = (typeof(string), "Location", "Locations")
        };

    public static bool Known(string? catalog) => catalog is not null && Catalogs.ContainsKey(catalog);
    private static string LocationKey(string value) => Convert.ToBase64String(
        CultureInfo.InvariantCulture.CompareInfo.GetSortKey(value, CompareOptions.IgnoreCase).KeyData);
    private static string Normalize(string value) => LocationKey(value.Trim());
    private static object? Read(object row, string property) => row.GetType().GetProperty(property)?.GetValue(row);
    private static int Id(object row) => (int)Read(row, "Id")!;
    private static string Name(object row) => (string)Read(row, "Name")!;
    private static bool Active(object row) => (bool)Read(row, "IsActive")!;
    private static bool Protected(object row) => row is ResourcingClass { Id: ResourcingClass.InternalId or ResourcingClass.VendorId };
    private static string Area(object row) => row switch
    {
        RateCardEntry => "Rate-card entries",
        Person => "People",
        InitiativeAllocation => "Allocations",
        AllocationTemplateLine => "Allocation template lines",
        Initiative => "Initiative sponsoring business units",
        InitiativeBusinessUnit => "Initiative participating business units",
        Pod => "Pods",
        ResourceType => "Resource type disciplines",
        CostCatalogItem => "Cost catalog vendor labels",
        SoftwareApplication => "Application parent platforms",
        PodPlatform => "Pod-platform links",
        PodApplication => "Pod-application links",
        InitiativePlatform => "Initiative-platform tags",
        InitiativeApplication => "Initiative-application tags",
        _ => row.GetType().Name
    };

    public async Task<List<LocationUsage>> LocationsAsync(CancellationToken ct)
    {
        var values = new List<(string Value, int Area)>();
        values.AddRange((await db.RateCardEntries.Select(x => x.Location).ToListAsync(ct)).Select(x => (x, 0)));
        values.AddRange((await db.People.Select(x => x.Location).ToListAsync(ct)).Select(x => (x, 1)));
        values.AddRange((await db.InitiativeAllocations.Select(x => x.Location).ToListAsync(ct)).Select(x => (x, 2)));
        values.AddRange((await db.ForecastBaselineLines.Select(x => x.Location).ToListAsync(ct)).Select(x => (x, 3)));
        return values.GroupBy(x => Normalize(x.Value)).Select(g => new LocationUsage(
            g.Select(x => x.Value.Trim()).Order(StringComparer.Ordinal).First(),
            g.Count(x => x.Area == 0), g.Count(x => x.Area == 1), g.Count(x => x.Area == 2), g.Count(x => x.Area == 3)))
            .OrderBy(x => x.Value, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private async Task<List<object>> LookupAsync(Type type, CancellationToken ct)
    {
        if (type == typeof(SeniorityLevel)) return [.. await db.SeniorityLevels.ToListAsync(ct)];
        if (type == typeof(ResourceType)) return [.. await db.ResourceTypes.ToListAsync(ct)];
        if (type == typeof(ResourcingClass)) return [.. await db.ResourcingClasses.ToListAsync(ct)];
        if (type == typeof(BusinessUnit)) return [.. await db.BusinessUnits.ToListAsync(ct)];
        if (type == typeof(Vendor)) return [.. await db.Vendors.ToListAsync(ct)];
        if (type == typeof(Discipline)) return [.. await db.Disciplines.ToListAsync(ct)];
        if (type == typeof(Platform)) return [.. await db.Platforms.ToListAsync(ct)];
        if (type == typeof(SoftwareApplication)) return [.. await db.Applications.ToListAsync(ct)];
        return [];
    }

    public async Task<CatalogMergeModel> SelectionAsync(CatalogMergeRequest request, CancellationToken ct)
    {
        var definition = Catalogs[request.Catalog];
        return new CatalogMergeModel
        {
            Request = request, Label = definition.Label,
            Options = (await LookupAsync(definition.Type, ct)).OrderBy(Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => new MergeOption(Id(x), Name(x), Active(x), Protected(x), (x as ResourcingClass)?.IsVendor)).ToList(),
            Locations = request.Catalog == "Locations" ? await LocationsAsync(ct) : []
        };
    }

    public async Task<CatalogMergePlan> BuildAsync(CatalogMergeRequest request, CancellationToken ct)
    {
        request.SourceIds = (request.SourceIds ?? []).Distinct().Order().ToArray();
        request.SourceLocations = (request.SourceLocations ?? []).Select(x => x?.Trim() ?? "")
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        request.TargetLocation = request.TargetLocation?.Trim() ?? "";
        var model = await SelectionAsync(request, ct);
        var plan = new CatalogMergePlan(db, model);
        var definition = Catalogs[request.Catalog];
        var sources = new HashSet<int>(request.SourceIds);
        var locations = request.SourceLocations.Select(Normalize).ToHashSet();
        if (model.IsLocation)
        {
            if (locations.Count == 0 || locations.Count > 1000) model.Errors.Add("Choose at least one source location (at most 1000).");
            if (request.TargetLocation.Length is 0 or > 100) model.Errors.Add("Enter a target location of 1–100 characters.");
            if (locations.Contains(Normalize(request.TargetLocation))) model.Errors.Add("The target cannot also be a source.");
            if (request.SourceLocations.Any(x => !model.Locations.Any(v => v.Live > 0 && Normalize(v.Value) == Normalize(x))))
                model.Errors.Add("A source location no longer has live usage. Choose current values.");
            model.TargetName = request.TargetLocation;
            model.SourceNames = request.SourceLocations.ToList();
        }
        else
        {
            if (sources.Count == 0 || sources.Count > 1000) model.Errors.Add("Choose at least one source value (at most 1000).");
            var target = model.Options.SingleOrDefault(x => x.Id == request.TargetId);
            if (target is null || !target.IsActive) model.Errors.Add("Choose an active target from this catalog.");
            if (sources.Contains(request.TargetId)) model.Errors.Add("The target cannot also be a source.");
            if (sources.Any(id => !model.Options.Any(x => x.Id == id))) model.Errors.Add("Every source must exist in this catalog.");
            if (model.Options.Any(x => sources.Contains(x.Id) && x.Protected))
                model.Errors.Add("The seeded Internal and Vendor classes are required by imports and defaults and cannot be merge sources.");
            if (target is not null && model.Options.Any(x => sources.Contains(x.Id) && x.IsVendor != target.IsVendor))
                model.Errors.Add("Vendor-backed and non-vendor resourcing classes cannot be merged.");
            model.TargetName = target?.Name ?? "";
            model.SourceNames = model.Options.Where(x => sources.Contains(x.Id)).Select(x => x.Name).ToList();
        }
        if (model.Errors.Count > 0) return plan;

        // Frozen baseline lines and request payloads deliberately never enter the writable graph.
        List<object> rows =
        [
            .. await db.RateCardEntries.ToListAsync(ct), .. await db.People.ToListAsync(ct),
            .. await db.InitiativeAllocations.ToListAsync(ct), .. await db.AllocationTemplateLines.ToListAsync(ct),
            .. await db.Initiatives.ToListAsync(ct), .. await db.InitiativeBusinessUnits.ToListAsync(ct),
            .. await db.Pods.ToListAsync(ct), .. await db.PodPlatforms.ToListAsync(ct),
            .. await db.PodApplications.ToListAsync(ct), .. await db.InitiativePlatforms.ToListAsync(ct),
            .. await db.InitiativeApplications.ToListAsync(ct), .. await db.Applications.ToListAsync(ct),
            .. await db.ResourceTypes.ToListAsync(ct), .. await db.CostCatalogItems.ToListAsync(ct)
        ];
        plan.Rows.AddRange(rows);
        var lookupRows = await LookupAsync(definition.Type, ct);
        plan.Sources.AddRange(lookupRows.Where(x => sources.Contains(Id(x))));
        foreach (var row in rows)
        {
            if (request.Catalog == "Vendors" && row is CostCatalogItem { Vendor: not null } item &&
                model.SourceNames.Any(name => Normalize(name) == Normalize(item.Vendor)))
                plan.Change(item, nameof(CostCatalogItem.Vendor), model.TargetName);
            var entityType = db.Model.FindEntityType(row.GetType())!;
            var reference = model.IsLocation
                ? entityType.FindProperty("Location")?.Name
                : entityType.GetForeignKeys().Where(f => f.PrincipalEntityType.ClrType == definition.Type)
                    .SelectMany(f => f.Properties).Select(p => p.Name).SingleOrDefault();
            if (reference is null) continue;
            var value = Read(row, reference);
            if (model.IsLocation && value is string location &&
                (locations.Contains(Normalize(location)) || Normalize(location) == Normalize(request.TargetLocation)) &&
                !string.Equals(location, request.TargetLocation, StringComparison.Ordinal))
                plan.Change(row, reference, request.TargetLocation);
            else if (!model.IsLocation && value is int id && sources.Contains(id))
                plan.Change(row, reference, request.TargetId);
        }
        var frozen = await db.ForecastBaselineLines.AsNoTracking().ToListAsync(ct);
        model.FrozenReferences = frozen.Count(x => model.IsLocation
            ? locations.Contains(Normalize(x.Location))
            : Read(x, definition.Property) is int id && sources.Contains(id));

        bool IsTarget(object row) => model.IsLocation
            ? Read(row, "Location") is string s && Normalize(s) == Normalize(request.TargetLocation)
            : Read(row, definition.Property) is int id && id == request.TargetId;
        string Key(object row, params string[] properties) => JsonSerializer.Serialize(properties.Select(p =>
            p == "Location"
                ? db.Database.IsSqlite() ? ((string)plan.Project(row, p)!).ToUpperInvariant() : LocationKey((string)plan.Project(row, p)!)
                : p == "PhaseName" ? ((string)plan.Project(row, p)!).ToUpperInvariant()
                : plan.Project(row, p)));
        var rateCards = await db.RateCards.ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var typeNames = await db.ResourceTypes.ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var seniorityNames = await db.SeniorityLevels.ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var classNames = await db.ResourcingClasses.ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var vendorNames = await db.Vendors.ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        await db.AllocationTemplates.LoadAsync(ct);
        foreach (var group in rows.OfType<RateCardEntry>().GroupBy(x => Key(x,
                     "RateCardId", "ResourceTypeId", "SeniorityId", "Location", "ResourcingClassId", "VendorId"))
                     .Where(g => g.Count() > 1 && g.Any(plan.Changed)))
        {
            var entries = group.OrderBy(x => x.Id).ToList();
            model.Conflicts.Add(new MergeRateConflict(entries[0].Id, entries.Select(x => new MergeRate(x.Id,
                $"{rateCards[x.RateCardId]} — {typeNames[x.ResourceTypeId]}, {seniorityNames[x.SeniorityId]}, {x.Location}, {classNames[x.ResourcingClassId]}, vendor {(x.VendorId is int vendorId ? vendorNames[vendorId] : "any")}",
                x.HourlyRate, IsTarget(x), plan.Changed(x))).ToList()));
            plan.RateGroups.Add(entries);
        }
        void Collapse<T>(params string[] properties)
        {
            foreach (var group in rows.OfType<T>().Cast<object>().GroupBy(x => Key(x, properties))
                         .Where(g => g.Count() > 1 && g.Any(plan.Changed)))
            {
                var ordered = group.OrderByDescending(IsTarget).ThenBy(plan.SortKey, StringComparer.Ordinal).ToList();
                foreach (var loser in ordered.Skip(1))
                {
                    plan.Remove(loser);
                    model.Collapses.Add(new MergeCollapse(Area(loser), plan.Describe(ordered[0]), plan.Describe(loser)));
                }
            }
        }
        Collapse<PodPlatform>("PodId", "PlatformId");
        Collapse<PodApplication>("PodId", "ApplicationId");
        Collapse<InitiativePlatform>("InitiativeId", "PlatformId");
        Collapse<InitiativeApplication>("InitiativeId", "ApplicationId");
        Collapse<InitiativeBusinessUnit>("InitiativeId", "BusinessUnitId");
        Collapse<AllocationTemplateLine>("AllocationTemplateId", "PhaseName", "ResourceTypeId", "SeniorityId");
        if (request.Catalog is "Platforms" or "Applications")
        {
            var apps = rows.OfType<SoftwareApplication>().ToDictionary(x => x.Id);
            var platforms = rows.OfType<PodPlatform>().Where(x => !plan.Removed(x))
                .Select(x => (x.PodId, PlatformId: (int)plan.Project(x, "PlatformId")!)).ToHashSet();
            var pods = rows.OfType<Pod>().ToDictionary(x => x.Id, x => x.Name);
            foreach (var link in rows.OfType<PodApplication>().Where(x => !plan.Removed(x)))
            {
                var app = apps[(int)plan.Project(link, "ApplicationId")!];
                if ((plan.Changed(link) || plan.Changed(app)) && plan.Project(app, "PlatformId") is int parent &&
                    !platforms.Contains((link.PodId, parent)))
                {
                    plan.Remove(link);
                    model.RemovedPodApplications.Add($"{pods[link.PodId]} → {app.Name}: missing resulting parent platform #{parent}");
                }
            }
        }
        plan.UpdateCounts(model.Conflicts.ToDictionary(x => x.Key, x => x.DefaultId));
        // A conservative fingerprint also detects newly inserted references and changed collision partners.
        plan.Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            request,
            CatalogRows = lookupRows.OrderBy(Id).Select(plan.Snapshot),
            Rows = rows.OrderBy(x => x.GetType().Name).ThenBy(plan.RowKey, StringComparer.Ordinal).Select(plan.Snapshot),
            Frozen = model.FrozenReferences
        }))));
        return plan;
    }

    public sealed class CatalogMergePlan(AppDbContext db, CatalogMergeModel model)
    {
        public CatalogMergeModel Model { get; } = model;
        public string Fingerprint { get; set; } = "";
        public List<object> Sources { get; } = [];
        public List<object> Rows { get; } = [];
        public List<List<RateCardEntry>> RateGroups { get; } = [];
        private readonly Dictionary<object, Dictionary<string, object?>> changes = [];
        private readonly HashSet<object> removed = [];
        public bool Changed(object row) => changes.ContainsKey(row);
        public bool Removed(object row) => removed.Contains(row);
        public void Remove(object row) => removed.Add(row);
        public void Change(object row, string property, object? value)
        {
            if (!changes.TryGetValue(row, out var values)) changes[row] = values = [];
            values[property] = value;
        }
        public object? Project(object row, string property) => changes.TryGetValue(row, out var values) && values.TryGetValue(property, out var value) ? value : Read(row, property);
        public string RowKey(object row) => JsonSerializer.Serialize(db.Model.FindEntityType(row.GetType())!.FindPrimaryKey()!.Properties.Select(p => Read(row, p.Name)));
        public string SortKey(object row) => string.Join(":", db.Model.FindEntityType(row.GetType())!.FindPrimaryKey()!.Properties
            .Select(p => Convert.ToInt64(Read(row, p.Name), CultureInfo.InvariantCulture).ToString("D20", CultureInfo.InvariantCulture)));
        public object Snapshot(object row) => new
        {
            Type = row.GetType().Name,
            Values = db.Model.FindEntityType(row.GetType())!.GetProperties().OrderBy(x => x.Name)
                .ToDictionary(p => p.Name, p => db.Entry(row).Property(p.Name).CurrentValue)
        };
        public string Describe(object row) => row switch
        {
            AllocationTemplateLine line => $"{line.AllocationTemplate?.Name} #{line.Id}, phase {line.PhaseName} ({line.Percent:0.##}% retained if kept)",
            PodPlatform link => $"{link.Pod?.Name} → platform #{link.PlatformId}",
            PodApplication link => $"{link.Pod?.Name} → application #{link.ApplicationId}",
            InitiativePlatform link => $"{link.Initiative?.Name} → platform #{link.PlatformId}",
            InitiativeApplication link => $"{link.Initiative?.Name} → application #{link.ApplicationId}",
            InitiativeBusinessUnit link => $"{link.Initiative?.Name} → business unit #{link.BusinessUnitId}",
            _ => $"{row.GetType().Name} {RowKey(row)}"
        };

        public void UpdateCounts(IReadOnlyDictionary<int, int> choices)
        {
            var deleted = removed.Concat(RateGroups.SelectMany(g => g.Where(x => x.Id != choices[g.Min(e => e.Id)]))).ToHashSet();
            Model.Counts = Rows.Where(x => Changed(x) || deleted.Contains(x)).GroupBy(Area)
                .Select(g => new MergeCount(g.Key, g.Count(x => Changed(x) && !deleted.Contains(x)), g.Count(deleted.Contains)))
                .OrderBy(x => x.Area).ToList();
        }

        public async Task ApplyAsync(IReadOnlyDictionary<int, int> choices, CancellationToken ct)
        {
            foreach (var group in RateGroups)
            {
                var keep = choices[group.Min(x => x.Id)];
                foreach (var entry in group.Where(x => x.Id != keep)) removed.Add(entry);
            }
            var replacements = changes.Where(x => !removed.Contains(x.Key) &&
                db.Model.FindEntityType(x.Key.GetType())!.FindPrimaryKey()!.Properties.Any(p => x.Value.ContainsKey(p.Name))).ToList();
            foreach (var row in removed.Concat(replacements.Select(x => x.Key))) db.Remove(row);
            await db.SaveChangesAsync(ct);
            foreach (var (row, values) in replacements)
            {
                var clone = Activator.CreateInstance(row.GetType())!;
                foreach (var property in db.Model.FindEntityType(row.GetType())!.GetProperties())
                    property.PropertyInfo!.SetValue(clone, Project(row, property.Name));
                db.Add(clone);
            }
            foreach (var (row, values) in changes.Where(x => !removed.Contains(x.Key) && !replacements.Any(r => ReferenceEquals(r.Key, x.Key))))
                foreach (var (property, value) in values) db.Entry(row).Property(property).CurrentValue = value;
            foreach (var source in Sources) db.Entry(source).Property("IsActive").CurrentValue = false;
        }
    }
}
