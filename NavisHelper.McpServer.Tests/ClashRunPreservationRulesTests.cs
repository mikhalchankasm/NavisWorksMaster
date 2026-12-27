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

    [Theory]
    [InlineData("New", false, true)]
    [InlineData("Active", false, true)]
    [InlineData("Resolved", false, false)]
    [InlineData("New", true, true)]
    [InlineData("Active", true, false)]
    [InlineData("Reviewed", true, false)]
    [InlineData("Approved", true, false)]
    [InlineData("Resolved", true, false)]
    public void AnIgnoreRuleApprovesOpenResultsAndOnesThatCameBack(string status, bool alreadyIgnored, bool expected) =>
        Assert.Equal(expected, ClashRerunPreservationRules.ShouldApplyIgnoreRule(status, alreadyIgnored));

    [Theory]
    [InlineData("mine", "mine|resolved", "mine", "mine|resolved")]
    [InlineData("mine", "resolved", "mine", "mine|resolved")]
    [InlineData("mine|resolved", "mine|resolved", "mine|resolved", "mine|resolved")]
    [InlineData("mine", "neighbour|resolved", "mine|neighbour", "mine|resolved")]
    [InlineData("mine", "", "mine", "mine")]
    public void ACommentTheRunAddedFollowsTheSavedOnes(string saved, string current, string savedInTest, string expected) =>
        Assert.Equal(Comments(expected), ClashRerunPreservationRules.CommentsAfterRun(
            Comments(saved), Comments(current), new HashSet<ClashRerunCommentKey>(Comments(savedInTest).Select(Key)), Key));

    [Fact]
    public void TheSameNoteOfALaterRunIsAnotherComment()
    {
        var first = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var note = new ClashRerunCommentKey("resolved", "user", first);

        Assert.Equal(note, new ClashRerunCommentKey("resolved", "user", first.AddMilliseconds(400)));
        Assert.NotEqual(note, new ClashRerunCommentKey("resolved", "user", first.AddSeconds(1)));
        Assert.NotEqual(note, new ClashRerunCommentKey("resolved", "other", first));
        Assert.NotEqual(note, new ClashRerunCommentKey("mine", "user", first));
    }

    private static string[] Comments(string names) => names.Split('|', StringSplitOptions.RemoveEmptyEntries);

    private static ClashRerunCommentKey Key(string name) => new(name, "user", default);

    [Fact]
    public void GroupNamesWithASeparatorStayWhole() => Assert.Equal(new[] { 1, -1 }, Pair(
        new[] { Group("HVAC / Pipes"), Group("HVAC / Ducts") },
        new[] { Group("HVAC / Steel"), Group("HVAC / Pipes"), Group("HVAC") }));

    [Fact]
    public void SameNamedGroupsAreToldApartByGuid()
    {
        var first = Group("Zone");
        var second = Group("Zone");
        Assert.Equal(new[] { 1, 0 }, Pair(new[] { first, second }, new[] { second, first }));
    }

    [Fact]
    public void SameNamedGroupsRecreatedWithNewGuidsStaySeparate() => Assert.Equal(new[] { 0, 2, -1 }, Pair(
        new[] { Group("Zone"), Group("Zone"), Group("Zone") }, new[] { Group("Zone"), Group("Other"), Group("Zone") }));

    [Fact]
    public void GroupsWithoutAGuidStaySeparateToo()
    {
        var unidentified = new ClashRerunGroupIdentity(Guid.Empty, "Zone");
        Assert.Equal(new[] { 0, -1 }, Pair(new[] { unidentified, unidentified }, new[] { unidentified }));
    }

    [Fact]
    public void ASurvivingGroupNeverAbsorbsALostGroupWithTheSameName()
    {
        var survivor = Group("Zone");
        Assert.Equal(new[] { -1, 0 }, Pair(new[] { Group("Zone"), survivor }, new[] { survivor }));
    }

    [Fact]
    public void ANewGroupBelongsToTheSavedGroupWhoseResultsItHolds()
    {
        var saved = new[] { Group("Zone"), Group("Zone"), Group("Zone") };
        var current = new[] { Group("Zone"), Group("Zone") };
        // The first group was empty; two results of the third are in the first new group, one of the second as well.
        var index = new ClashRerunGroupIndex(saved, current, new[]
        {
            new ClashRerunPlacement(1, 0), new ClashRerunPlacement(2, 0), new ClashRerunPlacement(2, 0), new ClashRerunPlacement(1, -1),
        });

        Assert.Equal(new[] { -1, 1, 0 }, new[] { index.Find(0), index.Find(1), index.Find(2) });
    }

    [Fact]
    public void ARenamedGroupIsFoundByGuidAndAnUnnamedOneIsNotGuessed()
    {
        var renamed = Group("Before");
        Assert.Equal(new[] { 0, -1 }, Pair(
            new[] { renamed, Group("") }, new[] { new ClashRerunGroupIdentity(renamed.Guid, "After"), Group("") }));
    }

    // One result per saved group, left outside every group by the rerun.
    private static int[] Pair(ClashRerunGroupIdentity[] saved, ClashRerunGroupIdentity[] current)
    {
        var index = new ClashRerunGroupIndex(saved, current, saved.Select((_, i) => new ClashRerunPlacement(i, -1)));
        return saved.Select((_, i) => index.Find(i)).ToArray();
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
        Assert.Contains("ClashRerunPreservationRules.CommentsAfterRun(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("\" / \"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("RebuildGroup(", source, StringComparison.Ordinal);
        // Ignore rules run right after the rerun and must not approve what Navisworks has just resolved.
        Assert.Contains("ClashRerunPreservationRules.ShouldApplyIgnoreRule(", File.ReadAllText(Path.Combine(
            root.FullName, "NavisHelper", "Agent", "Services", "ClashIgnoreRuleStore.cs")), StringComparison.Ordinal);
    }

    private static ClashRerunGroupIdentity Group(string name) => new(Guid.NewGuid(), name);
}
