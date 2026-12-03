using System.Globalization;
using CsvHelper;
using CsvHelper.Configuration;
using InitiativeScoping.Application.RateCards;
using InitiativeScoping.Domain.Entities;

namespace InitiativeScoping.Application.People;

public sealed record PeopleCsvRow(
    string DisplayName,
    IReadOnlyList<string> ExternalIds,
    string ResourceType,
    string BusinessUnit,
    string Seniority,
    string Location,
    ResourcingClass ResourcingClass,
    bool IsActive,
    string? Vendor = null,
    string? Discipline = null,
    IReadOnlyList<PeopleCsvPod>? Pods = null,
    IReadOnlyList<string>? Platforms = null,
    IReadOnlyList<string>? Applications = null);

public sealed record PeopleCsvPod(string Name, decimal? MembershipPercent = null);

public sealed record PeopleCsvError(int Line, string Message);

public sealed record PeopleCsvResult(IReadOnlyList<PeopleCsvRow> Rows, IReadOnlyList<PeopleCsvError> Errors)
{
    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// CSV format: DisplayName,ExternalIds,ResourceType,BusinessUnit,Seniority,Location,ResourcingClass[,IsActive][,Vendor][,Discipline][,Pods]
/// ExternalIds is ';'-separated (may be empty). ResourceType and Seniority are catalog names (unknown names are added to the catalogs on import);
/// Discipline is only used when a new resource type is created.
/// ResourcingClass is a catalog name (e.g. Internal|Vendor; the legacy "InternalFte" is accepted). IsActive defaults to true. Vendor names the catalog vendor for vendor-class rows and must be blank otherwise.
/// </summary>
public static class PeopleCsv
{
    public static readonly string[] Headers = ["DisplayName", "ExternalIds", "ResourceType", "BusinessUnit", "Seniority", "Location", "ResourcingClass", "IsActive", "Vendor", "Discipline", "Pods", "Platforms", "Applications"];
    private static readonly string[] Required = Headers[..7];

    private static readonly CsvConfiguration Config = new(CultureInfo.InvariantCulture)
    {
        TrimOptions = TrimOptions.Trim,
        MissingFieldFound = null,
        HeaderValidated = null,
        PrepareHeaderForMatch = a => NormalizeHeader(a.Header)
    };

    public static PeopleCsvResult Parse(TextReader reader, IReadOnlyList<ResourcingClass> classes)
    {
        var rows = new List<PeopleCsvRow>();
        var errors = new List<PeopleCsvError>();

        using var csv = new CsvReader(reader, Config);
        if (!csv.Read() || !csv.ReadHeader())
        {
            errors.Add(new PeopleCsvError(1, "Missing header row."));
            return new PeopleCsvResult(rows, errors);
        }

        var header = (csv.HeaderRecord ?? []).Select(NormalizeHeader).ToArray();
        var missing = Required.Where(h => !header.Contains(NormalizeHeader(h))).ToList();
        if (missing.Count > 0)
        {
            errors.Add(new PeopleCsvError(1, $"Missing column(s): {string.Join(", ", missing)}"));
            return new PeopleCsvResult(rows, errors);
        }

        var hasActive = header.Contains("isactive");
        var hasVendor = header.Contains("vendor");
        var hasDiscipline = header.Contains("discipline");
        var hasPods = header.Contains("pods");

        while (csv.Read())
        {
            string? Field(string field) => RestoreSpreadsheetText(csv.GetField(field));
            var line = csv.Parser.Row;
            var name = Field("DisplayName") ?? string.Empty;
            var resourceType = (Field("ResourceType") ?? string.Empty).Trim();
            var businessUnit = Field("BusinessUnit") ?? string.Empty;
            var location = Field("Location") ?? string.Empty;
            var seniority = (Field("Seniority") ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(resourceType) || string.IsNullOrWhiteSpace(businessUnit)
                || string.IsNullOrWhiteSpace(seniority) || string.IsNullOrWhiteSpace(location))
            {
                errors.Add(new PeopleCsvError(line, "DisplayName, ResourceType, BusinessUnit, Seniority and Location are required."));
                continue;
            }

            if (seniority.Length > SeniorityLevel.MaxNameLength)
            {
                errors.Add(new PeopleCsvError(line, $"Seniority must be at most {SeniorityLevel.MaxNameLength} characters."));
                continue;
            }

            if (resourceType.Length > ResourceType.MaxNameLength)
            {
                errors.Add(new PeopleCsvError(line, $"ResourceType must be at most {ResourceType.MaxNameLength} characters."));
                continue;
            }

            var discipline = hasDiscipline ? Field("Discipline") : null;
            discipline = string.IsNullOrWhiteSpace(discipline) ? null : discipline.Trim();
            if (discipline is not null && discipline.Length > Discipline.MaxNameLength)
            {
                errors.Add(new PeopleCsvError(line, $"Discipline must be at most {Discipline.MaxNameLength} characters."));
                continue;
            }

            if (RateCardCsv.ResolveClass(Field("ResourcingClass"), classes) is not { } resourcingClass)
            {
                errors.Add(new PeopleCsvError(line, $"Unknown ResourcingClass '{csv.GetField("ResourcingClass")}'."));
                continue;
            }

            var isActive = true;
            if (hasActive)
            {
                var text = Field("IsActive");
                if (!string.IsNullOrWhiteSpace(text) && !TryParseBool(text, out isActive))
                {
                    errors.Add(new PeopleCsvError(line, $"Invalid IsActive '{text}' (use true/false)."));
                    continue;
                }
            }

            var ids = (Field("ExternalIds") ?? string.Empty)
                .Split([';', ',', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var vendor = hasVendor ? Field("Vendor") : null;
            vendor = string.IsNullOrWhiteSpace(vendor) ? null : vendor.Trim();
            if (!resourcingClass.IsVendor && vendor is not null)
            {
                errors.Add(new PeopleCsvError(line, $"Vendor must be blank for {resourcingClass.Name} rows."));
                continue;
            }

            var pods = new List<PeopleCsvPod>();
            var podCell = hasPods ? Field("Pods") : null;
            var invalidPods = false;
            if (!string.IsNullOrWhiteSpace(podCell))
            {
                foreach (var entry in podCell.Split(';', StringSplitOptions.TrimEntries))
                {
                    var parts = entry.Split(':', StringSplitOptions.TrimEntries);
                    decimal? percent = null;
                    var value = 100m;
                    if (parts.Length > 2 || string.IsNullOrWhiteSpace(parts[0]) || parts[0].Length > 200
                        || (parts.Length == 2 && (!decimal.TryParse(parts[1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) || value < 1 || value > 100)))
                    {
                        errors.Add(new PeopleCsvError(line, $"Invalid Pods entry '{entry}': use Name or Name:NN (membership % 1–100; pod name at most 200 characters)."));
                        invalidPods = true;
                        break;
                    }
                    if (parts.Length == 2) percent = value;
                    if (pods.Any(p => string.Equals(p.Name, parts[0], StringComparison.OrdinalIgnoreCase)))
                    {
                        errors.Add(new PeopleCsvError(line, $"Duplicate pod '{parts[0]}' in Pods."));
                        invalidPods = true;
                        break;
                    }
                    pods.Add(new PeopleCsvPod(parts[0], percent));
                }
            }
            if (invalidPods) continue;
            rows.Add(new PeopleCsvRow(name, ids, resourceType, businessUnit, seniority, location, resourcingClass, isActive, vendor, discipline, pods));
        }

        foreach (var dup in rows.GroupBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            errors.Add(new PeopleCsvError(0, $"Duplicate DisplayName '{dup.Key}'."));
        }

        foreach (var dup in rows.SelectMany(r => r.ExternalIds.Select(id => (id, r.DisplayName)))
                     .GroupBy(x => x.id, StringComparer.OrdinalIgnoreCase)
                     .Where(g => g.Select(x => x.DisplayName).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1))
        {
            errors.Add(new PeopleCsvError(0, $"External ID '{dup.Key}' appears on more than one person."));
        }

        return new PeopleCsvResult(rows, errors);
    }

    public static void Write(TextWriter writer, IEnumerable<PeopleCsvRow> rows)
    {
        using var csv = new CsvWriter(writer, Config, leaveOpen: true);
        void WriteField(string text)
        {
            var value = text.Trim(Config.WhiteSpaceChars);
            csv.WriteField(IsUnsafeSpreadsheetText(value) ? "'" + value : value);
        }
        foreach (var h in Headers)
        {
            csv.WriteField(h);
        }
        csv.NextRecord();
        foreach (var r in rows)
        {
            WriteField(r.DisplayName);
            WriteField(string.Join(";", r.ExternalIds));
            WriteField(r.ResourceType);
            WriteField(r.BusinessUnit);
            WriteField(r.Seniority);
            WriteField(r.Location);
            WriteField(r.ResourcingClass.Name);
            WriteField(r.IsActive ? "true" : "false");
            WriteField(r.Vendor ?? string.Empty);
            WriteField(r.Discipline ?? string.Empty);
            WriteField(string.Join(";", (r.Pods ?? []).Select(p => p.MembershipPercent is { } percent ? $"{p.Name}:{percent.ToString(CultureInfo.InvariantCulture)}" : p.Name)));
            WriteField(string.Join(";", r.Platforms ?? []));
            WriteField(string.Join(";", r.Applications ?? []));
            csv.NextRecord();
        }
        csv.Flush();
    }

    private static bool IsUnsafeSpreadsheetText(string value) =>
        value is ['=' or '+' or '-' or '@' or '\t' or '\r' or '\n' or '\'', ..];

    private static string? RestoreSpreadsheetText(string? value) =>
        value is ['\'', ..] && IsUnsafeSpreadsheetText(value[1..]) ? value[1..] : value;

    private static string NormalizeHeader(string header) => header.Replace(" ", string.Empty).ToLowerInvariant() switch
    {
        "pod" or "developmentpod" or "developmentpods" => "pods",
        var name => name
    };

    private static bool TryParseBool(string value, out bool result)
    {
        switch (value.Trim().ToLowerInvariant())
        {
            case "true" or "yes" or "y" or "1" or "active":
                result = true;
                return true;
            case "false" or "no" or "n" or "0" or "inactive":
                result = false;
                return true;
            default:
                result = default;
                return false;
        }
    }
}
