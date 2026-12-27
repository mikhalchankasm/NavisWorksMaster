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

        Assert.Equal(1, ClashRerunPreservationRules.FindSavedGroup(Guid.Empty, "HVAC / Pipes", groups));
        Assert.Equal(1, ClashRerunPreservationRules.FindSavedGroup(groups[1].Guid, "HVAC / Pipes", groups));
        Assert.Equal(-1, ClashRerunPreservationRules.FindSavedGroup(Guid.NewGuid(), "HVAC / Ducts", groups));
    }

    [Fact]
    public void SameNamedGroupsAreToldApartByGuid()
    {
        var groups = new[] { Group("Zone"), Group("Zone") };

        Assert.Equal(1, ClashRerunPreservationRules.FindSavedGroup(groups[1].Guid, "Zone", groups));
        Assert.Equal(0, ClashRerunPreservationRules.FindSavedGroup(Guid.NewGuid(), "Zone", groups));
    }

    [Fact]
    public void ARenamedGroupIsFoundByGuidAndAnUnnamedOneIsNotGuessed()
    {
        var groups = new[] { Group("After"), Group("") };

        Assert.Equal(0, ClashRerunPreservationRules.FindSavedGroup(groups[0].Guid, "Before", groups));
        Assert.Equal(-1, ClashRerunPreservationRules.FindSavedGroup(Guid.Empty, "", groups));
    }

    [Fact]
    public void TheHostUsesTheRules()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        var source = File.ReadAllText(Path.Combine(root!.FullName, "NavisHelper", "Agent", "Services", "ClashRunPreservationService.cs"));

        Assert.Contains("ClashRerunPreservationRules.ShouldRestoreStatus(", source, StringComparison.Ordinal);
        Assert.Contains("ClashRerunPreservationRules.FindSavedGroup(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("\" / \"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("RebuildGroup(", source, StringComparison.Ordinal);
    }

    private static ClashRerunGroupIdentity Group(string name) => new(Guid.NewGuid(), name);
}
