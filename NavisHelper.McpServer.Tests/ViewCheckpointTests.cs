using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ViewCheckpointTests
{
    private static ViewpointCameraPlan Camera(double sign = 1)
    {
        ViewpointCameraPresetPlanHelper.Orientation(0.2 * sign, 0.4 * sign, 0.1 * sign, Math.Sqrt(0.79) * sign, out var direction, out var up);
        return new() { Position = new() { X = 10, Y = 20, Z = 30 }, Direction = direction, Up = up,
            Projection = "orthographic", HeightField = 25, FocalDistance = 12 };
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("", "token", true)]
    [InlineData("token", null, true)]
    [InlineData("other", "token", true)]
    [InlineData("token", "token", false)]
    public void MissingStaleOrForeignTokenIsRefusedEvenForPreview(string requested, string stored, bool sameContext) =>
        Assert.Throws<ArgumentException>(() => ViewCheckpointRules.RequireToken(requested, stored, sameContext));

    [Fact]
    public void MatchingTokenAndUnmixedOperationsAreAccepted()
    {
        ViewCheckpointRules.RequireToken("token", "token", true);
        ViewCheckpointRules.Validate(new() { Operation = "capture_view" }, "capture_view");
        ViewCheckpointRules.Validate(new() { Operation = "restore_view", CheckpointId = "token" }, "restore_view");
        foreach (var request in new ViewpointSetCameraRequest[] { new() { Position = new() }, new() { ZoomTo = new() },
            new() { HeightField = 1 }, new() { SaveName = "saved" }, new() { Projection = "ortho" },
            new() { HighlightSelection = true }, new() { SaveAppearanceOverrides = true }, new() { CheckpointId = "token" } })
            Assert.Throws<ArgumentException>(() => ViewCheckpointRules.Validate(request, "capture_view"));
    }

    [Theory]
    [InlineData("projection")]
    [InlineData("position")]
    [InlineData("orientation")]
    [InlineData("height")]
    [InlineData("focal")]
    public void CameraReadbackDetectsEachMismatchAndAcceptsEquivalentQuaternionSigns(string mismatch)
    {
        var expected = Camera(); var observed = Camera(-1);
        Assert.True(ViewCheckpointRules.CameraMatches(expected, observed));
        switch (mismatch)
        {
            case "projection": observed.Projection = "perspective"; break;
            case "position": observed.Position.X += 1; break;
            case "orientation": observed.Up = observed.Direction; break;
            case "height": observed.HeightField += 1; break;
            case "focal": observed.FocalDistance += 1; break;
        }
        Assert.False(ViewCheckpointRules.CameraMatches(expected, observed));
    }

    [Fact]
    public void NativeClippingPayloadsDistinguishAllSupportedModes()
    {
        const string off = "{\"Type\":\"ClipPlaneSet\",\"Enabled\":false}";
        const string planes = "{\"Type\":\"ClipPlaneSet\",\"Enabled\":true,\"Planes\":[{\"Normal\":[0,0,1],\"Distance\":12,\"Enabled\":true}]}";
        const string box = "{\"Type\":\"ClipPlaneSet\",\"Version\":1,\"Enabled\":true,\"OrientedBox\":{\"Type\":\"OrientedBox3D\",\"Version\":1," +
            "\"Box\":[[-1,-2,-3],[1,2,3]],\"Rotation\":[0,0,0.7]}}";
        foreach (var (json, mode) in new[] { (off, "off"), (planes, "planes"), (box, "box") })
        {
            var parsed = NavisHelper.Agent.Services.SectionPlaneClippingJson.Read(json);
            Assert.True(parsed.Readable);
            Assert.Equal(mode, parsed.Mode);
        }
        Assert.Equal(0.7, NavisHelper.Agent.Services.SectionBoxClippingParser.Parse(box).EulerRadians.Z);
        var method = typeof(NavisworksViewpointCameraTools).GetMethod(nameof(NavisworksViewpointCameraTools.ViewpointSetCamera))!;
        Assert.Null(method.GetParameters().Single(p => p.Name == "checkpointId").DefaultValue);
    }

    [Fact]
    public void SectionReadbackDistinguishesDisabledPlanesAndOrientedBoxAndDetectsMismatches()
    {
        double[] off = [], planes = [1, 1, 0, 0, -1, 12], box = [-1, -2, -3, 1, 2, 3, 0, 1, 0, -1, 0, 0, 0, 0, 1];
        foreach (var (mode, values) in new[] { ("off", off), ("planes", planes), ("box", box) })
        {
            Assert.True(ViewCheckpointRules.ClippingMatches(mode, values, mode, values.ToArray()));
            foreach (var other in new[] { "off", "planes", "box" }.Where(other => other != mode))
                Assert.False(ViewCheckpointRules.ClippingMatches(mode, values, other, values));
            for (var i = 0; i < values.Length; i++)
            {
                var changed = values.ToArray(); changed[i] += 0.01;
                Assert.False(ViewCheckpointRules.ClippingMatches(mode, values, mode, changed));
            }
        }
        box[0] = 1e8;
        box[3] = 1e8 + 0.1;
        var shifted = box.ToArray();
        shifted[0] += 0.5;
        shifted[3] += 0.5;
        Assert.False(ViewCheckpointRules.ClippingMatches("box", box, "box", shifted));
        Assert.False(ViewCheckpointRules.ClippingMatches("unreadable", off, "unreadable", off));
        Assert.False(ViewCheckpointRules.ClippingMatches("planes", planes, "planes", []));
    }

    [Theory]
    [InlineData("Capture view", "capture_view")]
    [InlineData("запомни вид", "capture_view")]
    [InlineData("Restore view", "restore_view")]
    [InlineData("верни прежний вид", "restore_view")]
    public void SearchExposesPreviewAndProfileLimitations(string label, string operation)
    {
        var methods = McpReadOnlyMode.RegisteredToolMethods().ToList();
        foreach (var (profile, readOnly, status) in new[] { ("view", false, "available"),
            ("sections", false, "profile_excluded"), ("all", true, "read_only") })
        {
            var active = McpToolProfile.Resolve(profile, methods.Select(McpReadOnlyMode.ToolName).ToList());
            var entry = Assert.Single(NativeActionTools.Search(label, active.ToolNames, new McpReadOnlyMode(readOnly, methods)));
            Assert.Equal(status, entry.Status);
            Assert.Equal("viewpoint_set_camera", entry.Tool);
            if (status == "available") { Assert.Contains("operation=" + operation, entry.Parameters); Assert.Contains("apply=false", entry.Parameters); }
            else Assert.Null(entry.Parameters);
        }
    }

    [Fact]
    public void HostBranchesBeforePlannerAndOwnsOneDisposableSlotWithVerifiedRollback()
    {
        var root = RepositoryPaths.Root;
        var camera = File.ReadAllText(Path.Combine(root, "NavisHelper/Agent/Services/ViewpointCameraCommandService.cs"));
        var service = File.ReadAllText(Path.Combine(root, "NavisHelper/Agent/Services/ViewCheckpointService.cs"));
        var dispatch = camera.IndexOf("_checkpoints.Execute", StringComparison.Ordinal);
        Assert.True(dispatch >= 0 && dispatch < camera.IndexOf("ViewpointCameraPresetPlanHelper.Build", StringComparison.Ordinal));
        foreach (var required in new[] { "ClashIsolationDocumentIdentity.Capture", "Equals(_view, document.ActiveView)", "private Snapshot _slot;",
            "_slot?.Dispose()", "using (var checkpoint = _slot)", "Apply(document, original)", "SectionMatches(original, observed)",
            "SectionBoxClippingParser.Parse", "section.Linked", "plane.Enabled", "CameraStateRestoreFailed" }) Assert.Contains(required, service);
        foreach (var forbidden in new[] { "SavedViewpoints", "CurrentSelection", "SetHidden", "SaveFile" }) Assert.DoesNotContain(forbidden, service);
    }
}
