using System.Text.Json;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Regression tests for correctness fixes in NavisHelper.Contracts; each fails on the code before the fix.
public sealed class ContractsCorrectnessFixesTests
{
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(10);

    [Fact]
    public void CreateLimitPage_OffsetNearIntMax_DoesNotOverflowIntoEndlessPaging()
    {
        var page = ClashResultPagingHelper.CreateLimitPage(offset: int.MaxValue - 5, limit: 10, totalCount: int.MaxValue);

        Assert.Equal(5, page.ReturnedCount);
        Assert.Equal(int.MaxValue, page.NextOffset);
        Assert.False(page.HasMore);
    }

    [Fact]
    public void CreateReturnedPage_OffsetNearIntMax_ClampsNextOffset()
    {
        var page = ClashResultPagingHelper.CreateReturnedPage(
            offset: int.MaxValue - 2, limit: 10, totalCount: int.MaxValue, returnedCount: 10, forceHasMore: false);

        Assert.Equal(int.MaxValue, page.NextOffset);
        Assert.False(page.HasMore);
    }

    [Fact]
    public void HostRequestDeadline_DisposingInnerScopeTwice_KeepsOuterScope()
    {
        var outer = HostRequestDeadline.Begin(1000, () => 0L);
        try
        {
            var outerDeadline = HostRequestDeadline.Current;
            var inner = HostRequestDeadline.Begin(500, () => 0L);
            Assert.NotSame(outerDeadline, HostRequestDeadline.Current);

            inner.Dispose();
            inner.Dispose();

            Assert.Same(outerDeadline, HostRequestDeadline.Current);
        }
        finally
        {
            outer.Dispose();
        }

        Assert.Null(HostRequestDeadline.Current);
    }

    [Fact]
    public async Task MatchesPattern_RegexTimeout_IsNonMatchInsteadOfThrowing()
    {
        var text = new string('a', 5000) + "!";

        var matched = await RunWithHangGuard(
            () => ClashRuleGroupingEngine.MatchesPattern(text, "regex:^(a|aa)+$"),
            "the regex: pattern must stop at its match timeout");

        Assert.False(matched);
        Assert.True(ClashRuleGroupingEngine.MatchesPattern("PIPE-100", "regex:^pipe-\\d+$"));
    }

    [Fact]
    public void FormatGroupName_DoesNotRewriteTokensInsideSubstitutedValues()
    {
        var group = Group("T{x}{count}{index}", "A{item2}", "B");

        var name = ClashRuleGroupingEngine.FormatGroupName("{index:000}_{testName}_{item1}_{item2}_{count}", group);

        Assert.Equal("007_T{x}{count}{index}_A{item2}_B_2", name);
    }

    [Fact]
    public void FormatGroupName_KeepsOutputForOrdinaryNames()
    {
        var group = Group("Pipes vs Steel", "PIPE-1", "BEAM-2");

        var name = ClashRuleGroupingEngine.FormatGroupName(
            "{INDEX:0000} {index} {testName} {count} {depthMm} {item1} {item2} {x} {y} {z} {unknown} {count:x} {index:} ",
            group);

        Assert.Equal("0007 7 Pipes vs Steel 2 12.3 PIPE-1 BEAM-2 1.5 -2 3 {unknown} {count:x} {index:}", name);
        Assert.Equal("0007_Pipes vs Steel", ClashRuleGroupingEngine.FormatGroupName(null, group));
    }

    [Fact]
    public void BuildNativeText_EscapesEveryControlCharacterInLabels()
    {
        var label = "A\u0001B\u001fC\b\f\"\\\r\n\tZ";
        var item = new ElevationProjectedItem { TopX = 0, TopY = 0, BaseX = 0, BaseY = -1, Label = label };

        var result = ElevationRedlineBuilder.BuildNativeText(ElevationRedlineBuilder.LabelMode, new[] { item }, 0.01, 0.01);

        Assert.Contains("A\\u0001B\\u001fC\\u0008\\u000c\\\"\\\\\\r\\n\\tZ", result.Json);
        using var json = JsonDocument.Parse(result.Json);
        var text = Assert.Single(
            json.RootElement.GetProperty("Values").EnumerateArray(),
            value => value.GetProperty("Type").GetString() == "RedlineText");
        Assert.Equal(label, text.GetProperty("Text").GetString());
    }

    [Fact]
    public async Task ClusterBuilder_TinyDistanceFarFromOrigin_UsesDistinctCellsAndStaysLinear()
    {
        // x / 1e-6 is about 1e12 here: an int cell cast saturates and puts every point in one cell (O(n^2)).
        var points = Enumerable.Range(0, 100000)
            .Select(i => new ClashClusterPoint(1000000.0 + i, 0, 0))
            .ToList();

        var clusters = await RunWithHangGuard(
            () => ClashClusterBuilder.Build(points, ClashClusterKeyHelper.ModeSpatial, 0.000001, p => "k", p => p),
            "spatial clustering must not degrade to a pairwise scan");

        Assert.Equal(points.Count, clusters.Count);
        Assert.All(clusters, cluster => Assert.Single(cluster));
    }

    [Fact]
    public void ClusterBuilder_TinyDistance_StillLinksPointsWithinDistance()
    {
        var points = new[]
        {
            new ClashClusterPoint(1000000.0, 0, 0),
            new ClashClusterPoint(1000000.0000005, 0, 0),
            new ClashClusterPoint(1000001.0, 0, 0),
        };

        var clusters = ClashClusterBuilder.Build(points, ClashClusterKeyHelper.ModeSpatial, 0.000001, p => "k", p => p);

        Assert.Equal(new[] { 2, 1 }, clusters.Select(cluster => cluster.Count).ToArray());
    }

    [Fact]
    public async Task FormatGroupName_ExpandsTokensInsideUnknownBracesAndStaysLinear()
    {
        var group = Group("T", "A", "B");
        Assert.Equal("{total:2}", ClashRuleGroupingEngine.FormatGroupName("{total:{count}}", group));

        var unclosed = string.Concat(Enumerable.Repeat("{a:", 20000));
        var name = await RunWithHangGuard(
            () => ClashRuleGroupingEngine.FormatGroupName(unclosed, group),
            "unclosed format fragments must not make the token scan quadratic");
        Assert.Equal(unclosed, name);
    }

    private static async Task<T> RunWithHangGuard<T>(Func<T> action, string message)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var task = Task.Run(action, cancellationToken);
        var completed = await Task.WhenAny(task, Task.Delay(HangGuard, cancellationToken));
        Assert.True(ReferenceEquals(task, completed), message);
        return await task;
    }

    private static ClashRulePlanGroupInternal Group(string testName, string item1, string item2)
    {
        var group = new ClashRulePlanGroupInternal
        {
            SequenceIndex = 7,
            TestName = testName,
            MaxDepthMm = 12.345,
            PrimaryItem1 = item1,
            PrimaryItem2 = item2,
            Centroid = new Point3Info { X = 1.5, Y = -2, Z = 3 },
        };
        group.RowIndices.Add(0);
        group.RowIndices.Add(1);
        return group;
    }
}
