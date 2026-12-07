using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #802 (post-2.30 audit F10, F04, F09, F01, F24, F22).
public sealed class ClashReportArtifactsAuditAcceptanceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Jpeg = BcfSnapshotFollowUpAcceptanceTests.MinimalJpeg;
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nh-bcf-audit-" + Guid.NewGuid().ToString("N"));

    public ClashReportArtifactsAuditAcceptanceTests() => Directory.CreateDirectory(Path.Combine(folder, "images"));

    public void Dispose() => Directory.Delete(folder, true);

    // F10: the archive writer and reader accept JPEG bytes (BCF 3.0 allows them). The report itself hands PNG to
    // the writer since #824 Z05-01, because report.bcf is BCF 2.1 (see Bcf21PngSnapshotAcceptanceTests).
    [Fact]
    public void JpegSnapshots_AreStoredAsJpegAndReadBack()
    {
        var bcf = Path.Combine(folder, "report.bcf");

        Assert.True(ClashReportBcfExport.TryWrite(Report(1), bcf, "curator", Now, path => Jpeg, out var warnings));

        Assert.Empty(warnings);
        using (var zip = ZipFile.OpenRead(bcf))
        {
            Assert.Contains(zip.Entries, entry => entry.FullName.EndsWith("/snapshot.jpg", StringComparison.Ordinal));
            Assert.DoesNotContain(zip.Entries, entry => entry.FullName.EndsWith("/snapshot.png", StringComparison.Ordinal));
            var markup = new StreamReader(zip.Entries.Single(entry => entry.FullName.EndsWith("/markup.bcf", StringComparison.Ordinal)).Open()).ReadToEnd();
            Assert.Contains("<Snapshot>snapshot.jpg</Snapshot>", markup, StringComparison.Ordinal);
        }
        var read = BcfArchiveReader.Read(bcf);
        Assert.Empty(read.Warnings);
        Assert.Equal(Jpeg, read.Document.Topics.Single().SnapshotPng);
    }

    // F10: snapshots past the size budget are left out with one warning, so the archive stays importable.
    [Fact]
    public void Snapshots_PastTheBudgetAreOmittedWithAWarning()
    {
        var bcf = Path.Combine(folder, "report.bcf");

        Assert.True(ClashReportBcfExport.TryWrite(Report(3), bcf, "curator", Now, path => Jpeg, out var warnings,
            maxSnapshotBytes: Jpeg.Length * 2));

        var topics = BcfArchiveReader.Read(bcf).Document.Topics;
        Assert.Equal(2, topics.Count(topic => topic.SnapshotPng != null));
        Assert.Contains(warnings, warning => warning.Contains("budget", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DefaultSnapshotBudget_FitsUnderTheImportCap()
    {
        Assert.True(ClashReportBcfExport.DefaultMaxSnapshotBytes > 0);
        Assert.True(ClashReportBcfExport.DefaultMaxSnapshotBytes <= 224L * 1024 * 1024, "room for XML under the 256 MiB import cap");
    }

    // F01: only files inside the report's images folder are read; nothing rooted, UNC or escaping.
    [Theory]
    [InlineData("../secret.jpg")]
    [InlineData("images/../../secret.jpg")]
    [InlineData(@"C:\Windows\secret.jpg")]
    [InlineData(@"\\server\share\secret.jpg")]
    [InlineData("other/secret.jpg")]
    public void ScreenshotPaths_OutsideTheImagesFolderAreNeverOpened(string screenshotPath)
    {
        var report = Report(1);
        report.Items[0].ScreenshotPath = screenshotPath;
        var asked = new List<string>();

        ClashReportBcfExport.TryWrite(report, Path.Combine(folder, "report.bcf"), "curator", Now,
            path => { asked.Add(path); return Jpeg; }, out var warnings);

        Assert.Empty(asked);
        Assert.Contains(warnings, warning => warning.Contains("outside", StringComparison.OrdinalIgnoreCase));
    }

    // Pass-1 review: a junction (or symlink) inside images must not lead the reader out of the report folder.
    [Fact]
    public void ScreenshotPaths_ThroughAReparsePointAreNeverOpened()
    {
        var outside = Path.Combine(folder, "outside");
        Directory.CreateDirectory(outside);
        var link = Path.Combine(folder, "images", "linked");
        var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + outside + "\"")
            { CreateNoWindow = true, UseShellExecute = false })!;
        made.WaitForExit();
        Assert.True(Directory.Exists(link), "junction fixture");
        var report = Report(1);
        report.Items[0].ScreenshotPath = "images/linked/secret.jpg";
        var asked = new List<string>();

        ClashReportBcfExport.TryWrite(report, Path.Combine(folder, "report.bcf"), "curator", Now,
            path => { asked.Add(path); return Jpeg; }, out var warnings);

        Assert.Empty(asked);
        Assert.Contains(warnings, warning => warning.Contains("outside", StringComparison.OrdinalIgnoreCase));
        Directory.Delete(link);
    }

    // Pass-1 review: a JPEG needs a frame header (SOF marker) to count as a snapshot; markers alone are rejected.
    [Fact]
    public void Reader_RejectsAJpegWithoutAFrame()
    {
        var bcf = Path.Combine(folder, "report.bcf");
        Assert.True(ClashReportBcfExport.TryWrite(Report(1), bcf, "curator", Now, path => new byte[] { 0xFF, 0xD8, 0xFF, 0xFF, 0xD9 }, out _));

        var read = BcfArchiveReader.Read(bcf);

        Assert.Null(read.Document.Topics.Single().SnapshotPng);
        Assert.NotEmpty(read.Warnings);
    }

    // F04: the BCF is written before the manifest, and a failed BCF never stays advertised in manifest.json.
    [Fact]
    public void Host_WritesTheBcfBeforeTheManifestAndClearsItOnFailure()
    {
        var writer = Read("NavisHelper", "Agent", "Services", "ClashReportArtifactWriter.cs");

        var bcf = writer.IndexOf("ClashReportBcfExport.TryWrite(", StringComparison.Ordinal);
        var manifest = writer.IndexOf("File.WriteAllText(response.ManifestPath", StringComparison.Ordinal);
        Assert.True(bcf > 0 && manifest > bcf, "report.bcf is written first");
        Assert.Contains("fileResponse.BcfPath = string.Empty", writer, StringComparison.Ordinal);
        Assert.Contains("fileResponse.Warnings", writer, StringComparison.Ordinal);
    }

    // F09: append refuses a manifest written with other document units.
    [Fact]
    public void Host_AppendRefusesADifferentUnitScale()
    {
        var service = Read("NavisHelper", "Agent", "Services", "ClashReportService.cs");

        var check = service.IndexOf("previousReport.MetresPerModelUnit", StringComparison.Ordinal);
        Assert.True(check > 0, "the append path reads the previous unit scale");
        Assert.Matches(new Regex(@"previousReport\s*=\s*null;"), service.Substring(check, 800));
    }

    // F24: the reveal summary counts failed restores.
    [Fact]
    public void Host_RevealSummaryCountsFailedRestores()
    {
        var service = Read("NavisHelper", "Agent", "Services", "ClashReportService.cs");
        var summary = service.IndexOf("Hidden clash items were shown", StringComparison.Ordinal);
        var guard = service.LastIndexOf("if (", summary, StringComparison.Ordinal);

        Assert.Contains("restoreFailed", service.Substring(guard, summary - guard), StringComparison.OrdinalIgnoreCase);
    }

    // F22: preview tracks the colored items before the first override, and a failed reset becomes a report warning.
    [Fact]
    public void Preview_TracksColoredItemsBeforeOverriding()
    {
        var preview = Read("NavisHelper", "ClashPreviewManager.cs");

        foreach (Match match in Regex.Matches(preview, @"OverridePermanentColor\(items1"))
        {
            var before = preview.Substring(Math.Max(0, match.Index - 600), Math.Min(600, match.Index));
            Assert.Contains("_prevColoredItems = allItems", before, StringComparison.Ordinal);
        }
        var service = Read("NavisHelper", "Agent", "Services", "ClashReportService.cs");
        Assert.DoesNotMatch(new Regex(@"^\s*preview\.ResetOverrides\(\);", RegexOptions.Multiline), service);
    }

    private static ClashGenerateReportResponse Report(int count)
    {
        return new ClashGenerateReportResponse
        {
            MetresPerModelUnit = 0.001,
            Items = Enumerable.Range(1, count).Select(index => new ClashReportItem
            {
                ResultGuid = "c1000000-0000-4000-8000-00000000000" + index,
                TestName = "MEP vs STR",
                ResultName = "Clash" + index,
                Status = "New",
                Item1Path = "Model/Duct",
                Item2Path = "Model/Beam",
                ScreenshotCaptured = true,
                ScreenshotPath = "images/clash_000" + index + ".jpg",
                ClashBox = new BoundingBoxInfo
                {
                    Min = new Point3Info { X = 0, Y = 0, Z = 0 },
                    Max = new Point3Info { X = 1000, Y = 1000, Z = 1000 },
                },
                Camera = new SavedViewpointTransferCamera { RotationD = 1, PositionZ = 5000, Projection = "perspective", HeightField = 0.8 },
            }).ToList(),
        };
    }

    private static string Read(params string[] parts)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return File.ReadAllText(Path.Combine(new[] { root!.FullName }.Concat(parts).ToArray()));
    }
}
