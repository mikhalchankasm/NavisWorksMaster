using System.Text.Json;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ViewpointCaptureRegressionTests
{
    [Fact]
    public void UpdateFromCurrent_RequiresExplicitOptInAndApply()
    {
        var request = JsonSerializer.Deserialize<CreateViewpointRequest>("{\"Name\":\"Plan\"}")!;
        Assert.NotEqual(true, request.UpdateExisting);
        Assert.NotEqual(true, request.Apply);
        var method = typeof(NavisworksViewpointTools).GetMethod(nameof(NavisworksViewpointTools.CreateViewpoint))!;
        Assert.Equal(false, method.GetParameters().Single(p => p.Name == "updateExisting").DefaultValue);
        Assert.Equal(false, method.GetParameters().Single(p => p.Name == "apply").DefaultValue);

        var preview = JsonSerializer.Deserialize<CreateViewpointRequest>(
            "{\"Name\":\"Plan\",\"UpdateExisting\":true}")!;
        Assert.True(preview.UpdateExisting);
        Assert.NotEqual(true, preview.Apply);
        Assert.NotEqual(true, preview.SaveAppearanceOverrides);
    }

    [Fact]
    public void UpdateResponse_DistinguishesReplacementFromCreation()
    {
        var response = new CreateViewpointResponse { Applied = true, Created = false, Updated = true };
        var copy = JsonSerializer.Deserialize<CreateViewpointResponse>(JsonSerializer.Serialize(response))!;
        Assert.True(copy.Updated);
        Assert.False(copy.Created);
    }

    [Theory]
    [InlineData("Plan", new[] { "Plan", "Other" }, 0, null)]
    [InlineData("plan", new[] { "Other", "PLAN" }, 1, null)]
    [InlineData("Plan", new[] { "Plan detail", "Other/Plan" }, -1, ErrorCodes.SavedViewpointNotFound)]
    [InlineData("Plan", new string[0], -1, ErrorCodes.SavedViewpointNotFound)]
    [InlineData("Plan", new[] { "Plan", "Plan" }, -1, ErrorCodes.SavedItemAmbiguous)]
    [InlineData("Folder", new[] { "Folder", "FOLDER" }, -1, ErrorCodes.SavedItemAmbiguous)]
    public void ExactUpdateTarget_RejectsMissingAndAmbiguousSiblings(
        string name, string[] siblings, int expectedIndex, string? expectedError)
    {
        var index = ViewpointUpdateRules.FindUniqueExactIndex(siblings, name, out var error);
        Assert.Equal(expectedIndex, index);
        Assert.Equal(expectedError, error);
    }

    [Fact]
    public void OverrideCapture_CopiesCameraAndSectionBeforeSavingAndRestoresHighlight()
    {
        var source = Source;
        var capture = source.IndexOf("CaptureRuntimeOverrides()", StringComparison.Ordinal);
        var copy = source.IndexOf("CopyCapturedViewpointCamera(", capture, StringComparison.Ordinal);
        var save = source.IndexOf("SaveCapturedViewpoint(", copy, StringComparison.Ordinal);
        Assert.True(capture >= 0 && copy > capture && save > copy);
        // Assert the complete camera is transferred, including orthographic framing and off-axis offsets.
        foreach (var property in new[]
        {
            "Position", "Rotation", "Projection", "HeightField", "AspectRatio", "FocalDistance",
            "HorizontalScale", "ImageFit", "RightOffsetAtFocalDistance", "UpOffsetAtFocalDistance",
            "RightOffsetFactor", "UpOffsetFactor", "NearDistanceType", "FarDistanceType", "NearDistance",
            "FarDistance", "NearPlaneDistance", "FarPlaneDistance", "ApertureDiameter", "ShutterSpeed",
        })
            Assert.Contains("target." + property + " = current." + property, source, StringComparison.Ordinal);
        Assert.Contains("planes.SetValue(target, planes.GetValue(current, null)", source, StringComparison.Ordinal);
        Assert.Contains("finally", source, StringComparison.Ordinal);
        Assert.Contains("ResetTemporaryMaterials(highlightedItems)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ReplaceFromCurrentView", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Update_ResolvesExactTargetBeforeApplyAndDoesNotCreateFoldersOrAppend()
    {
        var source = Source;
        var resolve = source.IndexOf("ResolveViewpointUpdateTarget(", StringComparison.Ordinal);
        var apply = source.IndexOf("if (apply)", resolve, StringComparison.Ordinal);
        Assert.True(resolve >= 0 && apply > resolve);
        var resolver = source[source.IndexOf("private static SavedViewpoint ResolveViewpointUpdateTarget", StringComparison.Ordinal)..];
        Assert.Contains("ViewpointUpdateRules.FindUniqueExactIndex", resolver, StringComparison.Ordinal);
        Assert.Contains("item is FolderItem", resolver, StringComparison.Ordinal);
        Assert.Contains("item as SavedViewpoint", resolver, StringComparison.Ordinal);
        var save = source[source.IndexOf("private static void SaveCapturedViewpoint", StringComparison.Ordinal)..
            source.IndexOf("private static SavedViewpoint ResolveViewpointUpdateTarget", StringComparison.Ordinal)];
        Assert.Contains("ReplaceWithCopy(targetFolder, index, savedViewpoint)", save, StringComparison.Ordinal);
        Assert.Contains("if (existing == null)", save, StringComparison.Ordinal);
        Assert.Contains("savedViewpoint.Guid = existing.Guid", save, StringComparison.Ordinal);
    }

    [Fact]
    public void CameraSave_ContinuesThroughSharedCapturePath()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root,
            "NavisHelper", "Agent", "Services", "ViewpointCameraCommandService.cs"));
        Assert.Contains("_viewpointCommands.CreateViewpoint", source, StringComparison.Ordinal);
        Assert.Contains("SaveAppearanceOverrides = request.SaveAppearanceOverrides", source, StringComparison.Ordinal);
    }

    private static string Source => File.ReadAllText(Path.Combine(RepositoryPaths.Root,
        "NavisHelper", "Agent", "Services", "DocumentCommandService.ViewportCommands.cs"));
}
