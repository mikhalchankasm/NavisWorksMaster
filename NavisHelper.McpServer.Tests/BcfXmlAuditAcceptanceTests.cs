using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #824 (post-2.31 audit Z05-03, Z05-04, Z02-03, Z10-01).
public sealed class BcfXmlAuditAcceptanceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "nh-i824-" + Guid.NewGuid().ToString("N"));

    public BcfXmlAuditAcceptanceTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }

    private static XElement View(string units, string projection, string height) =>
        XElement.Parse(
            "<exchange" + (units == null ? "" : " units=\"" + units + "\"") + "><viewpoints><view name=\"A\">" +
            "<viewpoint focal=\"2\" linear=\"3\"><camera projection=\"" + projection + "\" near=\"1\" far=\"100\" height=\"" + height + "\">" +
            "<position><pos3f x=\"12\" y=\"1\" z=\"0.5\"/></position><rotation><quaternion a=\"0\" b=\"0\" c=\"0\" d=\"1\"/></rotation>" +
            "</camera></viewpoint></view></viewpoints></exchange>")
        .Descendants("view").Single();

    // Z05-03: a metre file imported into a millimetre model is scaled, not taken as millimetres.
    [Fact]
    public void XmlUnits_MetreFileIntoAMillimetreModelIsScaled()
    {
        var parsed = SavedViewpointCameraXmlParser.Parse(View("m", "ortho", "5"), 0.001);

        Assert.True(parsed.Success, parsed.Warning);
        Assert.Equal(12000, parsed.PositionX, 6);
        Assert.Equal(1000, parsed.PositionY, 6);
        Assert.Equal(500, parsed.PositionZ, 6);
        Assert.Equal(5000, parsed.HeightField!.Value, 6);
        Assert.Equal(1000, parsed.NearPlaneDistance!.Value, 6);
        Assert.Equal(100000, parsed.FarPlaneDistance!.Value, 6);
        Assert.Equal(2000, parsed.FocalDistance!.Value, 6);
        Assert.Equal(3000, parsed.LinearSpeed!.Value, 6);
    }

    // A perspective height is an angle and keeps its value.
    [Fact]
    public void XmlUnits_PerspectiveHeightIsAnAngle()
    {
        var parsed = SavedViewpointCameraXmlParser.Parse(View("m", "persp", "0.785"), 0.001);

        Assert.Equal(12000, parsed.PositionX, 6);
        Assert.Equal(0.785, parsed.HeightField!.Value, 6);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("mm")]
    public void XmlUnits_SameOrUnknownUnitsKeepTheValues(string units)
    {
        var parsed = SavedViewpointCameraXmlParser.Parse(View(units, "ortho", "5"), 0.001);

        Assert.Equal(12, parsed.PositionX, 6);
        Assert.Equal(5, parsed.HeightField!.Value, 6);
    }

    [Fact]
    public void XmlImport_PassesTheTargetUnits()
    {
        var import = Read("NavisHelper", "Agent", "Services", "DocumentCommandService.Viewpoints.Import.cs");

        Assert.Matches(new Regex(@"SavedViewpointCameraXmlParser\.Parse\(\s*viewElement\s*,"), import);
    }

    // Z05-04: reader and writer share one entry limit, and the writer refuses an archive over it.
    [Fact]
    public void EntryLimit_IsSharedByReaderAndWriter()
    {
        Assert.Equal(100000, BcfArchiveLimits.MaxEntries);
        var reader = Read("NavisHelper.Contracts", "BcfArchiveReader.cs");
        Assert.DoesNotContain("100000", reader, StringComparison.Ordinal);
        Assert.Contains("BcfArchiveLimits.MaxEntries", reader, StringComparison.Ordinal);
    }

    [Fact]
    public void Writer_RefusesAnArchiveOverTheEntryLimit()
    {
        var path = Path.Combine(_folder, "report.bcf");
        var report = Report(5);

        Assert.False(ClashReportBcfExport.TryWrite(report, path, "test", DateTimeOffset.UtcNow, _ => null, out var warnings,
            ClashReportBcfExport.DefaultMaxSnapshotBytes, maxEntries: 5));
        Assert.Contains(warnings, warning => warning.Contains("entries", StringComparison.OrdinalIgnoreCase));
        Assert.False(File.Exists(path));

        Assert.True(ClashReportBcfExport.TryWrite(report, path, "test", DateTimeOffset.UtcNow, _ => null, out _,
            ClashReportBcfExport.DefaultMaxSnapshotBytes, maxEntries: 100));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Writer_NeverAllowsMoreEntriesThanTheReaderAccepts()
    {
        var export = Read("NavisHelper.Contracts", "ClashReportBcfExport.cs");

        Assert.Contains("Math.Min(maxEntries, BcfArchiveLimits.MaxEntries)", export, StringComparison.Ordinal);
    }

    [Fact]
    public void XmlUnits_AnOverflowingScaleKeepsTheFileValues()
    {
        var parsed = SavedViewpointCameraXmlParser.Parse(View("m", "ortho", "5"), double.Epsilon);

        Assert.True(double.IsFinite(parsed.PositionX));
    }

    // Z02-03: BCF status writes stop at the host request deadline instead of running past it.
    [Fact]
    public void StatusWrites_StopAtTheDeadline()
    {
        var import = Read("NavisHelper", "Agent", "Services", "DocumentCommandService.Viewpoints.Import.cs");
        var start = import.IndexOf("private static void UpdateBcfClashStatuses(", StringComparison.Ordinal);
        Assert.True(start > 0, "status loop not found");
        var loop = import.Substring(start, Math.Min(3000, import.Length - start));

        Assert.Contains("HostRequestDeadline.Current", loop, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"Expired[^;]*\)\s*\{?[^}]*break;", RegexOptions.Singleline), loop);
    }

    // Z10-01: a snapshot produced by a real JPEG encoder is accepted, not only the marker-only fixture.
    [Fact]
    public void Reader_AcceptsAnEncoderProducedJpeg()
    {
        var jpeg = Convert.FromBase64String(EncodedJpeg);
        var path = Path.Combine(_folder, "jpeg.bcf");
        Assert.True(ClashReportBcfExport.TryWrite(Report(1), path, "test", DateTimeOffset.UtcNow, _ => jpeg, out _));

        var topic = BcfArchiveReader.Read(path).Document.Topics.Single();

        Assert.Equal(jpeg, topic.SnapshotPng);
    }

    private static ClashGenerateReportResponse Report(int count) => new ClashGenerateReportResponse
    {
        MetresPerModelUnit = 0.001,
        Items = Enumerable.Range(1, count).Select(index => new ClashReportItem
        {
            ResultGuid = new Guid(index, 0, 0, new byte[8]).ToString(),
            ScreenshotCaptured = true,
            ScreenshotPath = "images/photo.jpg",
            Camera = new SavedViewpointTransferCamera { RotationD = 1, PositionZ = 5000, Projection = "perspective", HeightField = 0.8 },
        }).ToList(),
    };

    // A 2x2 JPEG written by System.Drawing (GDI+ encoder), so real quantization and Huffman tables.
    private const string EncodedJpeg =
        "/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAMCAgMCAgMDAwMEAwMEBQgFBQQEBQoHBwYIDAoMDAsKCwsNDhIQDQ4RDgsLEBYQERMUFRUVDA8XGBYUGBIUFRT/" +
        "2wBDAQMEBAUEBQkFBQkUDQsNFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBT/wAARCAACAAIDASIAAhEBAxEB/8QAHwAA" +
        "AQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRol" +
        "JicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW" +
        "19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdh" +
        "cRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJma" +
        "oqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwD8rZ55LmaSaaRpZZGLvI7EszE5JJPUmiii" +
        "s6fwL0OvF/7xU/xP8z//2Q==";

    private static string Read(params string[] parts)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return File.ReadAllText(Path.Combine(new[] { root!.FullName }.Concat(parts).ToArray()));
    }
}
