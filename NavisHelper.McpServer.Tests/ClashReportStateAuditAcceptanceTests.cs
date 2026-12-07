using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #823 part B (post-2.31 audit Z02-01, Z02-02, Z02-04, Z02-06).
public sealed class ClashReportStateAuditAcceptanceTests
{
    // Z02-04: per item pair, rerun preservation matches as many results as possible within tolerance,
    // then the smallest total distance, instead of taking the nearest old result greedily.
    [Theory]
    [InlineData(new[] { 0.0, 8.0 }, new[] { 3.0, -5.0 }, new[] { 1, 0 })]
    [InlineData(new[] { 8.0, 0.0 }, new[] { -5.0, 3.0 }, new[] { 1, 0 })]
    [InlineData(new[] { 0.0 }, new[] { 50.0 }, new[] { -1 })]
    [InlineData(new[] { 0.0, 1.0 }, new[] { 1.0, 0.0 }, new[] { 1, 0 })]
    public void RerunMatching_MaximisesMatchesThenMinimisesDistance(double[] oldX, double[] newX, int[] expected)
    {
        var olds = oldX.Select(x => (RerunPoint?)new RerunPoint(x, 0, 0)).ToList();
        var news = newX.Select(x => (RerunPoint?)new RerunPoint(x, 0, 0)).ToList();

        var match = ClashRerunResultMatcher.Match(olds, news, maxDistance: 10);

        Assert.Equal(expected, match);
    }

    [Fact]
    public void RerunMatching_IsFastWhenNothingIsInTolerance()
    {
        var olds = new List<RerunPoint?> { new RerunPoint(0, 0, 0) };
        var news = Enumerable.Range(0, 2000).Select(i => (RerunPoint?)new RerunPoint(1000 + i, 0, 0)).ToList();
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var match = ClashRerunResultMatcher.Match(olds, news, maxDistance: 10);

        Assert.All(match, index => Assert.Equal(-1, index));
        Assert.True(watch.ElapsedMilliseconds < 2000, "took " + watch.ElapsedMilliseconds + " ms");
    }

    [Fact]
    public void RerunMatching_PairsCentrelessResultsOnlyWithEachOther()
    {
        var olds = new List<RerunPoint?> { null, new RerunPoint(0, 0, 0) };
        var news = new List<RerunPoint?> { new RerunPoint(0, 0, 1), null };

        Assert.Equal(new[] { 1, 0 }, ClashRerunResultMatcher.Match(olds, news, maxDistance: 10));
    }

    [Fact]
    public void RerunPreservation_UsesTheMatcher()
    {
        var source = Read("NavisHelper", "Agent", "Services", "ClashRunPreservationService.cs");

        Assert.Contains("ClashRerunResultMatcher.Match(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("FindNearestSnapshot(", source, StringComparison.Ordinal);
    }

    // Z02-02: append refuses an output folder written for a different report scope.
    [Fact]
    public void ScopeKey_IgnoresOrderAndCaseButNotTheScope()
    {
        var a = new ClashGenerateReportRequest { TestNames = { "B", "a" }, StatusFilters = { "New" } };
        var b = new ClashGenerateReportRequest { TestNames = { "A", "b" }, StatusFilters = { "new" } };
        var otherTests = new ClashGenerateReportRequest { TestNames = { "A", "C" }, StatusFilters = { "New" } };
        var otherStatus = new ClashGenerateReportRequest { TestNames = { "A", "B" }, StatusFilters = { "Active" } };

        Assert.Equal(ClashReportScopeKey.Build(a), ClashReportScopeKey.Build(b));
        Assert.NotEqual(ClashReportScopeKey.Build(a), ClashReportScopeKey.Build(otherTests));
        Assert.NotEqual(ClashReportScopeKey.Build(a), ClashReportScopeKey.Build(otherStatus));
        var implicitDefault = new ClashGenerateReportRequest { TestNames = { "A" } };
        var explicitDefault = new ClashGenerateReportRequest { TestNames = { "A" }, StatusFilters = { "New", "Active" } };
        Assert.Equal(ClashReportScopeKey.Build(implicitDefault), ClashReportScopeKey.Build(explicitDefault));
        var groupOff = new ClashGenerateReportRequest { TestNames = { "A" }, GroupMode = "off" };
        var groupNone = new ClashGenerateReportRequest { TestNames = { "A" }, GroupMode = "none" };
        Assert.Equal(ClashReportScopeKey.Build(groupOff), ClashReportScopeKey.Build(groupNone));
        Assert.Equal(ClashReportScopeKey.Build(groupNone), ClashReportScopeKey.Build(implicitDefault));
    }

    [Fact]
    public void Append_ComparesTheScopeKey()
    {
        var service = Read("NavisHelper", "Agent", "Services", "ClashReportService.cs");

        Assert.Contains("ClashReportScopeKey.Build(", service, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"previousReportError\s*=\s*""[^""]*different report scope"), service);
        Assert.NotNull(typeof(ClashGenerateReportResponse).GetProperty("ScopeKey"));
    }

    // Z02-01: an item is recorded for reset before its temporary overrides, so a failing setter cannot strand a colour.
    [Fact]
    public void SnapshotImport_RecordsAnItemBeforeOverridingIt()
    {
        var source = Read("NavisHelper", "Agent", "Services", "SavedViewpointTransferService.cs");
        var loop = source.IndexOf("CapturePriorTemporaryMaterial(item, priorMaterials);", StringComparison.Ordinal);
        Assert.True(loop > 0, "material loop not found");
        var body = source.Substring(loop, 900);

        var added = body.IndexOf("coloredItems.Add(item);", StringComparison.Ordinal);
        var color = body.IndexOf("OverrideTemporaryColor(", StringComparison.Ordinal);
        Assert.True(added > 0 && added < color, "coloredItems.Add must precede the overrides");
        Assert.Matches(new Regex(@"OverrideTemporaryTransparency\(single,\s*Math\.(Max|Min)\("), body);
    }

    // Z02-06: a view whose redlines were all filtered out is not counted as having redlines applied.
    [Fact]
    public void SnapshotImport_CountsOnlyKeptRedlines()
    {
        var sanitizer = Read("NavisHelper", "Core", "RedlineJsonSanitizer.cs");
        Assert.Matches(new Regex(@"public static int SetSupportedRedlines\("), sanitizer);

        var source = Read("NavisHelper", "Agent", "Services", "SavedViewpointTransferService.cs");
        Assert.DoesNotContain("if (hasRedlines && canUseActiveView) response.RedlinesAppliedCount++;", source, StringComparison.Ordinal);
    }

    private static string Read(params string[] parts)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return File.ReadAllText(Path.Combine(new[] { root!.FullName }.Concat(parts).ToArray()));
    }
}
