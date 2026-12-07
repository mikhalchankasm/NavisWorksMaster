using System;
using System.IO;
using System.Linq;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class BcfReportSnapshotBoundaryTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nh-bcf-boundary-" + Guid.NewGuid().ToString("N"));

    public BcfReportSnapshotBoundaryTests() => Directory.CreateDirectory(folder);

    public void Dispose() => Directory.Delete(folder, true);

    [Fact]
    public void BudgetOverflowOmitsEveryLaterSnapshotWithoutReadingIt()
    {
        var calls = 0;
        var path = Path.Combine(folder, "report.bcf");
        var report = Report(4);

        Assert.True(ClashReportBcfExport.TryWrite(report, path, "test", DateTimeOffset.UtcNow,
            _ => ++calls == 1 ? new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0, 0xFF, 0xD9 } : new byte[] { 0xFF, 0xD8, 0xFF, 0, 0xFF, 0xD9 },
            out var warnings, maxSnapshotBytes: 10));

        Assert.Equal(2, calls);
        Assert.Equal("BCF: 3 snapshots omitted for the size budget.", Assert.Single(warnings));
        var read = BcfArchiveReader.Read(path);
        Assert.Empty(read.Warnings);
        Assert.Equal(4, read.Document.Topics.Count);
        Assert.Single(read.Document.Topics.Where(topic => topic.SnapshotPng != null));
    }

    [Theory]
    [InlineData(0, 0, 1)]
    [InlineData(7, 1, 0)]
    public void BudgetAllowsExactLimitAndAnEmptyBudget(long budget, int snapshots, int warningCount)
    {
        var path = Path.Combine(folder, "report.bcf");

        Assert.True(ClashReportBcfExport.TryWrite(Report(1), path, "test", DateTimeOffset.UtcNow,
            _ => new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0, 0xFF, 0xD9 }, out var warnings, maxSnapshotBytes: budget));

        Assert.Equal(warningCount, warnings.Count);
        Assert.Equal(snapshots, BcfArchiveReader.Read(path).Document.Topics.Count(topic => topic.SnapshotPng != null));
    }

    [Theory]
    [InlineData("images/sub/../photo.jpg")]
    [InlineData("IMAGES/photo.jpg")]
    public void SafePathsAreNormalizedWithoutRequiringAnExistingImage(string screenshotPath)
    {
        var report = Report(1);
        report.Items[0].ScreenshotPath = screenshotPath;
        string asked = null;

        Assert.True(ClashReportBcfExport.TryWrite(report, Path.Combine(folder, "report.bcf"), "test", DateTimeOffset.UtcNow,
            path => { asked = path; return new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0, 0xFF, 0xD9 }; }, out var warnings));

        Assert.Empty(warnings);
        Assert.Equal(Path.GetFullPath(Path.Combine(folder, screenshotPath)), asked);
    }

    [Theory]
    [InlineData("images-other/photo.jpg")]
    [InlineData("images/../images-other/photo.jpg")]
    [InlineData(null)]
    public void SiblingFoldersAndRootedPathsInsideImagesAreRejected(string screenshotPath)
    {
        var report = Report(1);
        report.Items[0].ScreenshotPath = screenshotPath ?? Path.Combine(folder, "images", "photo.jpg");
        var calls = 0;

        Assert.True(ClashReportBcfExport.TryWrite(report, Path.Combine(folder, "report.bcf"), "test", DateTimeOffset.UtcNow,
            _ => { calls++; return new byte[] { 0xFF, 0xD8, 0xFF }; }, out var warnings));

        Assert.Equal(0, calls);
        Assert.Contains("outside the report images folder", Assert.Single(warnings), StringComparison.Ordinal);
    }

    private static ClashGenerateReportResponse Report(int count) => new ClashGenerateReportResponse
    {
        MetresPerModelUnit = 0.001,
        Items = Enumerable.Range(1, count).Select(index => new ClashReportItem
        {
            ResultGuid = new Guid(index, 0, 0, new byte[8]).ToString(),
            ScreenshotCaptured = true,
            ScreenshotPath = "images/photo.jpg",
            Camera = new SavedViewpointTransferCamera
            {
                RotationD = 1, PositionZ = 5000, Projection = "perspective", HeightField = 0.8,
            },
        }).ToList(),
    };
}
