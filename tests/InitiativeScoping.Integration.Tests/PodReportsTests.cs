using System.Globalization;
using System.Net;
using System.Text;
using CsvHelper;
using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Infrastructure.Persistence;
using InitiativeScoping.Web.Controllers;
using InitiativeScoping.Web.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PdfSharp.Pdf.IO;

namespace InitiativeScoping.Integration.Tests;

public class PodReportsTests
{
    [Fact]
    public async Task Condensed_report_uses_active_roster_headcounts_and_preserves_grouped_applications()
    {
        await using var factory = new ViewerOnlyFactory();
        var client = factory.CreateClient();
        await Seed(factory);
        using var scope = factory.Services.CreateScope();
        var controller = new PodsController(scope.ServiceProvider.GetRequiredService<AppDbContext>());
        var view = Assert.IsType<ViewResult>(await controller.Report("  REPORTS ALPHA  ", default));
        var model = Assert.IsType<PodReportsModel>(view.Model);
        var pod = Assert.Single(model.Pods);
        Assert.Equal("REPORTS ALPHA", model.Filter);
        Assert.Equal(3, pod.ActiveMemberCount);
        Assert.Equal([new("Report designer", 1), new PodReportCount("Report engineer", 2)], pod.ResourceTypes);
        Assert.Equal([new("Report employee", 2), new PodReportCount("Report partner", 1)], pod.ResourcingClasses);
        Assert.Equal(4, pod.Members.Count);
        Assert.Contains(pod.Members, m => m.Name == "Report inactive person" && m.Percent == 33.33m);
        Assert.Equal(["Inactive-only type", "Report designer", "Report engineer", "Report engineer"], pod.Members.Select(m => m.ResourceType));
        Assert.Equal(["Report inactive person", "Report designer one", "Report engineer one", "Report engineer two"], pod.Members.Select(m => m.Name));
        Assert.Equal("Report portal", Assert.Single(Assert.Single(pod.Platforms).Applications));
        Assert.Equal("Report standalone", Assert.Single(pod.StandaloneApplications));
        var html = await client.GetStringAsync("/Pods/Report?filter=Reports%20Alpha");
        Assert.Contains("Active members: 3", html);
        Assert.Contains("Report engineer: 2", html);
        Assert.Contains("Report designer: 1", html);
        Assert.Contains("Report employee: 2", html);
        Assert.Contains("Report partner: 1", html);
        Assert.DoesNotContain("Inactive-only type", html);
        Assert.DoesNotContain("Inactive-only class", html);
        Assert.DoesNotContain("Report inactive person", html);
        Assert.DoesNotContain("/Admin/Pods/Edit/", html);
    }

    [Theory]
    [InlineData("/Pods")]
    [InlineData("/Pods/Report")]
    public async Task Viewer_pages_filter_by_name_or_BU_and_handle_empty_and_special_character_filters(string path)
    {
        await using var factory = new ViewerOnlyFactory();
        var client = factory.CreateClient();
        await Seed(factory);
        var html = await client.GetStringAsync(path + "?filter=reports%20alpha");
        Assert.Contains("Reports Alpha", html);
        Assert.DoesNotContain("Reports Beta", html);
        Assert.DoesNotContain("Reports Dormant", html);
        Assert.Contains("filter=reports%20alpha", WebUtility.HtmlDecode(html));
        html = await client.GetStringAsync(path + "?filter=REPORT%20BU%20B");
        Assert.Contains("Reports Beta", html);
        Assert.DoesNotContain("Reports Alpha", html);
        Assert.Contains("0 active", await client.GetStringAsync(path + "?filter=missing-report"));
        html = await client.GetStringAsync(path + "?filter=" + Uri.EscapeDataString("<script>alert('%_')</script>"));
        Assert.Contains("No pods match the filter.", html);
        Assert.DoesNotContain("<script>alert", html);
        html = await client.GetStringAsync(path);
        Assert.Contains("Reports Alpha", html);
        Assert.Contains("Reports Beta", html);
        Assert.DoesNotContain("Reports Dormant", html);
        if (path == "/Pods/Report") Assert.Contains("Active members: 0", html);
        else Assert.Contains("Report inactive person", html);
    }

    [Theory]
    [InlineData("/Pods/DirectoryPdf", "Pods directory")]
    [InlineData("/Pods/ReportPdf", "Condensed pod report")]
    public async Task Viewer_can_download_valid_nonempty_filtered_and_empty_PDFs(string path, string title)
    {
        await using var factory = new ViewerOnlyFactory();
        var client = factory.CreateClient();
        await Seed(factory);
        foreach (var filter in new[] { "reports alpha", "REPORT BU B", "missing-report" })
        {
            var response = await client.GetAsync(path + "?filter=" + Uri.EscapeDataString(filter));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            Assert.True(bytes.Length > 1000);
            Assert.Equal("%PDF-", System.Text.Encoding.ASCII.GetString(bytes, 0, 5));
            using var pdf = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Import);
            Assert.True(pdf.PageCount > 0);
            Assert.Equal(title, pdf.Info.Title);
            Assert.Equal($"Name/BU filter: {filter} | {(filter == "missing-report" ? 0 : 1)} active pod(s)", pdf.Info.Subject);
        }
    }

    [Theory]
    [InlineData("/Pods")]
    [InlineData("/Pods/Report")]
    [InlineData("/Pods/DirectoryPdf")]
    [InlineData("/Pods/ReportPdf")]
    public async Task Accented_name_and_BU_filters_ignore_case_for_pages_and_PDFs(string path)
    {
        await using var factory = new ViewerOnlyFactory();
        var client = factory.CreateClient();
        await Seed(factory);
        foreach (var filter in new[] { "équipe delivery", "équipe services", "équipe missing" })
        {
            var response = await client.GetAsync(path + "?filter=" + Uri.EscapeDataString(filter));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var count = filter == "équipe missing" ? 0 : 1;
            if (path.EndsWith("Pdf", StringComparison.Ordinal))
            {
                Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
                using var pdf = PdfReader.Open(new MemoryStream(await response.Content.ReadAsByteArrayAsync()), PdfDocumentOpenMode.Import);
                Assert.True(pdf.PageCount > 0);
                Assert.Equal($"Name/BU filter: {filter} | {count} active pod(s)", pdf.Info.Subject);
            }
            else
            {
                var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
                Assert.Contains($"{count} active pod(s) match.", html);
                if (count == 1) Assert.Contains("Équipe Delivery", html);
                else Assert.Contains("No pods match the filter.", html);
                Assert.DoesNotContain("Équipe Inactive", html);
                Assert.DoesNotContain("Reports Alpha", html);
            }
        }
    }

    [Fact]
    public async Task Viewer_CSV_has_deterministic_dynamic_headers_rows_active_counts_and_application_labels()
    {
        await using var factory = new ViewerOnlyFactory();
        var client = factory.CreateClient();
        await Seed(factory);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pod = await db.Pods.SingleAsync(p => p.Name == "Reports Alpha");
            var platform = new Platform { Name = "A report platform" };
            pod.Platforms.Add(new() { Platform = platform });
            pod.Applications.Add(new() { SoftwareApplication = new() { Name = "A portal", Platform = platform } });
            await db.SaveChangesAsync();
        }
        var response = await client.GetAsync("/Pods/ReportCsv?filter=REPORTS");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("pods-condensed.csv", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.False(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }));
        var records = ReadCsv(Encoding.UTF8.GetString(bytes));
        Assert.Equal(new[] { "Pod", "Business unit", "Active members", "Type: Report designer", "Type: Report engineer",
            "Class: Report employee", "Class: Report partner", "Platforms", "Applications" }, records[0]);
        Assert.Equal(3, records.Count);
        Assert.Equal(new[] { "Reports Alpha", "Report BU A", "3", "1", "2", "2", "1", "A report platform;Report platform",
            "A portal (A report platform);Report portal (Report platform);Report standalone" }, records[1]);
        Assert.Equal(new[] { "Reports Beta", "Report BU B", "0", "0", "0", "0", "0", "", "" }, records[2]);
        Assert.Equal(bytes, await client.GetByteArrayAsync("/Pods/ReportCsv?filter=REPORTS"));
        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/Pods/Report?filter=REPORTS"));
        Assert.Contains("Download CSV", html);
        Assert.Contains("/Pods/ReportCsv?filter=REPORTS", html);
    }

    [Theory]
    [InlineData("reports alpha", "Reports Alpha", 9)]
    [InlineData("REPORT BU B", "Reports Beta", 5)]
    [InlineData("équipe delivery", "Équipe Delivery", 5)]
    [InlineData("équipe services", "Équipe Delivery", 5)]
    [InlineData("missing-report", null, 5)]
    [InlineData("<script>%_", null, 5)]
    public async Task CSV_filters_name_or_BU_and_only_includes_dimensions_in_the_result(string filter, string? expectedPod, int columns)
    {
        await using var factory = new ViewerOnlyFactory();
        var client = factory.CreateClient();
        await Seed(factory);
        var records = ReadCsv(await client.GetStringAsync("/Pods/ReportCsv?filter=" + Uri.EscapeDataString(filter)));
        Assert.Equal(columns, records[0].Length);
        Assert.Equal(expectedPod is null ? 1 : 2, records.Count);
        if (expectedPod is not null) Assert.Equal(expectedPod, records[1][0]);
        if (columns == 5) Assert.Equal(new[] { "Pod", "Business unit", "Active members", "Platforms", "Applications" }, records[0]);
    }

    [Theory]
    [InlineData("=SUM(1,2)")]
    [InlineData("  =SUM(1,2)")]
    [InlineData("  \t=1+1")]
    [InlineData("+ops")]
    [InlineData("-ops")]
    [InlineData("@ops")]
    [InlineData("\tText")]
    [InlineData("\rText")]
    [InlineData("\nText")]
    [InlineData("'literal")]
    [InlineData("\"quoted, name\"")]
    public async Task CSV_neutralizes_legacy_formula_cells_and_quotes_text_correctly(string text)
    {
        await using var factory = new ViewerOnlyFactory();
        var client = factory.CreateClient();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var platform = new Platform { Name = text };
            db.Pods.Add(new Pod
            {
                Name = text, BusinessUnit = new() { Name = text },
                Platforms = [new() { Platform = platform }],
                Applications = [new() { SoftwareApplication = new() { Name = text, Platform = platform } }]
            });
            await db.SaveChangesAsync();
        }
        var records = ReadCsv(await client.GetStringAsync("/Pods/ReportCsv"));
        var trimmed = text.Trim(' ');
        var prefix = trimmed.StartsWith('"') ? "" : "'";
        var row = Assert.Single(records.Skip(1).Where(r => r[0] == prefix + trimmed));
        Assert.Equal(prefix + trimmed, row[1]);
        Assert.Equal(prefix + trimmed, row[^2]);
        Assert.Equal(prefix + $"{trimmed} ({text})", row[^1]);
    }

    private static List<string[]> ReadCsv(string text)
    {
        using var csv = new CsvReader(new StringReader(text), CultureInfo.InvariantCulture);
        var rows = new List<string[]>();
        while (csv.Read()) rows.Add(csv.Parser.Record!.ToArray());
        return rows;
    }

    private static async Task Seed(ViewerOnlyFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var template = await db.People.FirstAsync();
        var buA = new BusinessUnit { Name = "Report BU A" };
        var buB = new BusinessUnit { Name = "Report BU B" };
        var accentedBU = new BusinessUnit { Name = "Équipe Services" };
        var engineer = new ResourceType { Name = "Report engineer", DisciplineId = (await db.Disciplines.FirstAsync()).Id };
        var designer = new ResourceType { Name = "Report designer", DisciplineId = engineer.DisciplineId };
        var inactiveType = new ResourceType { Name = "Inactive-only type", DisciplineId = engineer.DisciplineId };
        var employee = new ResourcingClass { Name = "Report employee" };
        var partner = new ResourcingClass { Name = "Report partner" };
        var inactiveClass = new ResourcingClass { Name = "Inactive-only class" };
        Person Person(string name, ResourceType type, ResourcingClass sourcing, bool active = true) => new()
        {
            DisplayName = name, ResourceType = type, ResourcingClass = sourcing, IsActive = active,
            Location = template.Location, SeniorityId = template.SeniorityId, BusinessUnit = buA
        };
        var platform = new Platform { Name = "Report platform" };
        var app = new SoftwareApplication { Name = "Report portal", Platform = platform };
        var standalone = new SoftwareApplication { Name = "Report standalone" };
        db.Pods.AddRange(new Pod
        {
            Name = "Reports Alpha", BusinessUnit = buA,
            Members = [
                new() { Person = Person("Report engineer one", engineer, employee), MembershipPercent = 25 },
                new() { Person = Person("Report engineer two", engineer, partner), MembershipPercent = 50 },
                new() { Person = Person("Report designer one", designer, employee), MembershipPercent = 100 },
                new() { Person = Person("Report inactive person", inactiveType, inactiveClass, false), MembershipPercent = 33.33m }
            ],
            Platforms = [new() { Platform = platform }],
            Applications = [new() { SoftwareApplication = app }, new() { SoftwareApplication = standalone }]
        }, new Pod { Name = "Reports Beta", BusinessUnit = buB },
            new Pod { Name = "Reports Dormant", BusinessUnit = buA, IsActive = false },
            new Pod { Name = "Équipe Delivery", BusinessUnit = accentedBU },
            new Pod { Name = "Équipe Inactive", BusinessUnit = accentedBU, IsActive = false });
        await db.SaveChangesAsync();
    }
}
