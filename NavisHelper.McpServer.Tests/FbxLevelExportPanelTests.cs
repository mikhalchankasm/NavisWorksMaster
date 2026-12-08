using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #444 slice delta: the panel section for FBX export by Selection Tree level. The plugin cannot
// compile in L0, so the wiring is pinned by source, as FbxLevelExportHostWiringTests does for the
// host side; L2 builds it and L3 on Navisworks 2027 runs it. The one rule that matters most: the
// panel drives the host's own job service, so a panel export and an MCP export share the single
// running-job lock and the same status.
public sealed class FbxLevelExportPanelTests
{
    private static readonly string[] ResourceKeys =
    {
        "Panel_Model_Group_FbxByLevel",
        "Panel_Export_NoFormat_Status",
        "Panel_Datasmith_Unavailable_Status",
        "Panel_Model_FbxFolder_Label",
        "Panel_Model_FbxFolder_Prompt",
        "Panel_Model_FbxOverwrite_Label",
        "Panel_Model_FbxStart_Action",
        "Panel_Model_FbxCancel_Action",
        "Panel_Model_FbxProgress_Status",
        "Panel_Model_FbxCompleted_Status",
        "Panel_Model_FbxCanceled_Status",
        "Panel_Model_FbxFailed_Status",
        "Panel_Model_FbxNoDocument_Status",
        "Panel_Model_FbxUnavailable_Status",
        // epsilon3: the export list (owner, 2026-11-15).
        "Panel_Model_FbxAddSelected_Action",
        "Panel_Model_FbxRemove_Action",
        "Panel_Model_FbxClear_Action",
        "Panel_Model_FbxListCount_Label",
        "Panel_Model_FbxListEmpty_Status",
        "Panel_Model_FbxNothingSelected_Status",
        "Panel_Model_FbxListReset_Status",
    };

    [Fact]
    public void TheSectionIsItsOwnTypeNotAPanelPartial()
    {
        var section = Read("NavisHelper", "WPF", "FbxLevelExportSection.cs");
        Assert.Contains("internal sealed class FbxLevelExportSection : IDisposable", section, StringComparison.Ordinal);
        Assert.Contains("internal UIElement Build()", section, StringComparison.Ordinal);
        Assert.DoesNotContain("partial class NavisHelperPanel", section, StringComparison.Ordinal);

        var project = Read("NavisHelper", "NavisHelper.csproj");
        Assert.Contains(@"<Compile Include=""WPF\FbxLevelExportSection.cs"" />", project, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePanelDrivesTheHostsOwnJobService()
    {
        var section = Read("NavisHelper", "WPF", "FbxLevelExportSection.cs");
        foreach (var expected in new[]
                 {
                     "AgentRuntime.FbxLevelExportJobs", ".Start(", ".Status(", ".Cancel(",
                     // epsilon3: "Add selected" fills a list; Export sends the list.
                     "FbxExportList<ModelItem>", "new FilteredObjectTable<ExportObjectRow>", ".BindTo(OwnerKey(document))",
                     // Reviews of epsilon3: one Document instance survives opening another file, and
                     // reopening the same file keeps its name, so every change of the document's
                     // models bumps a generation in the owner key.
                     "Models.CollectionChanged +=", "_modelsGeneration",
                     "CurrentSelection.SelectedItems", ".Start(document,", "FolderPickerDialog.Show(",
                     "DispatcherTimer", "FbxLevelExportJobStates.Running",
                 })
            Assert.Contains(expected, section, StringComparison.Ordinal);

        var runtime = Read("NavisHelper", "Agent", "AgentRuntime.cs");
        Assert.Contains("FbxLevelExportJobs", runtime, StringComparison.Ordinal);
        var host = Read("NavisHelper", "Agent", "Host", "AgentHostService.cs");
        Assert.Contains("FbxLevelExportJobs => _fbxLevelExportJobService", host, StringComparison.Ordinal);

        // Exactly one job service in the plugin: the host's. A second instance would let a panel
        // export and an MCP export run at once over one document.
        var creations = Directory
            .EnumerateFiles(Path.Combine(RepositoryPaths.Root, "NavisHelper"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Sum(path => Regex.Matches(File.ReadAllText(path), @"new\s+FbxLevelExportJobService\s*\(").Count);
        Assert.Equal(1, creations);
    }

    [Fact]
    public void ExportSendsTheListNotTheCurrentSelection()
    {
        var section = Read("NavisHelper", "WPF", "FbxLevelExportSection.cs");
        int start = section.IndexOf("private void OnStart(", StringComparison.Ordinal);
        int end = section.IndexOf("private void OnCancel(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var onStart = section.Substring(start, end - start);
        Assert.DoesNotContain("CurrentSelection", onStart, StringComparison.Ordinal);
        Assert.Contains(".Items", onStart, StringComparison.Ordinal);
        Assert.Contains(".Start(document, _list.Items, 0,", onStart, StringComparison.Ordinal);
        Assert.Contains("_overwrite.IsChecked == true, formats)", onStart, StringComparison.Ordinal);
        int noFormat = onStart.IndexOf("if (formats == ItemExportFormats.None)", StringComparison.Ordinal);
        int service = onStart.IndexOf("_service = AgentRuntime.FbxLevelExportJobs", StringComparison.Ordinal);
        Assert.True(noFormat >= 0 && service > noFormat);
        Assert.Contains("return;", onStart.Substring(noFormat, service - noFormat), StringComparison.Ordinal);
        Assert.Contains(".BindTo(OwnerKey(document))", onStart, StringComparison.Ordinal);
    }

    // Third Codex review of epsilon3: after a model change the rows still held the old ModelItems,
    // and Remove or a refresh read them before any owner check. The list is now emptied in the
    // models-changed handler itself, and a duplicate-only Add does not rebuild the rows (P3).
    [Fact]
    public void AModelChangeEmptiesTheListAtOnceAndRepeatsDoNotRebuildIt()
    {
        var section = Read("NavisHelper", "WPF", "FbxLevelExportSection.cs");
        int changed = section.IndexOf("private void OnModelsChanged(", StringComparison.Ordinal);
        Assert.True(changed >= 0);
        var handler = section.Substring(changed, section.IndexOf("private ", changed + 10, StringComparison.Ordinal) - changed);
        Assert.Contains("_list.Clear()", handler, StringComparison.Ordinal);
        Assert.Contains("RefreshList()", handler, StringComparison.Ordinal);
        Assert.Contains("Panel_Model_FbxListReset_Status", handler, StringComparison.Ordinal);

        // Fourth review, P2: Save As changes FileName while the models stay valid, so the owner key
        // is the document's identity and the models generation, not its file name or model count.
        int key = section.IndexOf("private string OwnerKey(", StringComparison.Ordinal);
        var ownerKey = section.Substring(key, section.IndexOf("private ", key + 10, StringComparison.Ordinal) - key);
        Assert.Contains("_modelsGeneration", ownerKey, StringComparison.Ordinal);
        Assert.DoesNotContain("FileName", ownerKey, StringComparison.Ordinal);
        Assert.DoesNotContain("Models.Count", ownerKey, StringComparison.Ordinal);

        int add = section.IndexOf("private void OnAddSelected(", StringComparison.Ordinal);
        var onAdd = section.Substring(add, section.IndexOf("private void OnRemove(", add, StringComparison.Ordinal) - add);
        Assert.Contains("var added = _list.Add(", onAdd, StringComparison.Ordinal);
    }

    [Fact]
    public void TheExportTabHostsTheSectionAndThePanelDisposesIt()
    {
        var panel = Read("NavisHelper", "WPF", "NavisHelperPanel.cs");
        Assert.Contains("new FbxLevelExportSection(", panel, StringComparison.Ordinal);
        Assert.Contains("_fbxLevelExportSection.Build()", panel, StringComparison.Ordinal);
        Assert.Contains("_fbxLevelExportSection?.Dispose()", panel, StringComparison.Ordinal);
        var section = Read("NavisHelper", "WPF", "FbxLevelExportSection.cs");
        var dispose = section.Substring(section.IndexOf("public void Dispose()", StringComparison.Ordinal));
        Assert.Contains("CollectionChanged -=", dispose, StringComparison.Ordinal);

        int exportTab = panel.IndexOf("private TabItem CreateExportTab()", StringComparison.Ordinal);
        int colorsTab = panel.IndexOf("private TabItem CreateColorsTab()", StringComparison.Ordinal);
        int build = panel.IndexOf("_fbxLevelExportSection.Build()", StringComparison.Ordinal);
        Assert.True(exportTab >= 0 && exportTab < build && build < colorsTab,
            "The section is added in CreateExportTab.");
    }

    [Fact]
    public void EveryLabelIsAResourceInBothLanguagesAndTheSectionUsesThemAll()
    {
        var neutral = Values("Resources.resx");
        var russian = Values("Resources.ru.resx");
        // Since #486 the section's header is its card's header, set in CreateExportTab.
        var section = Read("NavisHelper", "WPF", "FbxLevelExportSection.cs") +
            Read("NavisHelper", "WPF", "NavisHelperPanel.cs");
        foreach (var key in ResourceKeys)
        {
            Assert.True(neutral.TryGetValue(key, out var en) && !string.IsNullOrWhiteSpace(en), "neutral " + key);
            Assert.True(russian.TryGetValue(key, out var ru) && Regex.IsMatch(ru, "[А-Яа-яЁё]"), "russian " + key);
            Assert.Contains("\"" + key + "\"", section, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PanelTeardownRunsOnDisposeAndFbxJobChangedMarshalsViaDispatcher()
    {
        var plugin = Read("NavisHelper", "NavisHelperDockPanePlugin.cs");
        Assert.Contains("child?.Dispose()", plugin, StringComparison.Ordinal);

        var panel = Read("NavisHelper", "WPF", "NavisHelperPanel.cs");
        var unloadedBody = Body(panel, "private void OnPanelUnloaded(");
        var disposeBody = Body(panel, "public void Dispose()");
        Assert.Contains("Teardown();", unloadedBody, StringComparison.Ordinal);
        Assert.Contains("Teardown();", disposeBody, StringComparison.Ordinal);

        var section = Read("NavisHelper", "WPF", "FbxLevelExportSection.cs");
        var onJobChanged = Body(section, "private void OnJobChanged(");
        Assert.Contains("_root.Dispatcher", onJobChanged, StringComparison.Ordinal);
        Assert.Contains("if (dispatcher.CheckAccess())", onJobChanged, StringComparison.Ordinal);
        Assert.Contains("BeginInvoke(new Action(RefreshStatusFromService))", onJobChanged, StringComparison.Ordinal);
    }

    private static string Body(string source, string signature)
    {
        int start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature + " not found");
        int open = source.IndexOf('{', start), depth = 0;
        for (int i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source.Substring(open, i - open + 1);
        }
        return source.Substring(open);
    }

    private static Dictionary<string, string> Values(string file) =>
        XDocument.Load(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Properties", file))
            .Root!.Elements("data")
            .ToDictionary(data => (string)data.Attribute("name")!, data => (string?)data.Element("value") ?? "");

    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepositoryPaths.Root }.Concat(parts).ToArray()));
}
