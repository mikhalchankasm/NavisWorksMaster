using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        var saved = new[] { Group("HVAC / Pipes"), Group("HVAC / Ducts") };
        var index = new ClashRerunGroupIndex(new[] { Group("HVAC / Steel"), Group("HVAC / Pipes"), Group("HVAC") }, saved);

        Assert.Equal(1, index.Find(saved[0]));
        Assert.Equal(-1, index.Find(saved[1]));
    }

    [Fact]
    public void SameNamedGroupsAreToldApartByGuid()
    {
        var first = Group("Zone");
        var second = Group("Zone");
        var index = new ClashRerunGroupIndex(new[] { second, first }, new[] { first, second });

        Assert.Equal(1, index.Find(first));
        Assert.Equal(0, index.Find(second));
    }

    [Fact]
    public void SameNamedGroupsRecreatedWithNewGuidsStaySeparate()
    {
        var saved = new[] { Group("Zone"), Group("Zone"), Group("Zone") };
        var index = new ClashRerunGroupIndex(new[] { Group("Zone"), Group("Other"), Group("Zone") }, saved);

        Assert.Equal(new[] { 0, 2, -1 }, saved.Select(index.Find));
    }

    [Fact]
    public void ASurvivingGroupNeverAbsorbsALostGroupWithTheSameName()
    {
        var survivor = Group("Zone");
        var lost = Group("Zone");
        var index = new ClashRerunGroupIndex(new[] { survivor }, new[] { lost, survivor });

        Assert.Equal(0, index.Find(survivor));
        Assert.Equal(-1, index.Find(lost));
    }

    [Fact]
    public void ARenamedGroupIsFoundByGuidAndAnUnnamedOneIsNotGuessed()
    {
        var renamed = Group("Before");
        var unnamed = Group("");
        var index = new ClashRerunGroupIndex(
            new[] { new ClashRerunGroupIdentity(renamed.Guid, "After"), Group("") }, new[] { renamed, unnamed });

        Assert.Equal(0, index.Find(renamed));
        Assert.Equal(-1, index.Find(unnamed));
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
        // Empty groups carry no result snapshot, so the groups are read on their own before the run.
        Assert.InRange(source.IndexOf("savedGroups = TopGroups(test)", StringComparison.Ordinal), 0,
            source.IndexOf("testsData.TestsRunTest(test)", StringComparison.Ordinal));
        Assert.DoesNotContain("\" / \"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("RebuildGroup(", source, StringComparison.Ordinal);
    }

    private static ClashRerunGroupIdentity Group(string name) => new(Guid.NewGuid(), name);
}
