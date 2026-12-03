using InitiativeScoping.Domain.Entities;

namespace InitiativeScoping.Domain.Services;

public static class PodOwnership
{
    public static bool CanLink(int? platformId, IEnumerable<int> podPlatformIds) =>
        platformId is null || podPlatformIds.Contains(platformId.Value);

    public static List<string> SuggestionReasons(Pod pod, IEnumerable<int> applicationIds, IEnumerable<int> platformIds) =>
        pod.IsActive
            ? pod.Applications.Where(x => applicationIds.Contains(x.ApplicationId)).Select(x => "Application: " + x.SoftwareApplication!.Name)
                .Concat(pod.Platforms.Where(x => platformIds.Contains(x.PlatformId)).Select(x => "Platform: " + x.Platform!.Name)).ToList()
            : [];
}
