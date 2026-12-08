using System.Xml.Linq;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Pin the export/import separation and the command strip layout without loading Navisworks.
public sealed class PanelExportTabTests
{
    private static readonly string[] ExportButtons = { "\"save_hierarchy\"", "\"save_nwd2018\"", "\"export_selected_props\"" };

    [Fact]
    public void ViewsComesFirstAndTheExportAndImportTabsAreAdjacent()
    {
        var panel = Read("NavisHelperPanel.cs");
        Assert.Matches(@"_mainTabControl\.Items\.Add\(CreateViewsTab\(\)\);\s*" +
            @"_mainTabControl\.Items\.Add\(CreateExportTab\(\)\);\s*_mainTabControl\.Items\.Add\(CreateImportTab\(\)\);", panel);
        Assert.DoesNotContain("CreateModelTab()", panel, StringComparison.Ordinal);
    }

    [Fact]
    public void TheExportTabHoldsTheExportsAndTheFbxSection()
    {
        var export = Body(AllPanelSources(), "private TabItem CreateExportTab()");
        foreach (var button in ExportButtons)
            Assert.Contains(button, export, StringComparison.Ordinal);
        Assert.Contains("_fbxLevelExportSection.Build()", export, StringComparison.Ordinal);
        Assert.Contains("\"Panel_Tab_Export\"", export, StringComparison.Ordinal);
        Assert.True(Count(export, "CreateGroupCard(") >= 2, "the exports sit in cards");
        Assert.Contains("UiTheme.GroupExport", export, StringComparison.Ordinal);
    }

    [Fact]
    public void EachExportButtonExistsOnceAndImportHasItsOwnCommand()
    {
        var all = AllPanelSources();
        // Count the button calls: the icon map in NavisHelperPanel.Resources.cs also names each icon.
        foreach (var button in ExportButtons)
            Assert.Equal(1, Count(all, "Btn(" + button));
        Assert.Equal(1, Count(all, "_fbxLevelExportSection.Build()"));
        var import = Body(all, "private TabItem CreateImportTab()");
        Assert.DoesNotContain("_fbxLevelExportSection.Build()", import, StringComparison.Ordinal);
        Assert.Contains("CsvAttributeLoader.CSVL", import, StringComparison.Ordinal);
        Assert.DoesNotContain("ImportPslists.CBC", all, StringComparison.Ordinal);
    }

    [Fact]
    public void CommonCommandsAreAboveAllTabsAndViewRotationIsInViews()
    {
        var panel = Read("NavisHelperPanel.cs");
        var all = AllPanelSources();
        var strip = Body(all, "private UIElement CreateQuickActions()");
        Assert.Contains("root.Children.Add(quickActions);", panel, StringComparison.Ordinal);
        Assert.Contains("Grid.SetRow(quickActions, 0);", panel, StringComparison.Ordinal);
        Assert.Contains("Grid.SetRow(_mainTabControl, 1);", panel, StringComparison.Ordinal);
        foreach (var action in new[] { "TreeNavigation.SelectParents", "TreeNavigation.SelectChildren", "SaveSelectionSetSlot(0)", "RecallSelectionSetSlot(0)",
            "OnCreateSearchSelectionSet", "CopySelectedNames.CBC", "ShowSelectionBounds", "FilterModels.COMPANY", "ShowSelectionSectionBox",
            "CreateMarkSelectionButton(width)", "CreateCenterPointsButton(width)", "CreateSelectionNamesButton(width)" })
            Assert.Contains(action, strip, StringComparison.Ordinal);
        var views = Body(all, "private UIElement CreateViewpointsContent()");
        foreach (var command in new[] { "new ViewRotationSection(", "CreateMarkSelectionButton()", "CreateCenterPointsButton()", "CreateSelectionNamesButton()" })
            Assert.Contains(command, views, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBoundsButtonShowsAStatusAndCopyingRequiresThePaletteAction()
    {
        var panel = Read("NavisHelperPanel.cs");
        var selection = Read("NavisHelperPanel.Selection.cs");
        Assert.Contains("ShowSelectionBounds", Body(AllPanelSources(), "private UIElement CreateQuickActions()"), StringComparison.Ordinal);
        Assert.Contains("RegisterPaletteCommand(\"SelectionBounds\", ShowAndCopySelectionBounds);", panel, StringComparison.Ordinal);
        Assert.Contains("ReportSelectionBounds(copyToClipboard: false);", Body(selection, "private void ShowSelectionBounds()"), StringComparison.Ordinal);
        Assert.Contains("ReportSelectionBounds(copyToClipboard: true);", Body(selection, "private void ShowAndCopySelectionBounds()"), StringComparison.Ordinal);
        var report = Body(selection, "private void ReportSelectionBounds(bool copyToClipboard)");
        Assert.Contains("Panel_Selection_BoundsSummary_Format", report, StringComparison.Ordinal);
        Assert.DoesNotContain("MessageBox.Show", report, StringComparison.Ordinal);
    }

    [Fact]
    public void TheExportTabIsLocalized()
    {
        Assert.Equal("Export", Value("Resources.resx", "Panel_Tab_Export"));
        Assert.Equal("Экспорт", Value("Resources.ru.resx", "Panel_Tab_Export"));
        Assert.Equal("Import", Value("Resources.resx", "Panel_Tab_Import"));
        Assert.Equal("Импорт", Value("Resources.ru.resx", "Panel_Tab_Import"));
    }

    // L3 of #444: the panel's shared status line kept "FBX export completed" after Add selected.
    [Fact]
    public void EditingTheFbxListAlsoClearsTheSharedStatusLine()
    {
        var section = File.ReadAllText(Path.Combine(Root(), "NavisHelper", "WPF", "FbxLevelExportSection.cs"));
        Assert.Contains("_clearSharedStatus?.Invoke();", Body(section, "private void ClearStaleStatus()"), StringComparison.Ordinal);
        Assert.Contains("new FbxLevelExportSection(", AllPanelSources(), StringComparison.Ordinal);
    }

    private static string AllPanelSources()
    {
        var folder = Path.Combine(Root(), "NavisHelper", "WPF");
        return string.Join("\n", Directory.GetFiles(folder, "NavisHelperPanel*.cs").OrderBy(f => f, StringComparer.Ordinal).Select(File.ReadAllText));
    }

    private static string Read(string file) => File.ReadAllText(Path.Combine(Root(), "NavisHelper", "WPF", file));

    private static string Body(string source, string signature)
    {
        int start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature + " is present");
        int end = source.IndexOf("\n        }", start, StringComparison.Ordinal);
        return source.Substring(start, end - start);
    }

    private static int Count(string text, string value)
    {
        int count = 0;
        for (int at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    private static string Value(string file, string key)
    {
        var doc = XDocument.Load(Path.Combine(Root(), "NavisHelper", "Properties", file));
        var data = doc.Root!.Elements("data").FirstOrDefault(d => (string?)d.Attribute("name") == key);
        Assert.True(data != null, key + " in " + file);
        return (string?)data!.Element("value") ?? string.Empty;
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return directory!.FullName;
    }
}
