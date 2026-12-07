using System;
using System.Collections.Generic;
using System.Linq;
using NavisHelper.Agent.Contracts;
using Newtonsoft.Json;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashReportStateMatchingTests
{
    [Fact]
    public void Matcher_AgreesWithExhaustiveSearchForSmallThreeDimensionalGroups()
    {
        var random = new Random(823);
        for (var trial = 0; trial < 100; trial++)
        {
            var olds = Points(random, random.Next(6));
            var news = Points(random, random.Next(6));
            var matches = ClashRerunResultMatcher.Match(olds, news, 5);
            var indices = matches.Where(index => index >= 0).ToList();
            Assert.Equal(news.Count, matches.Length);
            Assert.Equal(indices.Count, indices.Distinct().Count());
            var actualDistance = 0.0;
            for (var i = 0; i < matches.Length; i++)
            {
                if (matches[i] < 0) continue;
                Assert.InRange(matches[i], 0, olds.Count - 1);
                var distance = Distance(news[i], olds[matches[i]]);
                Assert.InRange(distance, 0, 5);
                actualDistance += distance;
            }
            var bestCount = -1;
            var bestDistance = double.PositiveInfinity;
            Search(olds, news, 0, new bool[olds.Count], 0, 0, ref bestCount, ref bestDistance);
            Assert.Equal(bestCount, indices.Count);
            Assert.Equal(bestDistance, actualDistance, 9);
        }
    }

    [Fact]
    public void Matcher_HandlesZeroToleranceAndInclusiveDistanceBoundary()
    {
        var olds = new RerunPoint?[] { null, new RerunPoint(0, 0, 0) };
        var news = new RerunPoint?[] { new RerunPoint(3, 4, 0), null, new RerunPoint(0, 0, 0) };
        Assert.Equal(new[] { -1, 0, 1 }, ClashRerunResultMatcher.Match(olds, news, 0));
        Assert.Equal(new[] { 0 }, ClashRerunResultMatcher.Match(new[] { olds[1] }, new[] { news[0] }, 5));
    }

    [Fact]
    public void Matcher_IsExactForSixtyFourResults()
    {
        var olds = Enumerable.Range(0, 64).Select(i => (RerunPoint?)new RerunPoint(i, i, i)).ToList();
        var news = olds.AsEnumerable().Reverse().ToList();
        Assert.Equal(Enumerable.Range(0, 64).Reverse(), ClashRerunResultMatcher.Match(olds, news, 1000));
    }

    [Fact]
    public void ScopeKey_CoversEveryScopeFieldAndIgnoresPagingAndRendering()
    {
        var baseline = ClashReportScopeKey.Build(new ClashGenerateReportRequest());
        var changes = new ClashGenerateReportRequest[]
        {
            new() { TestName = "A" }, new() { StatusFilters = { "New" } },
            new() { IncludeAllStatuses = true }, new() { Dedupe = true },
            new() { ExcludeItemNameContains = { "pipe" } }, new() { GroupMode = "spatial" },
        };
        foreach (var change in changes)
            Assert.NotEqual(baseline, ClashReportScopeKey.Build(change));
        Assert.Equal(baseline, ClashReportScopeKey.Build(new ClashGenerateReportRequest
        {
            IncludeAllStatuses = false, Dedupe = false, GroupMode = "NONE",
            ResultOffset = 100, Limit = 5, Append = true, OutputDirectory = "another", CaptureScreenshots = false,
        }));
    }

    [Fact]
    public void ScopeKey_NormalizesSetsAndCannotConfuseDelimitersWithValues()
    {
        var first = new ClashGenerateReportRequest { TestName = "a", TestNames = { "B", "a" }, ExcludeItemNameContains = { "PIPE", "duct" } };
        var second = new ClashGenerateReportRequest { TestNames = { "b", "A" }, ExcludeItemNameContains = { "Duct", "pipe", "pipe" } };
        Assert.Equal(ClashReportScopeKey.Build(first), ClashReportScopeKey.Build(second));
        Assert.NotEqual(ClashReportScopeKey.Build(new() { TestName = "A|B" }), ClashReportScopeKey.Build(new() { TestNames = { "A", "B" } }));
    }

    [Fact]
    public void ScopeKey_RoundTripsInManifestAndIsAbsentInLegacyManifest()
    {
        var response = new ClashGenerateReportResponse { ScopeKey = ClashReportScopeKey.Build(new()) };
        Assert.Equal(response.ScopeKey, JsonConvert.DeserializeObject<ClashGenerateReportResponse>(JsonConvert.SerializeObject(response))!.ScopeKey);
        Assert.Null(JsonConvert.DeserializeObject<ClashGenerateReportResponse>("{}")!.ScopeKey);
    }

    [Theory]
    [InlineData("spatial", "SPATIAL")]
    [InlineData("hybrid", "mixed")]
    [InlineData("none", "off")]
    [InlineData("object_pair", "object_pair")]
    public void ResolvedScope_NormalizesDefaultsAndAliases(string mode, string alias)
    {
        var ids = new[] { Guid.Parse("10000000-0000-4000-8000-000000000001") };
        var first = new ClashGenerateReportRequest { GroupMode = mode };
        var next = new ClashGenerateReportRequest { GroupMode = alias, ClusterDistanceMm = 300, StatusFilters = { "Active", "New" } };
        Assert.Equal(ClashReportScopeKey.Build(first, "model", ids), ClashReportScopeKey.Build(next, "model", ids));
        if (mode == "none" || mode == "object_pair")
        {
            next.ClusterDistanceMm = 500;
            Assert.Equal(ClashReportScopeKey.Build(first, "model", ids), ClashReportScopeKey.Build(next, "model", ids));
        }
    }

    [Fact]
    public void ResolvedScope_RejectsUnverifiableIdentity()
    {
        Assert.Throws<ArgumentException>(() => ClashReportScopeKey.Build(new(), "", Array.Empty<Guid>()));
        Assert.Throws<ArgumentException>(() => ClashReportScopeKey.Build(new(), "model", new[] { Guid.Empty }));
    }

    private static List<RerunPoint?> Points(Random random, int count)
    {
        return Enumerable.Range(0, count).Select(_ => random.Next(5) == 0
            ? (RerunPoint?)null : new RerunPoint(random.Next(8), random.Next(8), random.Next(8))).ToList();
    }

    private static double Distance(RerunPoint? first, RerunPoint? second)
    {
        if (!first.HasValue || !second.HasValue)
            return first.HasValue == second.HasValue ? 0 : double.PositiveInfinity;
        return Math.Sqrt(Math.Pow(first.Value.X - second.Value.X, 2)
            + Math.Pow(first.Value.Y - second.Value.Y, 2) + Math.Pow(first.Value.Z - second.Value.Z, 2));
    }

    private static void Search(IReadOnlyList<RerunPoint?> olds, IReadOnlyList<RerunPoint?> news, int index,
        bool[] used, int count, double total, ref int bestCount, ref double bestDistance)
    {
        if (index == news.Count)
        {
            if (count > bestCount || (count == bestCount && total < bestDistance))
            {
                bestCount = count;
                bestDistance = total;
            }
            return;
        }
        Search(olds, news, index + 1, used, count, total, ref bestCount, ref bestDistance);
        for (var i = 0; i < olds.Count; i++)
        {
            var distance = Distance(olds[i], news[index]);
            if (used[i] || distance > 5) continue;
            used[i] = true;
            Search(olds, news, index + 1, used, count + 1, total + distance, ref bestCount, ref bestDistance);
            used[i] = false;
        }
    }
}
