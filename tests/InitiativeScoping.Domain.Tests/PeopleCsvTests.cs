using System.Globalization;
using InitiativeScoping.Application.People;

namespace InitiativeScoping.Domain.Tests;

public class PeopleCsvTests
{
    private const string Header = "DisplayName,ExternalIds,ResourceType,BusinessUnit,Seniority,Location,ResourcingClass";
    private const string Row = "Pat,PAT,Software Engineer,Boarding,Mid,Onshore,Internal";

    [Theory]
    [InlineData("=1+1")]
    [InlineData("+1+1")]
    [InlineData("-1+1")]
    [InlineData("@SUM(1)")]
    [InlineData("  =1+1")]
    [InlineData("  +1+1")]
    [InlineData("  -1+1")]
    [InlineData("  @SUM(1)")]
    [InlineData("  \t=1+1")]
    [InlineData("\t +1+1")]
    [InlineData(" \t-1+1")]
    [InlineData(" \t @SUM(1)")]
    [InlineData("'+ops")]
    [InlineData("'plain")]
    [InlineData("''x")]
    [InlineData("\tText")]
    [InlineData("\rText")]
    [InlineData("\nText")]
    public void Writer_neutralizes_formula_cells_in_every_exported_field(string unsafeText)
    {
        var row = new PeopleCsvRow("Pat", [], "Engineer", "Boarding", "Mid", "Onshore", TestClasses.Internal, true);
        PeopleCsvRow[] unsafeRows = [
            row with { DisplayName = unsafeText }, row with { ExternalIds = [unsafeText] },
            row with { ResourceType = unsafeText }, row with { BusinessUnit = unsafeText },
            row with { Seniority = unsafeText }, row with { Location = unsafeText },
            row with { ResourcingClass = new() { Name = unsafeText } },
            row with { Vendor = unsafeText }, row with { Discipline = unsafeText },
            row with { Pods = [new(unsafeText, 40)] },
            row with { Platforms = [unsafeText] }, row with { Applications = [unsafeText] }
        ];
        foreach (var unsafeRow in unsafeRows)
        {
            using var writer = new StringWriter();
            PeopleCsv.Write(writer, [unsafeRow]);
            using var csv = new CsvHelper.CsvReader(new StringReader(writer.ToString()), CultureInfo.InvariantCulture);
            Assert.True(csv.Read());
            csv.ReadHeader();
            Assert.True(csv.Read());
            Assert.Contains(csv.Parser.Record!, value => value.StartsWith("'" + unsafeText.Trim(' '), StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("=1+1")]
    [InlineData("+ops@example.com")]
    [InlineData("+ops")]
    [InlineData("'+ops")]
    [InlineData("'plain")]
    [InlineData("''x")]
    [InlineData("-ops")]
    [InlineData("@ops")]
    [InlineData("'ordinary")]
    public void Neutralized_fields_round_trip_without_changing_ids_or_names(string text)
    {
        var resourcingClass = new InitiativeScoping.Domain.Entities.ResourcingClass { Name = "+X", IsVendor = true };
        var row = new PeopleCsvRow(text, [text, "other"], text, text, text, text, resourcingClass, true,
            Vendor: text, Discipline: text, Pods: [new(text, 40)]);
        using var writer = new StringWriter();
        PeopleCsv.Write(writer, [row]);
        var result = PeopleCsv.Parse(new StringReader(writer.ToString()), [resourcingClass]);
        Assert.True(result.IsValid);
        var actual = Assert.Single(result.Rows);
        Assert.Equal(row.DisplayName, actual.DisplayName);
        Assert.Equal(row.ExternalIds, actual.ExternalIds);
        Assert.Equal(row.ResourceType, actual.ResourceType);
        Assert.Equal(row.BusinessUnit, actual.BusinessUnit);
        Assert.Equal(row.Seniority, actual.Seniority);
        Assert.Equal(row.Location, actual.Location);
        Assert.Equal(row.Vendor, actual.Vendor);
        Assert.Equal(row.Discipline, actual.Discipline);
        Assert.Equal(row.ResourcingClass.Name, actual.ResourcingClass.Name);
        Assert.Equal(row.Pods, actual.Pods);
    }

    [Theory]
    [InlineData("Pods")]
    [InlineData("Pod")]
    [InlineData("Development Pod")]
    [InlineData("Development Pods")]
    public void Parses_optional_pod_header_aliases_and_preserves_explicit_percentages(string header)
    {
        var result = Parse($"{Header},{header}\n{Row}, Delivery : 40.25 ; Platform ; Minimum:1;Maximum:100\n");
        Assert.True(result.IsValid);
        Assert.Equal(new[] { new PeopleCsvPod("Delivery", 40.25m), new("Platform"), new("Minimum", 1), new("Maximum", 100) }, Assert.Single(result.Rows).Pods);
    }

    [Fact]
    public void Pod_names_and_percentages_trim_surrounding_tabs()
    {
        var result = Parse($"{Header},Pods\n{Row},\"\tPayments\t:\t50\t\"\n");
        Assert.True(result.IsValid);
        Assert.Equal(new PeopleCsvPod("Payments", 50), Assert.Single(Assert.Single(result.Rows).Pods!));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData(",Pods\n", ",")]
    [InlineData(",Pods\n", ",   ")]
    public void Missing_or_empty_pods_changes_nothing(string suffix, string cell = "")
    {
        var result = Parse(suffix.Length == 0 ? $"{Header}\n{Row}\n" : $"{Header}{suffix}{Row}{cell}\n");
        Assert.True(result.IsValid);
        Assert.Empty(Assert.Single(result.Rows).Pods!);
    }

    [Theory]
    [InlineData("Pod:0")]
    [InlineData("Pod:100.01")]
    [InlineData("Pod:-1")]
    [InlineData("Pod:NaN")]
    [InlineData("Pod:50%")]
    [InlineData("Pod:")]
    [InlineData(":40")]
    [InlineData("Pod:40:60")]
    [InlineData("Pod;;Other")]
    [InlineData("Pod;")]
    [InlineData("Pod; pod : 50")]
    public void Malformed_pods_are_line_errors(string cell)
    {
        var result = Parse($"{Header},Pods\n{Row},{cell}\n");
        Assert.False(result.IsValid);
        Assert.Equal(2, Assert.Single(result.Errors).Line);
        Assert.Empty(result.Rows);
    }

    [Fact]
    public void Overlong_pod_names_are_rejected_before_the_database_write()
    {
        Assert.False(Parse($"{Header},Pods\n{Row},{new string('P', 201)}\n").IsValid);
    }

    [Fact]
    public void Writer_round_trips_memberships_and_csv_quoting()
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        PeopleCsv.Write(writer, [new PeopleCsvRow("Pat", ["PAT"], "Engineer", "Boarding", "Mid", "Onshore", TestClasses.Internal, true,
            Pods: [new("Operations, East", 12.5m), new("Platform")])]);
        var result = Parse(writer.ToString());
        Assert.True(result.IsValid);
        Assert.Equal(new[] { new PeopleCsvPod("Operations, East", 12.5m), new("Platform") }, Assert.Single(result.Rows).Pods);
    }

    private static PeopleCsvResult Parse(string csv) => PeopleCsv.Parse(new StringReader(csv), [TestClasses.Internal]);
}
