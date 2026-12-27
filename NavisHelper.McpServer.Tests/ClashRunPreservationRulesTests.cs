using System;
using System.Collections.Generic;
using System.IO;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #1182 (status) and #1185 (groups): what a clash test rerun may put back.
public sealed class ClashRunPreservationRulesTests
{
    private static readonly string[] Statuses = { "New", "Active", "Reviewed", "Approved", "Resolved" };

    [Fact]
    public void OnlyReviewerDecisionsAndActiveReturnOverAnOpenNativeStatus()
    {
        var restored = new List<string>();
        foreach (var saved in Statuses)
            foreach (var native in Statuses)
                if (ClashRerunPreservationRules.ShouldRestoreStatus(saved, native))
                    restored.Add(saved + ">" + native);

        Assert.Equal(new[] { "Active>New", "Reviewed>New", "Reviewed>Active", "Approved>New", "Approved>Active" }, restored);
    }

    [Theory]
    [InlineData("Active")]
    [InlineData("Reviewed")]
    [InlineData("Approved")]
    public void AFixedClashStaysResolved(string saved) =>
        Assert.False(ClashRerunPreservationRules.ShouldRestoreStatus(saved, "Resolved"));

    [Fact]
    public void GroupNamesWithASeparatorStayWhole()
    {
        var groups = new[] { Group("HVAC / Steel"), Group("HVAC / Pipes"), Group("HVAC") };
        var index = new ClashRerunGroupIndex(groups, Array.Empty<ClashRerunGroupIdentity>());

        Assert.Equal(1, index.Find(groups[1], -1));
        Assert.Equal(1, index.Find(Group("HVAC / Pipes"), -1));
        Assert.Equal(-1, index.Find(Group("HVAC / Ducts"), -1));
    }

    [Fact]
    public void SameNamedGroupsAreToldApartByGuid()
    {
        var groups = new[] { Group("Zone"), Group("Zone") };

        Assert.Equal(1, new ClashRerunGroupIndex(groups, groups).Find(groups[1], 0));
    }

    [Fact]
    public void WhenTheGuidIsGoneAResultInASameNamedGroupStaysThere()
    {
        var index = new ClashRerunGroupIndex(new[] { Group("Zone"), Group("Zone"), Group("Other") }, new[] { Group("Zone") });

        Assert.Equal(1, index.Find(Group("Zone"), 1));
        Assert.Equal(0, index.Find(Group("Zone"), 2));
        Assert.Equal(0, index.Find(Group("Zone"), -1));
    }

    [Fact]
    public void ASurvivingGroupNeverAbsorbsALostGroupWithTheSameName()
    {
        var survivor = Group("Zone");
        var lost = Group("Zone");
        var index = new ClashRerunGroupIndex(new[] { survivor }, new[] { survivor, lost });

        Assert.Equal(0, index.Find(survivor, -1));
        Assert.Equal(-1, index.Find(lost, -1));
        Assert.Equal(-1, index.Find(lost, 0));
    }

    [Fact]
    public void ARenamedGroupIsFoundByGuidAndAnUnnamedOneIsNotGuessed()
    {
        var groups = new[] { Group("After"), new ClashRerunGroupIdentity(Guid.Empty, "") };
        var index = new ClashRerunGroupIndex(groups, groups);

        Assert.Equal(0, index.Find(new ClashRerunGroupIdentity(groups[0].Guid, "Before"), -1));
        Assert.Equal(-1, index.Find(Group(""), 1));
    }

    [Fact]
    public void TheHostUsesTheRules()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        var source = File.ReadAllText(Path.Combine(root!.FullName, "NavisHelper", "Agent", "Services", "ClashRunPreservationService.cs"));

        Assert.Contains("ClashRerunPreservationRules.ShouldRestoreStatus(", source, StringComparison.Ordinal);
        Assert.Contains("new ClashRerunGroupIndex(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("\" / \"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("RebuildGroup(", source, StringComparison.Ordinal);
    }

    private static ClashRerunGroupIdentity Group(string name) => new(Guid.NewGuid(), name);
}
