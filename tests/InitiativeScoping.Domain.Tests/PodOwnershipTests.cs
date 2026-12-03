using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Domain.Services;

namespace InitiativeScoping.Domain.Tests;

public class PodOwnershipTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void Applications_require_their_platform_unless_unparented(int? platformId, bool allowed)
    {
        Assert.Equal(allowed, PodOwnership.CanLink(platformId, [1]));
        Assert.Equal(platformId is null, PodOwnership.CanLink(platformId, []));
    }

    [Fact]
    public void Suggestions_explain_each_matching_tag_and_exclude_inactive_pods()
    {
        var pod = new Pod { Name = "Delivery", Applications = [new() { ApplicationId = 1, SoftwareApplication = new() { Name = "Portal" } }], Platforms = [new() { PlatformId = 2, Platform = new() { Name = "Cloud" } }] };
        Assert.Equal(["Application: Portal"], PodOwnership.SuggestionReasons(pod, [1], []));
        Assert.Equal(["Platform: Cloud"], PodOwnership.SuggestionReasons(pod, [], [2]));
        Assert.Equal(2, PodOwnership.SuggestionReasons(pod, [1], [2]).Count);
        Assert.Empty(PodOwnership.SuggestionReasons(pod, [], []));
        pod.IsActive = false;
        Assert.Empty(PodOwnership.SuggestionReasons(pod, [1], [2]));
    }
}
