using System.Globalization;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;
using InitiativeScoping.Application.Exports;
using InitiativeScoping.Web.Models;

namespace InitiativeScoping.Web.Services;

public static class PodReportCsv
{
    public static byte[] Create(PodReportsModel model)
    {
        var types = model.Pods.SelectMany(p => p.ResourceTypes).Select(c => c.Name)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var classes = model.Pods.SelectMany(p => p.ResourcingClasses).Select(c => c.Name)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var config = new CsvConfiguration(CultureInfo.InvariantCulture) { TrimOptions = TrimOptions.Trim };
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        using var csv = new CsvWriter(writer, config, leaveOpen: true);
        void Field(string value) => csv.WriteField(SpreadsheetCsvText.Escape(value, config.WhiteSpaceChars));
        foreach (var header in new[] { "Pod", "Business unit", "Scrum master", "Product manager", "Engineering leader", "Active members" }
            .Concat(types.Select(t => "Type: " + t)).Concat(classes.Select(c => "Class: " + c))
            .Concat(["Platforms", "Applications"])) Field(header);
        csv.NextRecord();
        foreach (var pod in model.Pods.OrderBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => p.Id))
        {
            Field(pod.Name);
            Field(pod.BusinessUnit);
            Field(pod.ScrumMaster);
            Field(pod.ProductManager);
            Field(pod.EngineeringLeader);
            Field(pod.ActiveMemberCount.ToString(CultureInfo.InvariantCulture));
            foreach (var type in types)
                Field((pod.ResourceTypes.FirstOrDefault(c => c.Name == type)?.Count ?? 0).ToString(CultureInfo.InvariantCulture));
            foreach (var sourcing in classes)
                Field((pod.ResourcingClasses.FirstOrDefault(c => c.Name == sourcing)?.Count ?? 0).ToString(CultureInfo.InvariantCulture));
            Field(string.Join(";", pod.Platforms.Select(p => p.Name).Order(StringComparer.Ordinal)));
            Field(string.Join(";", pod.Platforms.SelectMany(p => p.Applications.Select(a => $"{a} ({p.Name})"))
                .Concat(pod.StandaloneApplications).Order(StringComparer.Ordinal)));
            csv.NextRecord();
        }
        csv.Flush();
        return Encoding.UTF8.GetBytes(writer.ToString());
    }
}
