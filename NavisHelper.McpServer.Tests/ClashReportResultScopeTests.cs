using System;
using System.Collections.Generic;
using NavisHelper.Agent.Contracts;
using Newtonsoft.Json;
using Xunit;
using ResultScopeRow = (int TestIndex, int ResultIndex, System.Guid ResultId, string Status);

namespace NavisHelper.McpServer.Tests;

public sealed class ClashReportResultScopeTests
{
    private static readonly Guid FirstResult = new("10000000-0000-4000-8000-000000000001");
    private static readonly Guid SecondResult = new("10000000-0000-4000-8000-000000000002");
    private static readonly Guid ThirdResult = new("10000000-0000-4000-8000-000000000003");

    [Fact]
    public void UnchangedScope_AllowsContinuationAfterManifestRoundTrip()
    {
        var previous = new ClashGenerateReportResponse
        {
            ResultScopeFingerprint = Build((1, 1, FirstResult, "New"), (1, 2, SecondResult, "Active")),
            NextResultOffset = 1,
        };
        var manifest = JsonConvert.DeserializeObject<ClashGenerateReportResponse>(JsonConvert.SerializeObject(previous))!;
        var current = Build((1, 1, FirstResult, "New"), (1, 2, SecondResult, "Active"));

        Assert.False(string.IsNullOrWhiteSpace(current));
        Assert.Equal(current, manifest.ResultScopeFingerprint);
        Assert.Null(ClashReportScopeKey.GetResultFingerprintError(manifest.ResultScopeFingerprint, current));
    }

    [Fact]
    public void ReplacementWithTheSameCountAndStatuses_RefusesContinuation()
    {
        var previous = Build((1, 1, FirstResult, "New"), (1, 2, SecondResult, "New"));
        var current = Build((1, 1, FirstResult, "New"), (1, 2, ThirdResult, "New"));

        AssertScopeChanged(previous, current);
    }

    [Fact]
    public void SwappedEligibleStatusesWithTheSameStatusCounts_RefuseContinuation()
    {
        var previous = Build((1, 1, FirstResult, "New"), (1, 2, SecondResult, "Active"));
        var current = Build((1, 1, FirstResult, "Active"), (1, 2, SecondResult, "New"));

        AssertScopeChanged(previous, current);
    }

    [Fact]
    public void ReorderingTheSameResults_RefusesContinuation()
    {
        ResultScopeRow first = (1, 1, FirstResult, "New");
        ResultScopeRow second = (1, 2, SecondResult, "New");

        AssertScopeChanged(Build(first, second), Build(second, first));
    }

    [Theory]
    [InlineData("{\"ScopeKey\":\"v2|resolved\"}")]
    [InlineData("{\"ScopeKey\":\"v2|resolved\",\"ResultScopeFingerprint\":\"v999|unknown\"}")]
    public void UnverifiableManifest_RequiresRebuild(string json)
    {
        var manifest = JsonConvert.DeserializeObject<ClashGenerateReportResponse>(json)!;
        var current = Build((1, 1, FirstResult, "New"));

        Assert.Contains("resultOffset=0", ClashReportScopeKey.GetResultFingerprintError(manifest.ResultScopeFingerprint, current));
    }

    [Fact]
    public void MissingResultId_LeavesTheCurrentScopeUnverifiable()
    {
        var previous = Build((1, 1, FirstResult, "New"), (1, 2, SecondResult, "New"));
        var current = Build((1, 1, FirstResult, "New"), (1, 2, Guid.Empty, "New"));

        Assert.Null(current);
        Assert.Contains("resultOffset=0", ClashReportScopeKey.GetResultFingerprintError(previous, current));
    }

    [Fact]
    public void MalformedManifestFingerprint_RequiresRebuild()
    {
        var current = Build((1, 1, FirstResult, "New"));
        var error = ClashReportScopeKey.GetResultFingerprintError("v1|" + new string('Z', 64), current);

        Assert.Contains("no verifiable clash result fingerprint", error);
        Assert.Contains("resultOffset=0", error);
    }

    [Fact]
    public void CancellationDuringEnumeration_DoesNotProduceAPartialFingerprint()
    {
        var cancelled = false;

        Assert.Null(ClashReportScopeKey.BuildResultFingerprint(Rows(), () => cancelled));

        IEnumerable<ResultScopeRow> Rows()
        {
            yield return (1, 1, FirstResult, "New");
            cancelled = true;
            yield return (1, 2, SecondResult, "New");
        }
    }

    [Fact]
    public void CancelledEmptyScope_DoesNotProduceAFingerprint()
    {
        Assert.Null(ClashReportScopeKey.BuildResultFingerprint(Array.Empty<ResultScopeRow>(), () => true));
    }

    private static string Build(params ResultScopeRow[] rows) => ClashReportScopeKey.BuildResultFingerprint(rows);

    private static void AssertScopeChanged(string previous, string current)
    {
        Assert.False(string.IsNullOrWhiteSpace(previous));
        Assert.False(string.IsNullOrWhiteSpace(current));
        Assert.NotEqual(previous, current);
        var error = ClashReportScopeKey.GetResultFingerprintError(previous, current);
        Assert.Contains("eligible clash results or their statuses changed", error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("resultOffset=0", error);
    }
}
