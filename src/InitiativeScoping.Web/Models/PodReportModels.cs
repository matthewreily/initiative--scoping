using InitiativeScoping.Domain.Entities;

namespace InitiativeScoping.Web.Models;

public record PodReportsModel(string Filter, IReadOnlyList<PodReportRow> Pods);
public record PodReportMember(string Name, string ResourceType, decimal Percent);
public record PodReportCount(string Name, int Count);
public record PodReportPlatform(string Name, IReadOnlyList<string> Applications);

public record PodReportRow(int Id, string Name, string BusinessUnit,
    IReadOnlyList<PodReportMember> Members, int ActiveMemberCount,
    IReadOnlyList<PodReportCount> ResourceTypes, IReadOnlyList<PodReportCount> ResourcingClasses,
    IReadOnlyList<PodReportPlatform> Platforms, IReadOnlyList<string> StandaloneApplications)
{
    public string ScrumMaster { get; init; } = "None";
    public string ProductManager { get; init; } = "None";
    public string EngineeringLeader { get; init; } = "None";

    public static PodReportRow From(Pod pod)
    {
        var active = pod.Members.Where(m => m.Person!.IsActive).Select(m => m.Person!).ToList();
        return new(pod.Id, pod.Name, pod.BusinessUnit!.Name,
            pod.Members.OrderBy(m => m.Person!.ResourceType?.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Person!.DisplayName, StringComparer.OrdinalIgnoreCase)
                .Select(m => new PodReportMember(m.Person!.DisplayName, m.Person.ResourceType?.Name ?? "—", m.MembershipPercent)).ToList(),
            active.Count,
            Counts(active.Select(p => p.ResourceType!.Name)),
            Counts(active.Select(p => p.ResourcingClass!.Name)),
            pod.Platforms.OrderBy(p => p.Platform!.Name).Select(p => new PodReportPlatform(p.Platform!.Name,
                pod.Applications.Where(a => a.SoftwareApplication!.PlatformId == p.PlatformId)
                    .OrderBy(a => a.SoftwareApplication!.Name).Select(a => a.SoftwareApplication!.Name).ToList())).ToList(),
            pod.Applications.Where(a => a.SoftwareApplication!.PlatformId is null)
                .OrderBy(a => a.SoftwareApplication!.Name).Select(a => a.SoftwareApplication!.Name).ToList())
        {
            ScrumMaster = pod.ScrumMaster?.DisplayName ?? "None",
            ProductManager = pod.ProductManager?.DisplayName ?? "None",
            EngineeringLeader = pod.EngineeringLeader?.DisplayName ?? "None"
        };
    }

    private static List<PodReportCount> Counts(IEnumerable<string> names) => names.GroupBy(n => n)
        .OrderBy(g => g.Key).Select(g => new PodReportCount(g.Key, g.Count())).ToList();
}
