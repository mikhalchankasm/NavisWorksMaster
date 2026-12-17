using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Tools;
using System.Text.Json;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashIsolationOptionHelperTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData(0.0, true)]
    [InlineData(0.25, true)]
    [InlineData(1.0, true)]
    [InlineData(-0.001, false)]
    [InlineData(1.001, false)]
    [InlineData(double.NaN, false)]
    [InlineData(double.PositiveInfinity, false)]
    [InlineData(double.NegativeInfinity, false)]
    public void TransparencyRejectsOutOfRangeAndNonFiniteValues(double? value, bool expected)
    {
        Assert.Equal(expected, ClashIsolationOptionHelper.IsValidTransparency(value));
    }

    [Fact]
    public void OmittedSideOptionsKeepExistingDefaults()
    {
        var request = JsonSerializer.Deserialize<ClashIsolateResultRequest>("{}");
        Assert.Null(request.TransparencyA);
        Assert.Null(request.TransparencyB);
        Assert.True(request.UseSectionBox.GetValueOrDefault(true));
        Assert.False(request.UseContextTransparency.GetValueOrDefault(false));
        Assert.Equal(0.7, request.ContextTransparency.GetValueOrDefault(0.7));
        var parameters = typeof(NavisworksClashIsolationTools).GetMethod("ClashIsolateResult").GetParameters();
        foreach (var name in new[] { "transparencyA", "transparencyB" })
        {
            var parameter = Assert.Single(parameters, p => p.Name == name);
            Assert.Equal(typeof(double?), parameter.ParameterType);
            Assert.Null(parameter.DefaultValue);
        }
    }

    [Fact]
    public void SideContractsRoundTripIndependently()
    {
        var request = JsonSerializer.Deserialize<ClashIsolateResultRequest>(
            "{\"TransparencyA\":0,\"TransparencyB\":0.85,\"UseSectionBox\":false,\"ContextTransparency\":0.3}");
        Assert.Equal(0.0, request.TransparencyA);
        Assert.Equal(0.85, request.TransparencyB);
        Assert.False(request.UseSectionBox);
        Assert.Equal(0.3, request.ContextTransparency);
        var response = JsonSerializer.Deserialize<ClashIsolateResultResponse>(JsonSerializer.Serialize(
            new ClashIsolateResultResponse { MatchHandleA = "mh_000001", MatchHandleB = "mh_000002" }));
        Assert.Equal("mh_000001", response.MatchHandleA);
        Assert.Equal("mh_000002", response.MatchHandleB);
        Assert.Null(new ClashIsolateResultResponse().MatchHandleA);
        Assert.Null(new ClashIsolateResultResponse().MatchHandleB);
    }

    [Fact]
    public void SideHandlesUseResolvedPreviewItemsOnlyAfterSuccessfulApply()
    {
        var service = Read("Agent", "Services", "ClashIsolationService.cs");
        var apply = service.IndexOf("EnsureDocumentState(document);", StringComparison.Ordinal);
        foreach (var option in new[] { "TransparencyA", "TransparencyB" })
            Assert.InRange(service.IndexOf("IsValidTransparency(request." + option + ")", StringComparison.Ordinal), 0, apply - 1);
        var handles = service.IndexOf("response.MatchHandleA = sessionStore.Add(preview.LastItemsA);", StringComparison.Ordinal);
        Assert.True(handles > service.IndexOf("if (!preview.LastSuccess)", StringComparison.Ordinal));
        Assert.True(handles > service.IndexOf("if (!response.Apply)", StringComparison.Ordinal));
        Assert.Contains("response.MatchHandleB = sessionStore.Add(preview.LastItemsB);", service, StringComparison.Ordinal);
        var router = Read("Agent", "Host", "AgentHostService.CommandRouter.cs");
        Assert.Contains("_clashIsolationService.Isolate(document, request, _matchSessionStore)", router, StringComparison.Ordinal);
        var preview = Read("ClashPreviewManager.cs");
        Assert.Contains("LastItemsA = items1.ToList();", preview, StringComparison.Ordinal);
        Assert.Contains("LastItemsB = items2.ToList();", preview, StringComparison.Ordinal);
    }

    [Fact]
    public void SideTransparencyIsTemporaryAndRestoredBeforeTheNextPreviewOrReset()
    {
        var service = Read("Agent", "Services", "ClashIsolationService.cs");
        Assert.Contains("OverrideTemporaryTransparency(preview.LastItemsA, request.TransparencyA.Value)", service, StringComparison.Ordinal);
        Assert.Contains("OverrideTemporaryTransparency(preview.LastItemsB, request.TransparencyB.Value)", service, StringComparison.Ordinal);
        Assert.True(service.IndexOf("RestoreSideTransparency(document);", StringComparison.Ordinal)
            < service.IndexOf("preview.ShowClashResult(result);", StringComparison.Ordinal));
        var restore = service.Substring(service.IndexOf("private void RestoreOriginalState(", StringComparison.Ordinal));
        Assert.True(restore.IndexOf("RestoreSideTransparency(document);", StringComparison.Ordinal)
            < restore.IndexOf("_preview.ResetView();", StringComparison.Ordinal));
        Assert.Contains("document.Models.ResetTemporaryMaterials(_sideTransparencyItems);", service, StringComparison.Ordinal);
        Assert.Contains("document.SavedViewpoints.CaptureRuntimeOverrides()", service, StringComparison.Ordinal);
    }

    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepositoryPaths.Root, "NavisHelper" }.Concat(parts).ToArray()));

    [Theory]
    [InlineData(null, "point")]
    [InlineData("", "point")]
    [InlineData("POINT", "point")]
    [InlineData("items", "items")]
    public void NormalizeBoxModeAcceptsSupportedValues(string value, string expected)
    {
        Assert.Equal(expected, ClashIsolationOptionHelper.NormalizeBoxMode(value));
    }

    [Fact]
    public void NormalizeBoxModeRejectsUnknownValue()
    {
        Assert.Null(ClashIsolationOptionHelper.NormalizeBoxMode("root"));
    }

    [Theory]
    [InlineData(null, "current")]
    [InlineData("ISO", "iso")]
    [InlineData("iso-opposite", "iso_opposite")]
    [InlineData("opposite", "iso_opposite")]
    [InlineData("top", "top")]
    [InlineData("front", "front")]
    [InlineData("back", "back")]
    [InlineData("left", "left")]
    [InlineData("right", "right")]
    [InlineData("custom", "custom")]
    public void NormalizeCameraModeAcceptsSupportedValues(string value, string expected)
    {
        Assert.Equal(expected, ClashIsolationOptionHelper.NormalizeCameraMode(value));
    }

    [Fact]
    public void NormalizeCameraModeRejectsUnknownValue()
    {
        Assert.Null(ClashIsolationOptionHelper.NormalizeCameraMode("orbit"));
    }

    [Theory]
    [InlineData(null, "current")]
    [InlineData("ORTHOGRAPHIC", "orthographic")]
    [InlineData("perspective", "perspective")]
    public void NormalizeProjectionAcceptsSupportedValues(string value, string expected)
    {
        Assert.Equal(expected, ClashIsolationOptionHelper.NormalizeProjection(value));
    }

    [Fact]
    public void IsFinitePointRejectsInvalidCoordinates()
    {
        Assert.True(ClashIsolationOptionHelper.IsFinitePoint(new Point3Info { X = 1, Y = 2, Z = 3 }));
        Assert.False(ClashIsolationOptionHelper.IsFinitePoint(null));
        Assert.False(ClashIsolationOptionHelper.IsFinitePoint(new Point3Info { X = double.NaN, Y = 2, Z = 3 }));
        Assert.False(ClashIsolationOptionHelper.IsFinitePoint(new Point3Info { X = 1, Y = double.PositiveInfinity, Z = 3 }));
    }

    [Theory]
    [InlineData("items", 0, true)]
    [InlineData("items", 500, true)]
    [InlineData("point", 0, false)]
    [InlineData("point", 0.001, true)]
    [InlineData("items", -1, false)]
    public void BoxOffsetValidationDependsOnBoxMode(string boxMode, double value, bool expected)
    {
        Assert.Equal(expected, ClashIsolationOptionHelper.IsValidBoxOffset(boxMode, value));
    }
}
