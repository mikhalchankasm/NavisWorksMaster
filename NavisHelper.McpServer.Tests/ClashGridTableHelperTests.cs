using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashGridTableHelperTests
{
    [Fact]
    public void FormatRowsAsTsv_FormatsHeadersAndRowsForExcelPaste()
    {
        var headers = new[] { "Ст.", "Коллизия", "Имя группы", "Расст.", "A", "B" };
        var rows = new IList<string>[]
        {
            new[] { "Гр.", "0204_105-AC1 (4)", "0204_105-AC1", "4 шт.", "PANEL 1", "[Цилиндр], ATTACHMENT 6" },
            new[] { "Нов.", "Clash 2", "", "-0.050м", "PIPE\tA\r\nLine2", null },
        };

        var tsv = ClashGridTableHelper.FormatRowsAsTsv(headers, rows);

        var expected =
            "Ст.\tКоллизия\tИмя группы\tРасст.\tA\tB\r\n" +
            "Гр.\t0204_105-AC1 (4)\t0204_105-AC1\t4 шт.\tPANEL 1\t[Цилиндр], ATTACHMENT 6\r\n" +
            "Нов.\tClash 2\t\t-0.050м\tPIPE A Line2\t";
        Assert.Equal(expected, tsv);
    }

    [Fact]
    public void PickLongestSamples_ReturnsTopDistinctLongestStrings()
    {
        var samples = ClashGridTableHelper.PickLongestSamples(
            new[] { "a", "bbbb", "cc", "dddddd", "bbbb", "", null, "eeeeeee", "fff" },
            maxSamples: 3);

        Assert.Equal(new[] { "eeeeeee", "dddddd", "bbbb" }, samples);
    }

    [Fact]
    public void ClampColumnWidth_ClampsToMinAndMaxBounds()
    {
        Assert.Equal(40.0, ClashGridTableHelper.ClampColumnWidth(10.0, 40.0, 1200.0));
        Assert.Equal(40.0, ClashGridTableHelper.ClampColumnWidth(double.NaN, 40.0, 1200.0));
        Assert.Equal(1200.0, ClashGridTableHelper.ClampColumnWidth(5000.0, 40.0, 1200.0));
        Assert.Equal(246.0, ClashGridTableHelper.ClampColumnWidth(245.2, 40.0, 1200.0));
    }

    [Fact]
    public void ClashPanelWiresShowSelectedCopyRowsAndAutoFitColumns()
    {
        var root = RepositoryPaths.Root;
        var grouping = File.ReadAllText(Path.Combine(root, "NavisHelper", "WPF", "NavisHelperPanel.Clash.GroupingEngine.cs"));
        var shell = File.ReadAllText(Path.Combine(root, "NavisHelper", "WPF", "NavisHelperPanel.Clash.Shell.cs"));
        var preview = File.ReadAllText(Path.Combine(root, "NavisHelper", "WPF", "NavisHelperPanel.Clash.PreviewState.cs"));

        Assert.Contains("Panel_Clash_Menu_ShowSelected", grouping, StringComparison.Ordinal);
        Assert.Contains("Panel_Clash_Menu_CopyRows", grouping, StringComparison.Ordinal);
        Assert.Contains("Panel_Clash_AutoFitColumns_Button", grouping, StringComparison.Ordinal);
        Assert.Contains("ClashGridTableHelper.FormatRowsAsTsv(", grouping, StringComparison.Ordinal);
        Assert.Contains("SetHorizontalScrollBarVisibility", shell, StringComparison.Ordinal);
        Assert.Contains("PreviewSelectedClashRows", preview, StringComparison.Ordinal);
    }

    [Fact]
    public void PanelWiresSegmentedSwitcherClearButtonsRowCountersAndGroupedActions()
    {
        var root = RepositoryPaths.Root;
        var theme = File.ReadAllText(Path.Combine(root, "NavisHelper", "WPF", "UiTheme.cs"));
        var panel = File.ReadAllText(Path.Combine(root, "NavisHelper", "WPF", "NavisHelperPanel.cs"));
        var shell = File.ReadAllText(Path.Combine(root, "NavisHelper", "WPF", "NavisHelperPanel.Clash.Shell.cs"));
        var grouping = File.ReadAllText(Path.Combine(root, "NavisHelper", "WPF", "NavisHelperPanel.Clash.GroupingEngine.cs"));

        Assert.Contains("BuildSegmentedTrackRadioStyle", theme, StringComparison.Ordinal);
        Assert.Contains("Panel_Colors_Segment_Ai", panel, StringComparison.Ordinal);
        Assert.Contains("Panel_ClearFilter_ToolTip", shell, StringComparison.Ordinal);
        Assert.Contains("Panel_Clash_ActionGroup_View", shell, StringComparison.Ordinal);
        Assert.Contains("Panel_Clash_ActionGroup_Markers", shell, StringComparison.Ordinal);
        Assert.Contains("Panel_Clash_ActionGroup_Export", shell, StringComparison.Ordinal);
        Assert.Contains("Panel_Clash_TestCount_Format", grouping, StringComparison.Ordinal);
        Assert.Contains("Panel_Clash_ResultCount_Format", grouping, StringComparison.Ordinal);
    }
}
