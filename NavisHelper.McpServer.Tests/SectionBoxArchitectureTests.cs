using System.Reflection;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class SectionBoxArchitectureTests
{
    [Fact]
    public void SelectionSectionBoxKeepsTheCameraOnApplyAndSliderRefresh()
    {
        var root = RepositoryPaths.Root;
        var panel = File.ReadAllText(Path.Combine(root, "NavisHelper", "WPF", "NavisHelperPanel.Selection.cs"));
        var preview = File.ReadAllText(Path.Combine(root, "NavisHelper", "SelectionPreviewManager.cs"));

        Assert.Contains("ApplySelectionSectionBox(true, true);", panel, StringComparison.Ordinal);
        Assert.Contains("ApplySelectionSectionBox(false);", panel, StringComparison.Ordinal);
        Assert.Contains("bool useCurrentSelectionAsAnchor = false", panel, StringComparison.Ordinal);
        Assert.Contains("ApplySelectionSectionBox(true, true, items);", panel, StringComparison.Ordinal);
        Assert.Contains("ShowSelectionCore(true, items);", preview, StringComparison.Ordinal);

        int start = preview.IndexOf("private void ShowSelectionCore(", StringComparison.Ordinal);
        int end = preview.IndexOf("public bool ResetOverrides()", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var apply = preview[start..end];
        Assert.DoesNotContain("CurrentViewpoint", apply, StringComparison.Ordinal);
        Assert.DoesNotContain("ZoomBox", apply, StringComparison.Ordinal);
        Assert.Contains("SectionBoxHelper.SetSectionBox(expandedBox);", apply, StringComparison.Ordinal);
    }

    [Fact]
    public void SelectionAnchorCopiesBoundsBeforeTemporaryTableSelectionIsDisposed()
    {
        var preview = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "SelectionPreviewManager.cs"));
        Assert.Contains("CaptureSelectionAnchor(doc, selection, bbox);", preview, StringComparison.Ordinal);
        Assert.Matches(@"var savedBounds = new BoundingBox3D\(bounds\.Min, bounds\.Max\);[^}]*_selectionAnchorBounds = savedBounds;", preview);
        Assert.DoesNotContain("_selectionAnchorBounds = bbox;", preview, StringComparison.Ordinal);
    }

    [Fact]
    public void McpTools_ExposeCaptureAndReplayAsSeparateTypedOperations()
    {
        var capture = typeof(NavisworksSectionBoxTools).GetMethod(nameof(NavisworksSectionBoxTools.GetCurrentSectionBox));
        var replay = typeof(NavisworksSectionBoxTools).GetMethod(nameof(NavisworksSectionBoxTools.IsolateByBox));

        Assert.NotNull(capture?.GetCustomAttribute<McpServerToolAttribute>());
        Assert.NotNull(replay?.GetCustomAttribute<McpServerToolAttribute>());
        Assert.Equal(typeof(SectionBoxGeometry), replay!.GetParameters()[0].ParameterType);
        Assert.Equal(false, replay.GetParameters().Single(parameter => parameter.Name == "apply").DefaultValue);
        Assert.Equal(
            SectionBoxIsolationLimits.DefaultMaxScannedItems,
            replay.GetParameters().Single(parameter => parameter.Name == "maxScannedItems").DefaultValue);
        Assert.Equal(
            SectionBoxIsolationLimits.DefaultMaxDurationSeconds,
            replay.GetParameters().Single(parameter => parameter.Name == "maxDurationSeconds").DefaultValue);
        Assert.Equal("get_current_section_box", HostCommandNames.GetCurrentSectionBox);
        Assert.Equal("isolate_by_box", HostCommandNames.IsolateByBox);
    }

    [Fact]
    public void IsolateByBox_ExposesOptionalPrunedBranchCountDisabledByDefault()
    {
        var replay = typeof(NavisworksSectionBoxTools).GetMethod(nameof(NavisworksSectionBoxTools.IsolateByBox));
        var parameter = Assert.Single(replay!.GetParameters(), candidate => candidate.Name == "countPrunedBranches");

        Assert.Equal(typeof(bool), parameter.ParameterType);
        Assert.Equal(false, parameter.DefaultValue);
    }

    [Fact]
    public void HostRouter_RegistersBothCommands_AndProgramRegistersSeparateToolContainer()
    {
        var root = RepositoryPaths.Root;
        var router = File.ReadAllText(Path.Combine(root, "NavisHelper", "Agent", "Host", "AgentHostService.CommandRouter.cs"));
        var program = File.ReadAllText(Path.Combine(root, "NavisHelper.McpServer", "Program.cs"));

        Assert.Contains("HostCommandNames.GetCurrentSectionBox", router, StringComparison.Ordinal);
        Assert.Contains("HostCommandNames.IsolateByBox", router, StringComparison.Ordinal);
        Assert.Contains("WithTools<NavisworksSectionBoxTools>()", program, StringComparison.Ordinal);
    }

    [Fact]
    public void CaptureAndPreviewSources_DoNotWriteSectionBoxSelectionOrVisibility()
    {
        var root = RepositoryPaths.Root;
        var capture = File.ReadAllText(Path.Combine(root, "NavisHelper", "Agent", "Services", "SectionBoxCaptureService.cs"));
        var replay = File.ReadAllText(Path.Combine(root, "NavisHelper", "Agent", "Services", "BoxIsolationService.cs"));

        Assert.DoesNotContain("SetClippingPlanes", capture, StringComparison.Ordinal);
        Assert.DoesNotContain("SetHidden", capture, StringComparison.Ordinal);
        Assert.DoesNotContain("CurrentSelection.CopyFrom", capture, StringComparison.Ordinal);
        Assert.True(replay.IndexOf("if (!applyRequested)", StringComparison.Ordinal) < replay.IndexOf("SetHidden(document", StringComparison.Ordinal));
        Assert.Contains("planning.Plan.RevealIndices, false", replay, StringComparison.Ordinal);
        Assert.Contains("planning.Plan.NewlyHiddenIndices, true", replay, StringComparison.Ordinal);
        Assert.Contains("RestoreVisibility(document, traversal.Candidates)", replay, StringComparison.Ordinal);
        Assert.Contains("item and its children", replay, StringComparison.Ordinal);
        Assert.Contains("RecordPrunedSubtree", replay, StringComparison.Ordinal);
        Assert.DoesNotContain("planning.Plan.KeepVisibleIndices, false", replay, StringComparison.Ordinal);
        Assert.DoesNotContain("planning.Plan.HideIndices, true", replay, StringComparison.Ordinal);
        Assert.DoesNotContain("TrySetClippingPlanes", replay, StringComparison.Ordinal);
        Assert.DoesNotContain("SetClippingPlanes", replay, StringComparison.Ordinal);
        Assert.DoesNotContain("GetClippingPlanes", replay, StringComparison.Ordinal);
        Assert.DoesNotContain("Task.Run", replay, StringComparison.Ordinal);
    }

    [Fact]
    public void ReplayDuration_IsWiredThroughBridgeAndFitsHostDispatcherCap()
    {
        var root = RepositoryPaths.Root;
        var bridge = File.ReadAllText(Path.Combine(
            root,
            "NavisHelper.McpServer",
            "Services",
            "HostBridgeClient.SectionBox.cs"));
        var dispatch = File.ReadAllText(Path.Combine(
            root,
            "NavisHelper",
            "Agent",
            "Host",
            "AgentHostService.Dispatch.cs"));
        var operationHistory = File.ReadAllText(Path.Combine(
            root,
            "NavisHelper",
            "Agent",
            "Host",
            "AgentHostService.OperationHistory.cs"));

        Assert.Contains("GetBridgeRequestTimeoutMilliseconds(maxDurationSeconds)", bridge, StringComparison.Ordinal);
        Assert.Contains("ProtocolConstants.MaximumHostRequestTimeoutMilliseconds", dispatch, StringComparison.Ordinal);
        Assert.Contains("Completion is authoritative", operationHistory, StringComparison.Ordinal);
        var maximumBridge = SectionBoxIsolationLimits.GetBridgeRequestTimeoutMilliseconds(
            SectionBoxIsolationLimits.MaximumMaxDurationSeconds);
        Assert.True(maximumBridge <= ProtocolConstants.MaximumHostRequestTimeoutMilliseconds);
    }
}
