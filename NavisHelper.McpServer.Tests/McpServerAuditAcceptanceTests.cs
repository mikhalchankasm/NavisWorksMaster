using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #825 part A (post-2.31 audit Z06-01, Z06-03, Z06-04).
public sealed class McpServerAuditAcceptanceTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), "nh-i825-" + Guid.NewGuid().ToString("N"));

    public McpServerAuditAcceptanceTests() => Directory.CreateDirectory(_tempDirectory);

    public void Dispose()
    {
        try { Directory.Delete(_tempDirectory, true); } catch (IOException) { }
    }

    // Z06-01: the three snapshot exports carry the host's "truncated" flag, so a cut package can be refused.
    [Theory]
    [InlineData(typeof(SavedViewpointsSnapshotExportResponse))]
    [InlineData(typeof(SelectionSetsSnapshotExportResponse))]
    [InlineData(typeof(ClashTestsSnapshotExportResponse))]
    public void SnapshotExports_CarryTheTruncatedFlag(Type response)
    {
        var property = response.GetProperty("Truncated");

        Assert.NotNull(property);
        Assert.Equal(typeof(bool), property!.PropertyType);
    }

    // Z06-01: every host snapshot export is checked before the package is written or imported.
    [Fact]
    public void TransferTools_RefuseATruncatedPackage()
    {
        var source = Read("NavisHelper.McpServer", "Tools", "NavisworksTransferTools.cs");
        var exports = Regex.Matches(source, @"SnapshotExportAsync\(").Count;

        Assert.True(exports >= 4, "expected the four host snapshot exports");
        Assert.Equal(exports, Regex.Matches(source, @"ThrowIfTruncatedPackage\(").Count - 1);
        Assert.Matches(@"static void ThrowIfTruncatedPackage\(", source);

        var guard = typeof(NavisHelper.McpServer.Tools.NavisworksTransferTools).GetMethod(
            "ThrowIfTruncatedPackage", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        guard.Invoke(null, new object[] { false, "Saved viewpoints" });
        var refused = Assert.Throws<System.Reflection.TargetInvocationException>(() => guard.Invoke(null, new object[] { true, "Saved viewpoints" }));
        Assert.IsType<InvalidOperationException>(refused.InnerException);
    }

    // Z06-03: a background host call may not ask for more time than the host grants.
    [Theory]
    [InlineData("NavisworksClashReportTools.cs")]
    [InlineData("NavisworksClashResultTools.cs")]
    [InlineData("NavisworksClashTestTools.cs")]
    [InlineData("NavisworksClashTransferTools.cs")]
    [InlineData("NavisworksSubtreeBoundingBoxTools.cs")]
    public void BackgroundTimeouts_FitTheHostClamp(string file)
    {
        var source = Read("NavisHelper.McpServer", "Tools", file);
        var declaration = Regex.Match(source, @"BackgroundHostTimeoutMs\s*=\s*([^;]+);");

        Assert.True(declaration.Success, "BackgroundHostTimeoutMs not found");
        Assert.Equal("ProtocolConstants.MaximumHostRequestTimeoutMilliseconds", declaration.Groups[1].Value.Trim());
    }

    // Z06-03: the contract states the timeout the host actually applies.
    [Fact]
    public void Contract_StatesTheRealBackgroundTimeout()
    {
        var contract = Read("docs", "MCP_TOOL_CONTRACTS.md");

        Assert.DoesNotContain("with a 30-minute timeout", contract, StringComparison.Ordinal);
        Assert.Contains("10-minute", contract, StringComparison.Ordinal);
    }

    // Z06-04: just after UTC midnight the recent calls still include yesterday's lines, oldest first.
    [Fact]
    public void RecentCalls_ContinueIntoThePreviousDay()
    {
        var today = DateTime.UtcNow.Date;
        File.WriteAllLines(LogPath(today.AddDays(-1)), new[] { "{\"n\":1}", "{\"n\":2}", "{\"n\":3}" });
        File.WriteAllLines(LogPath(today), new[] { "{\"n\":4}" });

        var recent = new McpCallLogger(_tempDirectory).GetRecentCalls(4, today);

        Assert.Equal(4, recent.ReturnedLineCount);
        Assert.Equal(new[] { "{\"n\":1}", "{\"n\":2}", "{\"n\":3}", "{\"n\":4}" }, recent.Lines);
    }

    [Fact]
    public void RecentCalls_StopWhenEnoughLinesAreFound()
    {
        var today = DateTime.UtcNow.Date;
        File.WriteAllLines(LogPath(today.AddDays(-1)), new[] { "{\"n\":1}" });
        File.WriteAllLines(LogPath(today), new[] { "{\"n\":2}", "{\"n\":3}" });

        var recent = new McpCallLogger(_tempDirectory).GetRecentCalls(2, today);

        Assert.Equal(new[] { "{\"n\":2}", "{\"n\":3}" }, recent.Lines);
    }

    private string LogPath(DateTime dateUtc) =>
        Path.Combine(_tempDirectory, "mcp-calls-" + dateUtc.ToString("yyyyMMdd") + ".jsonl");

    private static string Read(params string[] parts)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return File.ReadAllText(Path.Combine(new[] { root!.FullName }.Concat(parts).ToArray()));
    }
}
