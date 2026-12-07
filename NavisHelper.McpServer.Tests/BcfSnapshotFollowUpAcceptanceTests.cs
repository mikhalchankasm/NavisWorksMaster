using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #810 (follow-up of #802): report.bcf snapshot edge cases.
public sealed class BcfSnapshotFollowUpAcceptanceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    // SOI, a complete SOF0 segment, an SOS segment, one byte of scan data, EOI.
    internal static readonly byte[] MinimalJpeg =
    {
        0xFF, 0xD8,
        0xFF, 0xC0, 0x00, 0x0B, 0x08, 0x00, 0x10, 0x00, 0x10, 0x01, 0x01, 0x11, 0x00,
        0xFF, 0xDA, 0x00, 0x08, 0x01, 0x01, 0x00, 0x00, 0x3F, 0x00,
        0x00,
        0xFF, 0xD9,
    };

    private readonly string folder = Path.Combine(Path.GetTempPath(), "nh-bcf-810-" + Guid.NewGuid().ToString("N"));

    public BcfSnapshotFollowUpAcceptanceTests() => Directory.CreateDirectory(Path.Combine(folder, "images"));

    public void Dispose() => Directory.Delete(folder, true);

    [Fact]
    public void Reader_AcceptsACompleteJpeg()
    {
        var bcf = Path.Combine(folder, "report.bcf");
        Assert.True(ClashReportBcfExport.TryWrite(Report(1), bcf, "curator", Now, path => MinimalJpeg, out _));

        var read = BcfArchiveReader.Read(bcf);

        Assert.Empty(read.Warnings);
        Assert.Equal(MinimalJpeg, read.Document.Topics.Single().SnapshotPng);
    }

    [Fact]
    public void Reader_RejectsAJpegWithATruncatedFrameAndNoScan()
    {
        var bcf = Path.Combine(folder, "report.bcf");
        Assert.True(ClashReportBcfExport.TryWrite(Report(1), bcf, "curator", Now,
            path => new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0xFF, 0xD9 }, out _));

        var read = BcfArchiveReader.Read(bcf);

        Assert.Null(read.Document.Topics.Single().SnapshotPng);
        Assert.NotEmpty(read.Warnings);
    }

    // A screenshot that is itself a symbolic link is not followed.
    [Fact]
    public void ScreenshotFile_ThatIsASymlinkIsNeverOpened()
    {
        var outside = Path.Combine(folder, "outside.jpg");
        File.WriteAllBytes(outside, MinimalJpeg);
        var link = Path.Combine(folder, "images", "clash_0001.jpg");
        try { File.CreateSymbolicLink(link, outside); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            Assert.Skip("Symbolic links need developer mode or elevation here: " + ex.Message);
        }
        var asked = new List<string>();

        ClashReportBcfExport.TryWrite(Report(1), Path.Combine(folder, "report.bcf"), "curator", Now,
            path => { asked.Add(path); return MinimalJpeg; }, out var warnings);

        Assert.Empty(asked);
        Assert.Contains(warnings, warning => warning.Contains("outside", StringComparison.OrdinalIgnoreCase));
    }

    // A screenshot that is converted (not passed through) is judged by its converted size, not its size on disk.
    [Fact]
    public void ConvertedScreenshots_AreBudgetedAfterConversion()
    {
        var report = Report(1);
        report.Items[0].ScreenshotPath = "images/clash_0001.bmp";
        File.WriteAllBytes(Path.Combine(folder, "images", "clash_0001.bmp"), new byte[4096]);
        var bcf = Path.Combine(folder, "report.bcf");

        Assert.True(ClashReportBcfExport.TryWrite(report, bcf, "curator", Now, path => MinimalJpeg, out var warnings,
            maxSnapshotBytes: MinimalJpeg.Length));

        Assert.DoesNotContain(warnings, warning => warning.Contains("budget", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(BcfArchiveReader.Read(bcf).Document.Topics.Single().SnapshotPng);
    }

    // Host: the file is read once; bytes pass through only when their signature is really JPEG or PNG.
    [Fact]
    public void Host_ReadsOnceAndPassesThroughOnlyRealPng()
    {
        var writer = Read("NavisHelper", "Agent", "Services", "ClashReportArtifactWriter.cs");
        var convert = writer.Substring(writer.IndexOf("private static byte[] ConvertToPng(", StringComparison.Ordinal));

        Assert.DoesNotContain("Image.FromFile", convert, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(convert, @"File\.ReadAllBytes\("));
        Assert.Contains("Image.FromStream", convert, StringComparison.Ordinal);
        // Since #824 Z05-01 only a real PNG passes through; a JPEG is re-encoded for the BCF 2.1 archive.
        Assert.Contains("isPng", convert, StringComparison.Ordinal);
    }

    private static ClashGenerateReportResponse Report(int count) => new ClashGenerateReportResponse
    {
        MetresPerModelUnit = 0.001,
        Items = Enumerable.Range(1, count).Select(index => new ClashReportItem
        {
            ResultGuid = "c1000000-0000-4000-8000-00000000000" + index,
            TestName = "MEP vs STR",
            ResultName = "Clash" + index,
            Status = "New",
            ScreenshotCaptured = true,
            ScreenshotPath = "images/clash_000" + index + ".jpg",
            ClashBox = new BoundingBoxInfo { Min = new Point3Info { X = 0, Y = 0, Z = 0 }, Max = new Point3Info { X = 1000, Y = 1000, Z = 1000 } },
            Camera = new SavedViewpointTransferCamera { RotationD = 1, PositionZ = 5000, Projection = "perspective", HeightField = 0.8 },
        }).ToList(),
    };

    private static string Read(params string[] parts)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return File.ReadAllText(Path.Combine(new[] { root!.FullName }.Concat(parts).ToArray()));
    }
}
