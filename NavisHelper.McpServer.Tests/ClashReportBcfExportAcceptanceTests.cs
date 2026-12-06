using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #761 slice gamma-2 (BCF epic #747): report.bcf beside report.html.
public sealed class ClashReportBcfExportAcceptanceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1 };
    private readonly string folder = Path.Combine(Path.GetTempPath(), "nh-bcf-export-" + Guid.NewGuid().ToString("N"));

    public ClashReportBcfExportAcceptanceTests() => Directory.CreateDirectory(Path.Combine(folder, "images"));

    public void Dispose() => Directory.Delete(folder, true);

    [Fact]
    public void ArtifactPaths_IncludeReportBcfAndOverwriteClearsIt()
    {
        var paths = ClashReportOutputHelper.BuildArtifactPaths(folder);

        Assert.Equal(Path.Combine(folder, "report.bcf"), paths.BcfPath);
        Assert.Contains("report.bcf", ClashReportOutputHelper.ProtectedFileNames);
    }

    [Theory]
    [InlineData("full")]
    [InlineData("compact")]
    public void Compaction_AlwaysDropsTheCameraFromTheTransportResponse(string verbosity)
    {
        var response = Report();

        ClashReportTransportCompactionHelper.Apply(response, verbosity);

        Assert.Null(response.Items.Single().Camera);
        Assert.Equal("c1000000-0000-4000-8000-000000000001", response.Items.Single().ResultGuid);
    }

    [Fact]
    public void Write_ProducesAReadableBcfWithTheRelativeScreenshot()
    {
        var bcf = Path.Combine(folder, "report.bcf");
        File.WriteAllBytes(Path.Combine(folder, "images", "clash_0001.jpg"), new byte[] { 0xFF, 0xD8, 0xFF });
        string asked = null;

        var warnings = ClashReportBcfExport.Write(Report(), bcf, "curator", Now, path => { asked = path; return Png; });

        Assert.Empty(warnings);
        Assert.Equal(Path.GetFullPath(Path.Combine(folder, "images", "clash_0001.jpg")), Path.GetFullPath(asked));
        var read = BcfArchiveReader.Read(bcf);
        Assert.Empty(read.Warnings);
        var topic = read.Document.Topics.Single();
        Assert.Equal(Guid.Parse("c1000000-0000-4000-8000-000000000001"), topic.Guid);
        Assert.Equal(Png, topic.SnapshotPng);
        Assert.Equal(6, topic.Viewpoint.ClippingPlanes.Count);
    }

    [Fact]
    public void Write_SkipsSnapshotsThatWereNotCaptured()
    {
        var report = Report();
        report.Items[0].ScreenshotCaptured = false;
        var called = false;

        ClashReportBcfExport.Write(report, Path.Combine(folder, "report.bcf"), "curator", Now, path => { called = true; return Png; });

        Assert.False(called);
        Assert.Null(BcfArchiveReader.Read(Path.Combine(folder, "report.bcf")).Document.Topics.Single().SnapshotPng);
    }

    [Fact]
    public void Write_WithoutDocumentUnitsWritesNothingAndWarns()
    {
        var report = Report();
        report.MetresPerModelUnit = null;
        var bcf = Path.Combine(folder, "report.bcf");

        var warnings = ClashReportBcfExport.Write(report, bcf, "curator", Now, null);

        Assert.False(File.Exists(bcf));
        Assert.Contains(warnings, w => w.Contains("BCF"));
    }

    [Fact]
    public void Write_AFailedWriteIsAWarningAndLeavesTheOldFile()
    {
        var bcf = Path.Combine(folder, "report.bcf");
        File.WriteAllText(bcf, "previous");
        var report = Report();
        report.Items[0].ResultGuid = Guid.Empty.ToString();
        report.Items.Add(Report().Items[0]);
        report.Items[1].ResultGuid = "c1000000-0000-4000-8000-000000000002";
        report.Items[1].Camera.PositionX = double.NaN;

        var warnings = ClashReportBcfExport.Write(report, bcf, "curator", Now, path => Png);

        Assert.Equal(2, BcfArchiveReader.Read(bcf).Document.Topics.Count);
        Assert.Contains(warnings, w => w.Contains("BCF"));

        using (File.Open(bcf, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Contains(ClashReportBcfExport.Write(Report(), bcf, "curator", Now, path => Png), w => w.Contains("BCF"));
        Assert.Equal(2, BcfArchiveReader.Read(bcf).Document.Topics.Count);
    }

    [Fact]
    public void Write_LetsCancellationThrough()
    {
        Assert.Throws<OperationCanceledException>(() =>
            ClashReportBcfExport.Write(Report(), Path.Combine(folder, "report.bcf"), "curator", Now, path => throw new OperationCanceledException()));
    }

    [Fact]
    public void Write_CapsWarnings()
    {
        var report = Report();
        report.Items.Clear();
        for (var i = 0; i < 50; i++)
        {
            var item = Report().Items[0];
            item.ResultGuid = new Guid(i + 1, 0, 0x4000, 0x80, 0, 0, 0, 0, 0, 0, 0).ToString();
            item.Camera.PositionX = double.NaN;
            report.Items.Add(item);
        }

        var warnings = ClashReportBcfExport.Write(report, Path.Combine(folder, "report.bcf"), "curator", Now, null);

        Assert.InRange(warnings.Count, 1, 21);
        Assert.Equal(50, BcfArchiveReader.Read(Path.Combine(folder, "report.bcf")).Document.Topics.Count);
    }

    [Fact]
    public void Builder_SameNamesWithoutGuidsButDifferentItemsStaySeparate()
    {
        var a = Report().Items[0];
        a.ResultGuid = "";
        var b = Report().Items[0];
        b.ResultGuid = "";
        b.Item1Path = "Model/Other";

        var topics = ClashReportBcfBuilder.Build(new[] { a, b }, new ClashReportBcfOptions { MetresPerModelUnit = 0.001, GeneratedAt = Now }).Document.Topics;

        Assert.Equal(2, topics.Select(t => t.Guid).Distinct().Count());
    }

    // Pre-PR review of #761 gamma-2.
    [Fact]
    public void DeferredSnapshotsAreReadOnlyWhileTheArchiveIsWritten()
    {
        var calls = 0;
        var result = ClashReportBcfBuilder.Build(Report().Items, new ClashReportBcfOptions
        {
            MetresPerModelUnit = 0.001, GeneratedAt = Now, DeferSnapshots = true,
            LoadSnapshotPng = item => { calls++; return Png; },
        });
        var topic = result.Document.Topics.Single();

        Assert.Equal(0, calls);
        Assert.Null(topic.SnapshotPng);
        Assert.NotNull(topic.SnapshotPngLoader);
        var stream = new MemoryStream();
        BcfArchiveWriter.Write(result.Document, stream);
        stream.Position = 0;
        Assert.Equal(1, calls);
        Assert.Equal(Png, BcfArchiveReader.Read(stream).Document.Topics.Single().SnapshotPng);
    }

    [Fact]
    public void Writer_ALoaderWithoutBytesWritesNoSnapshotReference()
    {
        var document = ClashReportBcfBuilder.Build(Report().Items, new ClashReportBcfOptions { MetresPerModelUnit = 0.001, GeneratedAt = Now }).Document;
        document.Topics[0].SnapshotPngLoader = () => null;
        var stream = new MemoryStream();

        BcfArchiveWriter.Write(document, stream);
        stream.Position = 0;
        var read = BcfArchiveReader.Read(stream);

        Assert.Empty(read.Warnings);
        Assert.Null(read.Document.Topics.Single().SnapshotPng);
    }

    [Fact]
    public void Write_ADeferredSnapshotFailureIsAWarning()
    {
        var bcf = Path.Combine(folder, "report.bcf");

        var warnings = ClashReportBcfExport.Write(Report(), bcf, "curator", Now, path => throw new IOException("locked image"));

        Assert.Contains(warnings, w => w.Contains("locked image"));
        Assert.Single(BcfArchiveReader.Read(bcf).Document.Topics);
    }

    [Fact]
    public void Write_TheWriteFailureSurvivesTheWarningCap()
    {
        var bcf = Path.Combine(folder, "report.bcf");
        File.WriteAllText(bcf, "previous");
        var report = Report();
        report.Items.Clear();
        for (var i = 0; i < 30; i++)
        {
            var item = Report().Items[0];
            item.ResultGuid = new Guid(i + 1, 0, 0x4000, 0x80, 0, 0, 0, 0, 0, 0, 0).ToString();
            item.Camera.PositionX = double.NaN;
            report.Items.Add(item);
        }

        List<string> warnings;
        using (File.Open(bcf, FileMode.Open, FileAccess.Read, FileShare.None))
            warnings = ClashReportBcfExport.Write(report, bcf, "curator", Now, null);

        Assert.InRange(warnings.Count, 2, 22);
        Assert.Contains(warnings, w => w.StartsWith("BCF export failed", StringComparison.Ordinal));
    }

    [Fact]
    public void Compaction_AnInvalidVerbosityLeavesTheCamera()
    {
        var response = Report();

        Assert.Throws<ArgumentException>(() => ClashReportTransportCompactionHelper.Apply(response, "invalid"));
        Assert.NotNull(response.Items.Single().Camera);
    }

    [Fact]
    public void Builder_SameNamesInDifferentGroupsStaySeparate()
    {
        var a = Report().Items[0];
        a.ResultGuid = "";
        a.GroupPath = "Group 1";
        var b = Report().Items[0];
        b.ResultGuid = "";
        b.GroupPath = "Group 2";

        var topics = ClashReportBcfBuilder.Build(new[] { a, b }, new ClashReportBcfOptions { MetresPerModelUnit = 0.001, GeneratedAt = Now }).Document.Topics;

        Assert.Equal(2, topics.Select(t => t.Guid).Distinct().Count());
    }

    // Follow-up #763.
    [Fact]
    public void TryWrite_SaysWhetherAFileWasWritten()
    {
        var bcf = Path.Combine(folder, "report.bcf");
        Assert.True(ClashReportBcfExport.TryWrite(Report(), bcf, "curator", Now, null, out var written));
        Assert.Empty(written);

        var unknownUnits = Report();
        unknownUnits.MetresPerModelUnit = null;
        Assert.False(ClashReportBcfExport.TryWrite(unknownUnits, Path.Combine(folder, "other.bcf"), "curator", Now, null, out var skipped));
        Assert.NotEmpty(skipped);

        List<string> failed;
        using (File.Open(bcf, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.False(ClashReportBcfExport.TryWrite(Report(), bcf, "curator", Now, null, out failed));
        Assert.Contains(failed, w => w.StartsWith("BCF export failed", StringComparison.Ordinal));
    }

    [Fact]
    public void Builder_RowsWithoutGuidsAreToldApartByTheirIndices()
    {
        var a = Report().Items[0];
        a.ResultGuid = "";
        a.TestIndex = 3;
        a.ResultIndex = 1;
        var b = Report().Items[0];
        b.ResultGuid = "";
        b.TestIndex = 3;
        b.ResultIndex = 2;

        var topics = ClashReportBcfBuilder.Build(new[] { a, b }, new ClashReportBcfOptions { MetresPerModelUnit = 0.001, GeneratedAt = Now }).Document.Topics;

        Assert.Equal(2, topics.Select(t => t.Guid).Distinct().Count());
    }

    [Fact]
    public void Builder_DeferredSnapshotsKeepTheLoaderTheyWereBuiltWith()
    {
        var other = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 2 };
        var options = new ClashReportBcfOptions { MetresPerModelUnit = 0.001, GeneratedAt = Now, DeferSnapshots = true, LoadSnapshotPng = item => Png };
        var result = ClashReportBcfBuilder.Build(Report().Items, options);
        options.LoadSnapshotPng = item => other;
        var stream = new MemoryStream();

        BcfArchiveWriter.Write(result.Document, stream);
        stream.Position = 0;

        Assert.Equal(Png, BcfArchiveReader.Read(stream).Document.Topics.Single().SnapshotPng);
    }

    // Pre-PR review of #763.
    [Fact]
    public void Builder_AUniqueRowWithoutAGuidKeepsItsGuidWhenItsIndexChanges()
    {
        var first = Report().Items[0];
        first.ResultGuid = "";
        first.ResultIndex = 1;
        var later = Report().Items[0];
        later.ResultGuid = "";
        later.ResultIndex = 7;
        var options = new ClashReportBcfOptions { MetresPerModelUnit = 0.001, GeneratedAt = Now };

        var a = ClashReportBcfBuilder.Build(new[] { first }, options).Document.Topics.Single().Guid;
        var b = ClashReportBcfBuilder.Build(new[] { later }, options).Document.Topics.Single().Guid;

        Assert.Equal(a, b);
    }

    private static ClashGenerateReportResponse Report()
    {
        return new ClashGenerateReportResponse
        {
            MetresPerModelUnit = 0.001,
            Items = new List<ClashReportItem>
            {
                new ClashReportItem
                {
                    ResultGuid = "c1000000-0000-4000-8000-000000000001",
                    TestName = "MEP vs STR",
                    ResultName = "Clash1",
                    Status = "New",
                    Item1Path = "Model/Duct",
                    Item2Path = "Model/Beam",
                    ScreenshotCaptured = true,
                    ScreenshotPath = "images/clash_0001.jpg",
                    ClashBox = new BoundingBoxInfo
                    {
                        Min = new Point3Info { X = 0, Y = 0, Z = 0 },
                        Max = new Point3Info { X = 1000, Y = 1000, Z = 1000 },
                    },
                    Camera = new SavedViewpointTransferCamera { RotationD = 1, PositionZ = 5000, Projection = "perspective", HeightField = 0.8 },
                },
            },
        };
    }
}
