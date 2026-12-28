using System;
using System.IO;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #1234. The panel is not compiled into this project, so these are source checks anchored to the methods.
public sealed class PanelClashGridUsabilityTests
{
    [Fact]
    public void Reset_AsksBeforeItClearsTheResults()
    {
        var body = Method("NavisHelperPanel.Clash.Operations.cs", "private void ApplySelectedClashTestOperation(");
        var ask = body.IndexOf("\"Panel_Clash_ResetSelected_Message_Format\"", StringComparison.Ordinal);
        var decline = body.IndexOf("MessageBoxImage.Warning) != MessageBoxResult.Yes)\n                return;", StringComparison.Ordinal);
        var clear = body.IndexOf("TestsClearResults(test)", StringComparison.Ordinal);
        Assert.True(ask >= 0 && decline > ask && clear > decline, "Reset must ask, and No must leave before the results are cleared");
    }

    [Fact]
    public void Distance_SortsByNumber()
    {
        Assert.Contains("Binding(\"Distance\"), SortMemberPath = \"DistanceValue\"", Read("NavisHelperPanel.Clash.Shell.cs"), StringComparison.Ordinal);
        Assert.Contains("public double? DistanceValue { get; set; }", Read("NavisHelperPanel.Clash.SelectionGrid.cs"), StringComparison.Ordinal);
        Assert.Contains("DistanceValue = distance,", Method("NavisHelperPanel.Clash.SelectionGrid.cs", "private ClashResultGridRow CreateRawClashGridRow("),
            StringComparison.Ordinal);
    }

    [Fact]
    public void TextFilters_WaitForAPauseAndReadNamesOnlyWhenNeeded()
    {
        var box = Method("NavisHelperPanel.Clash.GroupingEngine.cs", "private Grid CreateClashColumnFilterContainer(");
        Assert.Contains("ScheduleClashFilterRefresh();", box, StringComparison.Ordinal);
        Assert.DoesNotContain("RefreshClashGridRows();", box, StringComparison.Ordinal);
        Assert.Contains("_clashFilterDebounceTimer?.Stop();", Method("NavisHelperPanel.cs", "private void StopPanelDebounceTimers("), StringComparison.Ordinal);

        var filters = Method("NavisHelperPanel.Clash.SelectionGrid.cs", "private bool PassesClashFilters(");
        foreach (var side in new[] { "A", "B" })
        {
            var guard = filters.IndexOf("HasFilterText(_clashItem" + side + "FilterBox) &&", StringComparison.Ordinal);
            var read = filters.IndexOf("GetClashItemName(result.Selection" + (side == "A" ? "1" : "2"), StringComparison.Ordinal);
            Assert.True(guard >= 0 && read > guard, "Side " + side + " must not be read for an empty filter");
        }
    }

    [Theory]
    [InlineData("NavisHelperPanel.Clash.PreviewState.cs", "private void LoadClashResultsFromChildren(")]
    [InlineData("NavisHelperPanel.Clash.PreviewState.cs", "private void EnsureSelectedClashRowFreshForPreview(")]
    [InlineData("NavisHelperPanel.Clash.cs", "private void RestoreCachedClashGroups(")]
    public void ResultMembership_IsCheckedWithASet(string file, string method)
    {
        var body = Method(file, method);
        Assert.Contains("ClashVirtualGroupMembershipHelper.CreateReferenceSet(", body, StringComparison.Ordinal);
        Assert.DoesNotContain("object.ReferenceEquals(", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Enter_PreviewsAndDoubleClickOutsideARowDoesNothing()
    {
        var keys = Method("NavisHelperPanel.Clash.GroupingEngine.cs", "private void OnClashGridPreviewKeyDown(");
        var enter = keys.IndexOf("e.Key == Key.Enter", StringComparison.Ordinal);
        Assert.True(enter >= 0 && keys.IndexOf("PreviewSelectedClashRows();", StringComparison.Ordinal) > enter);
        Assert.Contains("!(Keyboard.FocusedElement is TextBox)", keys.Substring(enter), StringComparison.Ordinal);

        var shell = Read("NavisHelperPanel.Clash.Shell.cs");
        var handler = shell.Substring(shell.IndexOf("_clashGrid.MouseDoubleClick +=", StringComparison.Ordinal));
        var row = handler.IndexOf("FindVisualParent<DataGridRow>(", StringComparison.Ordinal);
        Assert.True(row >= 0 && row < handler.IndexOf("PreviewSelectedClash();", StringComparison.Ordinal));
    }

    [Fact]
    public void ResultsHiddenByFilters_AreReported()
    {
        var body = Method("NavisHelperPanel.Clash.SelectionGrid.cs", "private void RefreshClashGridRows(");
        Assert.Contains("if (rows.Count == 0 && _loadedResults.Count > 0)", body, StringComparison.Ordinal);
        Assert.Contains("\"Panel_Clash_AllHiddenByFilters_Format\"", body, StringComparison.Ordinal);
    }

    private static string Method(string file, string signature)
    {
        var source = Read(file);
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature + " not found");
        var end = source.IndexOf("\n        private ", start + signature.Length, StringComparison.Ordinal);
        return source.Substring(start, (end > start ? end : source.Length) - start);
    }

    private static string Read(string file)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return File.ReadAllText(Path.Combine(root!.FullName, "NavisHelper", "WPF", file)).Replace("\r\n", "\n");
    }
}
