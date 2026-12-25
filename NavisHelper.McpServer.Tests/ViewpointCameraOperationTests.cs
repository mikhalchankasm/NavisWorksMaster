using System.Numerics;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ViewpointCameraOperationTests
{
    private static Point3Info P(double x, double y, double z) => new() { X = x, Y = y, Z = z };
    private static ViewpointCameraPlan Current() => new()
    {
        Position = P(10, 20, 40), Direction = P(0, 0, -1), Up = P(0, 1, 0),
        Projection = "perspective", HeightField = Math.PI / 2, FocalDistance = 10,
    };

    [Theory]
    [InlineData("top", 0, 0, -1, 0, 1, 0, "orthographic")]
    [InlineData("align_x", -1, 0, 0, 0, 0, 1, "perspective")]
    [InlineData("align_y", 0, -1, 0, 0, 0, 1, "perspective")]
    [InlineData("align_z", 0, 0, -1, 0, 1, 0, "perspective")]
    [InlineData("straighten", 0, 0, -1, 0, 1, 0, "perspective")]
    public void PresetsKeepFocusAndDefineAxisSigns(string operation, double x, double y, double z,
        double ux, double uy, double uz, string projection)
    {
        var current = Current();
        var plan = ViewpointCameraPresetPlanHelper.Build(new() { Operation = operation }, current);
        Assert.Equal(projection, plan.Projection);
        Assert.Equal((10d, 20d, 30d), (plan.Target.X, plan.Target.Y, plan.Target.Z));
        Assert.True(ViewpointCameraPresetPlanHelper.OrientationMatches(plan, P(x, y, z), P(ux, uy, uz)));
        Assert.Equal((10d, 20d, 40d), (current.Position.X, current.Position.Y, current.Position.Z));
    }

    [Theory]
    [InlineData("perspective", "perspective")]
    [InlineData("orthographic", "orthographic")]
    [InlineData(" ORTHO ", "orthographic")]
    public void ProjectionKeepsFocalFramingAndReadbackDetectsMismatch(string input, string expected)
    {
        var plan = ViewpointCameraPresetPlanHelper.Build(new() { Operation = "projection", Projection = input }, Current());
        Assert.Equal(expected, plan.Projection);
        Assert.Equal(expected == "perspective" ? Math.PI / 2 : 20, plan.HeightField!.Value, 10);
        Assert.True(ViewpointCameraPresetPlanHelper.ProjectionMatches(plan, expected));
        Assert.False(ViewpointCameraPresetPlanHelper.ProjectionMatches(plan, expected == "perspective" ? "orthographic" : "perspective"));
        Assert.True(ViewpointCameraPresetPlanHelper.OrientationMatches(plan, P(0, 0, -2), P(0, 3, 0)));
        Assert.False(ViewpointCameraPresetPlanHelper.OrientationMatches(plan, P(0, 0, 1), P(0, 1, 0)));
        Assert.False(ViewpointCameraPresetPlanHelper.OrientationMatches(plan, P(0, 0, -1), P(1, 0, 0)));
        var far = Current();
        far.Position = P(1e16, 0, 0);
        far.Direction = P(1, 0, 0);
        far.FocalDistance = 1;
        Assert.Equal(1e16, ViewpointCameraPresetPlanHelper.Build(new() { Operation = "projection", Projection = input }, far).Position.X);
        Assert.Equal(Math.PI / 2, ViewpointCameraPresetPlanHelper.ConvertHeight("orthographic", "perspective", 20, 10), 10);
        var ortho = Current(); ortho.Projection = "orthographic"; ortho.HeightField = 20;
        var back = ViewpointCameraPresetPlanHelper.Build(new() { Operation = "projection", Projection = "perspective" }, ortho);
        Assert.Equal(Math.PI / 2, back.HeightField!.Value, 10);
        Assert.Equal((10d, 20d, 40d), (back.Position.X, back.Position.Y, back.Position.Z));
        Assert.Equal(10, back.FocalDistance);
    }

    [Fact]
    public void TopUsesPlannedBoxMinMaxAndExistingExactValidation()
    {
        var request = new ViewpointSetCameraRequest { Operation = "top", ZoomTo = new()
        {
            BoundingBox = new() { Min = P(0, 2, 4), Max = P(6, 10, 12), Center = P(999, 999, 999) },
        } };
        var plan = ViewpointCameraPresetPlanHelper.Build(request, null);
        Assert.Equal((3d, 6d, 8d), (plan.Target.X, plan.Target.Y, plan.Target.Z));
        Assert.Equal((3d, 6d, 16d), (plan.Position.X, plan.Position.Y, plan.Position.Z));
        Assert.Null(plan.HeightField);
        Assert.NotSame(request.ZoomTo.BoundingBox, plan.ZoomBox);
        request.ZoomTo.BoundingBox.Max.X = 0;
        Assert.Throws<ArgumentException>(() => ViewpointCameraPresetPlanHelper.Build(request, Current()));
    }

    [Fact]
    public void StraightenRemovesRollFromARotatedCameraAndReadbackUsesQuaternionLayout()
    {
        var rotation = Quaternion.CreateFromYawPitchRoll(0.7f, 0.3f, 0.4f);
        ViewpointCameraPresetPlanHelper.Orientation(rotation.X, rotation.Y, rotation.Z, rotation.W, out var direction, out var up);
        var expected = Vector3.Transform(-Vector3.UnitZ, rotation);
        Assert.InRange(Vector3.Distance(expected, new((float)direction.X, (float)direction.Y, (float)direction.Z)), 0, 1e-6f);
        var expectedUp = Vector3.Transform(Vector3.UnitY, rotation);
        Assert.InRange(Vector3.Distance(expectedUp, new((float)up.X, (float)up.Y, (float)up.Z)), 0, 1e-6f);
        var current = Current(); current.Direction = direction; current.Up = up;
        var plan = ViewpointCameraPresetPlanHelper.Build(new() { Operation = "straighten" }, current);
        var forward = Vector3.Normalize(expected);
        var upright = Vector3.Normalize(Vector3.UnitZ - Vector3.Dot(Vector3.UnitZ, forward) * forward);
        Assert.True(ViewpointCameraPresetPlanHelper.OrientationMatches(plan, direction, P(upright.X, upright.Y, upright.Z)));
        Assert.False(ViewpointCameraPresetPlanHelper.OrientationMatches(plan, direction, up));
    }

    [Fact]
    public void MixedOrUnknownOperationsAreRejectedAndExactRemainsDefault()
    {
        ViewpointSetCameraRequest[] invalid =
        [
            new() { Operation = "projection" }, new() { Operation = "front" },
            new() { Operation = "top", Position = P(1, 2, 3) }, new() { Operation = "top", Projection = "orthographic" },
            new() { Operation = "top", Up = P(0, 1, 0) }, new() { Operation = "top", Direction = P(0, 0, -1) },
            new() { Operation = "top", Target = P(0, 0, 0) }, new() { Operation = "top", HeightField = 10 },
            new() { Operation = "align_x", ZoomTo = new() }, new() { Operation = "top", ZoomTo = new() { Point = P(0, 0, 0) } },
        ];
        foreach (var request in invalid) Assert.Throws<ArgumentException>(() => ViewpointCameraPresetPlanHelper.Build(request, Current()));
        var exact = new ViewpointSetCameraRequest { Position = P(0, 0, 10), Target = P(0, 0, 0), Up = P(0, 1, 0), Projection = "ortho" };
        Assert.Equal("exact", exact.Operation);
        Assert.Equal("orthographic", ViewpointCameraPresetPlanHelper.Build(exact, null).Projection);
        exact.Direction = P(0, 0, -1);
        Assert.Throws<ArgumentException>(() => ViewpointCameraPresetPlanHelper.Build(exact, null));
    }

    [Fact]
    public void SchemaAllowsPresetsAndHostMapsCanonicalNamesToMatchingEnums()
    {
        var method = McpReadOnlyMode.RegisteredToolMethods().Single(m => m.Name == "ViewpointSetCamera");
        var schema = JsonNode.Parse(McpServerTool.Create(method, _ => throw new InvalidOperationException()).ProtocolTool.InputSchema.GetRawText())!;
        Assert.Equal("exact", schema["properties"]!["operation"]!["default"]!.GetValue<string>());
        foreach (var name in new[] { "position", "up", "projection" })
            Assert.DoesNotContain(schema["required"]?.AsArray() ?? new JsonArray(), n => n?.GetValue<string>() == name);
        var service = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "ViewpointCameraCommandService.cs"));
        Assert.Matches(@"plan.Projection == ViewpointCameraPlanHelper.Orthographic\s*\? ViewpointProjection.Orthographic\s*: ViewpointProjection.Perspective", service);
        Assert.Contains("response.ProjectionMatches = ViewpointCameraPresetPlanHelper.ProjectionMatches", service);
        Assert.Contains("response.OrientationMatches = ViewpointCameraPresetPlanHelper.OrientationMatches", service);
    }
}
