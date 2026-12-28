using System.Text.RegularExpressions;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// The panel needs the Navisworks runtime, so these tests check the source wiring that keeps
// long Clash operations (they pump the dispatcher) from being re-entered by user input.
public sealed class PanelClashReentrancyTests
{
    [Fact]
    public void ClashActionButtonsRejectClicksWhileBusyAndAreDisabledWithTheOtherClashControls()
    {
        var source = Read("NavisHelper", "WPF", "NavisHelperPanel.Clash.GroupingEngine.cs");
        var factory = Body(source, "private Button ClashActionButton(");

        Assert.Contains("RegisterClashInteractiveButton(btn);", factory, StringComparison.Ordinal);
        Assert.Matches(
            new Regex(
                @"btn\.Click \+= \(s, e\) =>\s*\{\s*if \(RejectClashInteractiveBusy\([^;]*\)\)\s*return;\s*try\s*\{\s*action\(\);",
                RegexOptions.Singleline),
            factory);
    }

    [Fact]
    public void ClashGridDoubleClickRejectsPreviewWhileBusy()
    {
        var source = Read("NavisHelper", "WPF", "NavisHelperPanel.Clash.Shell.cs");

        Assert.DoesNotContain("MouseDoubleClick += (s, e) => PreviewSelectedClash();", source, StringComparison.Ordinal);
        Assert.Matches(
            new Regex(
                @"_clashGrid\.MouseDoubleClick \+= \(s, e\) =>\s*\{(\s*//[^\n]*)?\s*if \(FindVisualParent<DataGridRow>\([^;]*\) == null\)\s*return;" +
                @"\s*if \(RejectClashInteractiveBusy\([^;]*\)\)\s*return;\s*PreviewSelectedClash\(\);",
                RegexOptions.Singleline),
            source);
    }

    [Fact]
    public void ClashResultMenuItemsRejectClicksWhileBusy()
    {
        var source = Read("NavisHelper", "WPF", "NavisHelperPanel.Clash.GroupingEngine.cs");
        var factory = Body(source, "private MenuItem ClashResultMenuItem(");

        Assert.Matches(
            new Regex(
                @"item\.Click \+= \(s, e\) =>\s*\{\s*(//[^\n]*\n\s*)*if \(RejectClashInteractiveBusy\([^;]*\)\)\s*return;\s*try\s*\{\s*action\(\);",
                RegexOptions.Singleline),
            factory);
    }

    [Fact]
    public void ClashPreviewRefreshTimerWaitsForRunningClashOperation()
    {
        var source = Read("NavisHelper", "WPF", "NavisHelperPanel.Clash.PreviewState.cs");
        var schedule = Body(source, "private void ScheduleClashPreviewRefresh(");

        // The tick must not preview mid-operation; it reschedules itself and previews afterwards.
        Assert.Matches(
            new Regex(
                @"if \(NavisHelper\.Agent\.AgentRuntime\.IsInteractiveBusy\)\s*\{\s*(//[^\n]*\n\s*)*_clashPreviewDebounceTimer\.Start\(\);\s*return;\s*\}" +
                @"\s*PreviewSelectedClash\(\);",
                RegexOptions.Singleline),
            schedule);
    }

    [Fact]
    public void ClashOrbitGifRejectsReentryAndDisablesClashControlsWhileRunning()
    {
        var source = Read("NavisHelper", "WPF", "NavisHelperPanel.ClashOrbitExport.cs");
        var body = Body(source, "private void CreateClashOrbitGif(");

        Assert.Matches(
            new Regex(@"^private void CreateClashOrbitGif\(\)\s*\{\s*(//[^\n]*\n\s*)*if \(RejectClashInteractiveBusy\("),
            body);

        // Nothing that can throw sits between taking the busy scope and the try whose finally releases it.
        Assert.Matches(
            new Regex(
                @"BeginInteractiveOperation\(""Create Clash orbit GIF""\);\s*try\s*\{\s*SetClashInteractiveControlsEnabled\(false\);" +
                @"\s*Directory\.CreateDirectory\(framesDir\);",
                RegexOptions.Singleline),
            body);
        Assert.Matches(
            new Regex(
                @"finally\s*\{.*PanelCleanupGuard\.Run\(\(\) => SetClashInteractiveControlsEnabled\(true\),.*" +
                @"PanelCleanupGuard\.Dispose\(interactiveBusy,",
                RegexOptions.Singleline),
            body);
    }

    [Fact]
    public void SelectionPreviewRecordsOriginalTransparencyOfEveryItemItOverrides()
    {
        var source = Read("NavisHelper", "SelectionPreviewManager.cs");
        var apply = Body(source, "private void ApplyTransparencyToItems(");
        var reset = Body(source, "private bool ResetOverridesCore(");

        // Only the tracked apply path and the restore path may override transparency.
        var rest = source.Replace(apply, string.Empty).Replace(reset, string.Empty);
        Assert.DoesNotContain("OverridePermanentTransparency(", rest, StringComparison.Ordinal);

        // Every item that gets overridden had its original transparency captured first.
        foreach (var list in new[] { "opaque", "transparent" })
        {
            Assert.Matches(
                new Regex(
                    @"if \(TryTrackOriginalTransparency\(originals, item, [^)]*\)\)\s*\{\s*" + list + @"\.Add\(item\);\s*affected\.Add\(item\);",
                    RegexOptions.Singleline),
                apply);
        }

        Assert.Contains("originals[item] = item.Geometry.PermanentTransparency;", Body(source, "private static bool TryTrackOriginalTransparency("),
            StringComparison.Ordinal);
        Assert.Matches(
            new Regex(
                @"_origTransparency = originals;.*_prevTransparentItems = affected;" +
                @".*OverridePermanentTransparency\(transparent, trans\);.*OverridePermanentTransparency\(opaque, 0\);",
                RegexOptions.Singleline),
            apply);
        foreach (var caller in new[]
                 {
                     "private void ApplyContextTransparency(",
                     "public int ApplyFullBoxTransparency(",
                     "public int ApplyTransparencyByFirstLevel(",
                 })
        {
            var body = Body(source, caller);
            Assert.Matches(new Regex(@"ApplyTransparencyToItems\(doc, contextItems, trans, \w+"), body);
        }
    }

    [Fact]
    public void VirtualClashGridRowsUseReferenceSetsInsteadOfNestedScans()
    {
        var source = Read("NavisHelper", "WPF", "NavisHelperPanel.Clash.SelectionGrid.cs");
        var body = Body(source, "private List<ClashResultGridRow> BuildVirtualClashGridRows(");

        Assert.DoesNotContain("object.ReferenceEquals", body, StringComparison.Ordinal);
        Assert.Contains("ClashVirtualGroupMembershipHelper.CreateReferenceSet(source)", body, StringComparison.Ordinal);
        Assert.Contains("ClashVirtualGroupMembershipHelper.CreateReferenceSet<ClashResult>(null)", body, StringComparison.Ordinal);
    }

    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepositoryPaths.Root }.Concat(parts).ToArray()));

    private static string Body(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing: {signature}");
        var open = source.IndexOf('{', start);
        var depth = 0;
        for (var i = open; i < source.Length; i++)
        {
            if (source[i] == '{')
                depth++;
            if (source[i] == '}' && --depth == 0)
                return source.Substring(start, i - start + 1);
        }

        throw new InvalidOperationException(signature);
    }
}
