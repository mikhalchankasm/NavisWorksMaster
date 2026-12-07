using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator acceptance for #852. The Navisworks calls themselves require a live host.
public sealed class ViewpointInterchangeRecheckBcfAcceptanceTests
{
    [Theory]
    [InlineData("m", 1000)]
    [InlineData("cm", 10)]
    [InlineData("mm", 1)]
    [InlineData("ft", 304.8)]
    [InlineData("in", 25.4)]
    [InlineData("yrd", 914.4)]
    [InlineData("km", 1000000)]
    [InlineData("mi", 1609344)]
    [InlineData("um", 0.001)]
    [InlineData("mils", 0.0254)]
    [InlineData("uin", 0.0000254)]
    [InlineData("yd", 914.4)]
    [InlineData("mile", 1609344)]
    public void XmlCamera_ScalesAllExchangeUnits(string units, double millimetresPerUnit)
    {
        var result = SavedViewpointCameraXmlParser.Parse(View(units), 0.001);

        Assert.True(result.Success, result.Warning);
        Assert.Equal(10 * millimetresPerUnit, result.PositionX, 8);
        Assert.Equal(5 * millimetresPerUnit, result.HeightField!.Value, 8);
        Assert.Equal(2 * millimetresPerUnit, result.FocalDistance!.Value, 8);
        Assert.Equal(0.25 * millimetresPerUnit, result.NearPlaneDistance!.Value, 8);
    }

    [Fact]
    public void XmlCamera_ScalesYardsWithoutScalingThePerspectiveAngle()
    {
        var result = SavedViewpointCameraXmlParser.Parse(View("yrd", "persp"), 0.001);

        Assert.True(result.Success, result.Warning);
        Assert.Equal(9144, result.PositionX, 8);
        Assert.Equal(5, result.HeightField!.Value, 8);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("unknown-unit", true)]
    public void XmlCamera_KeepsLegacyRawValuesButWarnsAboutAnExplicitUnknownUnit(string? units, bool warn)
    {
        var result = SavedViewpointCameraXmlParser.Parse(View(units), 0.001);

        Assert.True(result.Success, result.Warning);
        Assert.Equal(10, result.PositionX, 8);
        Assert.Equal(5, result.HeightField!.Value, 8);
        Assert.Equal(warn, !string.IsNullOrWhiteSpace(result.Warning));
    }

    [Theory]
    [InlineData("pos3f", "x")]
    [InlineData("pos3f", "y")]
    [InlineData("pos3f", "z")]
    [InlineData("camera", "height")]
    [InlineData("camera", "near")]
    [InlineData("camera", "far")]
    [InlineData("viewpoint", "focal")]
    [InlineData("viewpoint", "linear")]
    public void XmlCamera_DoesNotReturnSuccessfullyScaledNonfiniteGeometry(string elementName, string field)
    {
        var camera = View("m");
        camera.DescendantsAndSelf(elementName).Single().SetAttributeValue(field, "1e308");
        var result = SavedViewpointCameraXmlParser.Parse(camera, 0.001);

        Assert.False(result.Success);
        Assert.Contains("nonfinite", result.Warning);
    }

    [Fact]
    public void PanelBcfExport_RefusesAnOverBudgetArchiveWithoutReplacingThePreviousOne()
    {
        var path = Path.Combine(Path.GetTempPath(), "nh-i852-" + Guid.NewGuid().ToString("N") + ".bcf");
        var oldReport = Report("Published");
        try
        {
            Assert.True(ClashReportBcfExport.TryWrite(oldReport, path, "test", DateTimeOffset.UtcNow, null, out _));
            var original = File.ReadAllBytes(path);

            Assert.False(ClashReportBcfExport.TryWrite(Report("Refused"), path, "test", DateTimeOffset.UtcNow, null,
                out var warnings, maxEntries: 3));

            Assert.Contains(warnings, warning => warning.Contains("entries", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.Equal("Coordination: Published", Assert.Single(BcfArchiveReader.Read(path).Document.Topics).Title);

            var service = ReadService("ClashPanelBcfExportService.cs");
            Assert.Contains("ClashReportBcfExport.TryWrite(", service, StringComparison.Ordinal);
            Assert.DoesNotContain("ClashReportBcfExport.Write(", service, StringComparison.Ordinal);
            Assert.DoesNotContain("StartsWith(\"BCF export failed:\"", service, StringComparison.Ordinal);
            var write = service.IndexOf("ClashReportBcfExport.TryWrite(", StringComparison.Ordinal);
            var count = service.IndexOf("exported.TopicCount", write, StringComparison.Ordinal);
            Assert.True(count > write, "a topic count must follow publication");
            Assert.Contains("throw", service[write..count], StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void BcfImport_ChecksCooperativeCancellationBeforeViewAndStatusMutations()
    {
        var import = ReadService("DocumentCommandService.Viewpoints.Import.cs");
        var viewTopics = import.IndexOf("foreach (var plan in plans.Viewpoints)", StringComparison.Ordinal);
        var reveal = import.IndexOf("ClashReportHiddenItemReveal.Reveal(", viewTopics, StringComparison.Ordinal);
        var saveView = import.IndexOf("SaveCurrentViewpointWithAppearance(", reveal, StringComparison.Ordinal);
        var statuses = import.IndexOf("private static void UpdateBcfClashStatuses(", StringComparison.Ordinal);
        var statusTopics = import.IndexOf("foreach (var plan in statusPlans)", statuses, StringComparison.Ordinal);
        var resultLoop = import.IndexOf("foreach (var result in matches)", statusTopics, StringComparison.Ordinal);
        var statusWrite = import.IndexOf("ClashWorkflowService.EditStatus(", resultLoop, StringComparison.Ordinal);

        Assert.True(viewTopics >= 0 && reveal > viewTopics && saveView > reveal, "the viewpoint loop must reach the check before saving");
        Assert.True(statuses >= 0 && statusTopics > statuses && resultLoop > statusTopics && statusWrite > resultLoop,
            "the status loop must reach the check before editing");
        AssertCancellationCheckpoint(import[reveal..saveView], import);
        AssertCancellationCheckpoint(import[statusTopics..resultLoop], import);
        var resultBody = import[resultLoop..statusWrite];
        AssertCancellationCheckpoint(resultBody, import);
        Assert.Matches(@"if\s*\([^)]*IsCancelled[^)]*\)\s*\{[^}]*\bbreak;", resultBody);
    }

    private static void AssertCancellationCheckpoint(string beforeWrite, string import)
    {
        if (Regex.IsMatch(beforeWrite, @"\b(?:ShouldStop|IsCancelled)\b"))
            return;

        // The host may put the shared deadline/token branch in a local helper.
        var helper = Regex.Match(beforeWrite, @"\b(?<name>[A-Za-z_]\w*(?:Stop|Cancel|Deadline)\w*)\s*\(");
        Assert.True(helper.Success, "the checkpoint must observe cancellation as well as elapsed time");
        var declaration = Regex.Match(import, @"\b(?:private\s+)?static\s+\w+\s+" +
            Regex.Escape(helper.Groups["name"].Value) + @"\s*\([^)]*\)\s*(?:\{|=>)");
        Assert.True(declaration.Success, "the checkpoint's cancellation helper was not found");
        var remainder = import[declaration.Index..];
        var nextMember = remainder.IndexOf("\n        private ", 1, StringComparison.Ordinal);
        var implementation = nextMember < 0 ? remainder : remainder[..nextMember];
        Assert.Matches(@"\b(?:ShouldStop|IsCancelled)\b", implementation);
    }

    private static ClashGenerateReportResponse Report(string resultName) => new()
    {
        MetresPerModelUnit = 1,
        Items =
        {
            new()
            {
                ResultGuid = new Guid("10000000-0000-4000-8000-000000000001").ToString(),
                ResultName = resultName,
                TestName = "Coordination",
                Camera = new() { RotationD = 1, Projection = "orthographic", HeightField = 5 },
            },
        },
    };

    private static XElement View(string? units, string projection = "ortho")
    {
        var view = XElement.Parse(
            "<view name='Coordination'><viewpoint focal='2'><camera near='0.25' height='5'>" +
            "<position><pos3f x='10' y='0' z='0'/></position><rotation><quaternion a='0' b='0' c='0' d='1'/></rotation>" +
            "</camera></viewpoint></view>");
        view.Descendants("camera").Single().SetAttributeValue("projection", projection);
        var exchange = new XElement("exchange", new XElement("viewpoints", view));
        exchange.SetAttributeValue("units", units);
        return view;
    }

    private static string ReadService(string name) =>
        File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", name));
}
