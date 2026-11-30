using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashTestSummaryMetricsTests
{
    [Fact]
    public void RecordDistanceMm_TracksLargestPenetrationDepthAndIgnoresPositiveClearances()
    {
        var summary = new ClashTestSummary();
        ClashTestSummaryMetricsHelper.InitializeSummaryMetrics(summary);

        Assert.Equal(0, summary.GroupCount);
        Assert.Equal(0, summary.UngroupedCount);
        Assert.Equal(0.0, summary.MaxDepthMm);

        ClashTestSummaryMetricsHelper.RecordDistanceMm(summary, 25.0);
        Assert.Equal(0.0, summary.MaxDepthMm);

        ClashTestSummaryMetricsHelper.RecordDistanceMm(summary, -42.1256);
        Assert.Equal(42.126, summary.MaxDepthMm);

        ClashTestSummaryMetricsHelper.RecordDistanceMm(summary, -12.5);
        Assert.Equal(42.126, summary.MaxDepthMm);

        ClashTestSummaryMetricsHelper.RecordDistanceMm(summary, -310.75);
        Assert.Equal(310.75, summary.MaxDepthMm);

        ClashTestSummaryMetricsHelper.RecordDistanceMm(summary, double.NaN);
        Assert.Equal(310.75, summary.MaxDepthMm);
    }

    [Fact]
    public void AccumulateClashResults_SkipsStatusReadsWhenFastTotalOnlyMode()
    {
        var root = RepositoryPaths.Root;
        var reportSupport = File.ReadAllText(Path.Combine(root, "NavisHelper", "Agent", "Services", "DocumentCommandService.Clash.ReportSupport.cs"));

        Assert.Contains("if (includeStatusCounts)", reportSupport, StringComparison.Ordinal);
        Assert.Contains("if (includeSummaryMetrics)", reportSupport, StringComparison.Ordinal);
        Assert.Contains("ClashTestSummaryMetricsHelper.RecordDistanceMm", reportSupport, StringComparison.Ordinal);
    }
}
