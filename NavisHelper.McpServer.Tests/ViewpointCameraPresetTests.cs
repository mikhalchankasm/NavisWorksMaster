using System.Reflection;
using System.Numerics;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #386: a top-down viewpoint with the model cut above an item needs the clipping to survive the
// top view, but markup_selection with autoTopView=true switched sectioning off. preserveSectioning
// keeps it. section_box_viewpoint always used an ISO camera; camera picks iso, top or an elevation
// fitted to the box, which removes the separate viewpoint_set_camera call.
public sealed class ViewpointCameraPresetTests
{
    [Theory]
    [InlineData("iso", 1, -1, 1)]
    [InlineData("top", 0, 0, 1)]
    [InlineData("north", 0, 1, 0)]
    [InlineData("south", 0, -1, 0)]
    [InlineData("east", 1, 0, 0)]
    [InlineData("west", -1, 0, 0)]
    [InlineData("TOP", 0, 0, 1)]
    [InlineData("", 1, -1, 1)]
    [InlineData(null, 1, -1, 1)]
    public void PresetsPlaceTheCameraOnTheirSideOfTheTarget(string camera, double x, double y, double z)
    {
        Assert.Null(ViewpointCameraRules.Describe(camera));
        var offset = ViewpointCameraRules.Offset(camera);
        Assert.Equal((x, y, z), (offset.X, offset.Y, offset.Z));
    }

    [Theory]
    [InlineData("front")]
    [InlineData("plan")]
    public void UnknownPresetsAreRefused(string camera)
    {
        Assert.Equal("camera must be iso, top, north, south, east or west.", ViewpointCameraRules.Describe(camera));
    }

    [Fact]
    public void OnlyTheTopPresetLooksStraightDown()
    {
        Assert.True(ViewpointCameraRules.IsTopDown("top"));
        Assert.False(ViewpointCameraRules.IsTopDown("iso"));
        Assert.False(ViewpointCameraRules.IsTopDown("north"));
        Assert.Equal("iso", ViewpointCameraRules.Normalize(null));
        Assert.Equal("east", ViewpointCameraRules.Normalize(" East "));
    }

    [Theory]
    [InlineData(0, 0, 0, 1)]
    [InlineData(0.7071067811865476, 0, 0, 0.7071067811865476)]
    [InlineData(0.5, 0.5, 0.5, 0.5)]
    public void RollingAViewTurnsTheSceneByTheStepAndPreservesLookDirection(double a, double b, double c, double d)
    {
        var original = new Quaternion((float)a, (float)b, (float)c, (float)d);
        var right = Vector3.Transform(Vector3.UnitX, original);
        var direction = Vector3.Transform(-Vector3.UnitZ, original);

        var once = ViewpointCameraRules.RollInView(a, b, c, d, 5);
        var twice = ViewpointCameraRules.RollInView(once.A, once.B, once.C, once.D, 5);
        var camera = new Quaternion((float)twice.A, (float)twice.B, (float)twice.C, (float)twice.D);
        Assert.True(Vector3.Distance(direction, Vector3.Transform(-Vector3.UnitZ, camera)) < 1e-6f);
        var relative = Vector3.Transform(right, Quaternion.Inverse(camera));
        Assert.Equal(Math.Cos(Math.PI / 18), relative.X, 5);
        Assert.Equal(-Math.Sin(Math.PI / 18), relative.Y, 5);

        var reversed = ViewpointCameraRules.RollInView(twice.A, twice.B, twice.C, twice.D, -10);
        Assert.Equal(a, reversed.A, 12);
        Assert.Equal(b, reversed.B, 12);
        Assert.Equal(c, reversed.C, 12);
        Assert.Equal(d, reversed.D, 12);
    }

    [Fact]
    public void ToolsExposeCameraAndPreserveSectioning()
    {
        var box = JsonNode.Parse(Tool("SectionBoxViewpoint").ProtocolTool.InputSchema.GetRawText())!;
        Assert.Equal("iso", box["properties"]!["camera"]!["default"]!.GetValue<string>());
        var markup = JsonNode.Parse(Tool("MarkupSelection").ProtocolTool.InputSchema.GetRawText())!;
        Assert.False(markup["properties"]!["preserveSectioning"]!["default"]!.GetValue<bool>());
        Assert.Null(new SectionBoxViewpointRequest().Camera);
        Assert.Null(new MarkupSelectionRequest().PreserveSectioning);
    }

    [Fact]
    public void ThePluginKeepsSectioningOnRequestAndUsesThePresetCamera()
    {
        var markup = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "DocumentCommandService.Markup.cs"));
        Assert.Contains("PreserveSectioning", markup, StringComparison.Ordinal);
        Assert.Contains("ViewpointCameraRules.Describe(", markup, StringComparison.Ordinal);
        Assert.Contains("ApplyPresetViewToBox(", markup, StringComparison.Ordinal);
        var camera = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Core", "ViewpointCameraHelper.cs"));
        Assert.Contains("ViewpointCameraRules.Offset(", camera, StringComparison.Ordinal);
        Assert.Contains("ViewpointCameraRules.IsTopDown(", camera, StringComparison.Ordinal);
    }

    private static McpServerTool Tool(string methodName)
    {
        var method = McpReadOnlyMode.RegisteredToolMethods().Single(candidate => candidate.Name == methodName);
        return McpServerTool.Create(method, _ => throw new InvalidOperationException("not invoked"));
    }
}
