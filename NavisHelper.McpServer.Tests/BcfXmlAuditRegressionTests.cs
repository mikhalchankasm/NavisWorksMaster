using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class BcfXmlAuditRegressionTests
{
    [Theory]
    [InlineData("m", 1)]
    [InlineData("cm", 0.01)]
    [InlineData("mm", 0.001)]
    [InlineData("ft", 0.3048)]
    [InlineData("in", 0.0254)]
    [InlineData("km", 1000)]
    [InlineData("yd", 0.9144)]
    [InlineData("mi", 1609.344)]
    public void Camera_UsesNearestAncestorUnitsAndPreservesDimensionlessValues(string units, double scale)
    {
        var view = View(units);
        var parsed = SavedViewpointCameraXmlParser.Parse(view, 1);

        Assert.True(parsed.Success);
        Assert.Equal(2 * scale, parsed.PositionX, 8);
        Assert.Equal(-3 * scale, parsed.PositionY, 8);
        Assert.Equal(4 * scale, parsed.PositionZ, 8);
        Assert.Equal(scale, parsed.NearPlaneDistance!.Value, 8);
        Assert.Equal(20 * scale, parsed.FarPlaneDistance!.Value, 8);
        Assert.Equal(5 * scale, parsed.FocalDistance!.Value, 8);
        Assert.Equal(6 * scale, parsed.LinearSpeed!.Value, 8);
        Assert.Equal(7 * scale, parsed.HeightField!.Value, 8);
        Assert.Equal(2, parsed.AspectRatio);
        Assert.Equal(8, parsed.AngularSpeed);
        Assert.Equal(1, parsed.RotationD);
        Assert.Equal(1, parsed.WorldUpZ);
        Assert.Equal(scale == 1, parsed.Warning == null);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("")]
    public void Camera_UnknownNearestUnitsDoNotFallBackToOuterAncestor(string units)
    {
        var parsed = SavedViewpointCameraXmlParser.Parse(View(units), 0.001);

        Assert.True(parsed.Success);
        Assert.Equal(2, parsed.PositionX);
        Assert.Contains("Unknown", parsed.Warning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Camera_LegacyOverloadNeverScalesAndMissingOptionalLengthsStayMissing()
    {
        var view = View("ft");
        Assert.Equal(2, SavedViewpointCameraXmlParser.Parse(view).PositionX);
        view.Element("viewpoint")!.Attribute("focal")!.Remove();
        view.Descendants("camera").Single().Attribute("near")!.Remove();

        var parsed = SavedViewpointCameraXmlParser.Parse(view, 1);

        Assert.Null(parsed.FocalDistance);
        Assert.Null(parsed.NearPlaneDistance);
    }

    [Theory]
    [InlineData(false, false, 4)]
    [InlineData(true, false, 5)]
    [InlineData(true, true, 4)]
    public void Export_CountsActualEntriesAtTheBoundary(bool snapshot, bool omitForBudget, int expectedEntries)
    {
        var folder = Path.Combine(Path.GetTempPath(), "nh-bcf-entry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var report = new ClashGenerateReportResponse { MetresPerModelUnit = 1 };
            report.Items.Add(new ClashReportItem
            {
                ResultGuid = Guid.NewGuid().ToString(),
                ScreenshotCaptured = true,
                ScreenshotPath = "images/photo.png",
                Camera = new SavedViewpointTransferCamera { RotationD = 1, Projection = "perspective", HeightField = 0.8 },
            });
            var calls = 0;
            Func<string, byte[]> load = _ =>
            {
                calls++;
                return snapshot ? new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 1 } : null;
            };
            var path = Path.Combine(folder, "report.bcf");
            var budget = omitForBudget ? 0 : ClashReportBcfExport.DefaultMaxSnapshotBytes;

            Assert.True(ClashReportBcfExport.TryWrite(report, path, "test", DateTimeOffset.UtcNow, load, out _, budget, expectedEntries));
            Assert.Equal(1, calls);
            using (var archive = ZipFile.OpenRead(path))
                Assert.Equal(expectedEntries, archive.Entries.Count);

            File.WriteAllText(path, "previous");
            Assert.False(ClashReportBcfExport.TryWrite(report, path, "test", DateTimeOffset.UtcNow, load,
                out var warnings, budget, expectedEntries - 1));
            Assert.Contains(warnings, warning => warning.Contains("entries", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("previous", File.ReadAllText(path));
            Assert.Equal(new[] { "report.bcf" }, Directory.GetFiles(folder).Select(Path.GetFileName));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static XElement View(string units)
    {
        var xml = XElement.Parse(
            "<exchange units='mi'><viewpoints><folder><view><viewpoint focal='5' linear='6' angular='8'>"
            + "<camera projection='ortho' near='1' far='20' height='7' aspect='2'>"
            + "<position><pos3f x='2' y='-3' z='4'/></position><rotation><quaternion d='1'/></rotation>"
            + "</camera><up><vec3f z='1'/></up></viewpoint></view></folder></viewpoints></exchange>");
        xml.Descendants("viewpoints").Single().SetAttributeValue("units", units);
        return xml.Descendants("view").Single();
    }
}
