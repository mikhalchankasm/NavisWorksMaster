using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #774 (slice epsilon-3 of #747): the panel's Import BCF button.
// The dialog flow and the created viewpoints are checked at L3 with the owner.
public sealed class PanelBcfImportAcceptanceTests
{
    private static readonly string[] Keys =
    {
        "Panel_Clash_Action_BcfImport",
        "Panel_Clash_Action_BcfImport_ToolTip",
        "Panel_Clash_BcfImport_Title",
        "Panel_Clash_BcfImport_FileFilter",
        "Panel_Clash_BcfImport_Summary_Format",
        "Panel_Clash_BcfImport_Done_Format",
    };

    [Fact]
    public void Panel_KeepsTheWorkflowInItsOwnType()
    {
        Assert.False(File.Exists(Path.Combine(Root(), "NavisHelper", "WPF", "NavisHelperPanel.ClashBcfImport.cs")));
        var workflow = Read("NavisHelper", "WPF", "ClashBcfImportWorkflow.cs");
        Assert.Contains("sealed class ClashBcfImportWorkflow", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("partial class NavisHelperPanel", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void Panel_HasAnImportBcfButtonNextToTheExport()
    {
        var shell = Read("NavisHelper", "WPF", "NavisHelperPanel.Clash.Shell.cs");

        var export = shell.IndexOf("\"Panel_Clash_Action_Bcf\"", StringComparison.Ordinal);
        var import = shell.IndexOf("\"Panel_Clash_Action_BcfImport\"", StringComparison.Ordinal);
        Assert.True(export > 0 && import > export, "the import button follows the export button");
    }

    [Fact]
    public void Panel_PreviewsBeforeApplyingAndAsksAboutStatuses()
    {
        var workflow = Read("NavisHelper", "WPF", "ClashBcfImportWorkflow.cs");
        var handler = workflow.Substring(workflow.IndexOf("ClashBcfImportWorkflow", StringComparison.Ordinal));

        var preview = handler.IndexOf("Apply = false", StringComparison.Ordinal);
        var dialog = handler.IndexOf("MessageBoxButton.YesNoCancel", StringComparison.Ordinal);
        var apply = handler.IndexOf("Apply = true", StringComparison.Ordinal);
        Assert.True(preview > 0 && dialog > preview && apply > dialog, "dry run, then the question, then the apply");
        var guard = handler.IndexOf("if (answer != MessageBoxResult.Yes && answer != MessageBoxResult.No)", dialog, StringComparison.Ordinal);
        var stop = handler.IndexOf("return;", dialog, StringComparison.Ordinal);
        Assert.True(guard > dialog && stop > guard && stop < apply, "only Yes or No reach the apply; Cancel returns first");
        Assert.Contains("SavedViewpointsImport(", handler, StringComparison.Ordinal);
        Assert.Contains("UpdateClashStatus = (answer == MessageBoxResult.Yes)", handler, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Resources.resx")]
    [InlineData("Resources.ru.resx")]
    public void Resources_HaveEveryNewStringInBothLanguages(string file)
    {
        var names = XDocument.Load(Path.Combine(Root(), "NavisHelper", "Properties", file)).Root!
            .Elements("data").Select(element => (string)element.Attribute("name")).ToHashSet();

        foreach (var key in Keys)
            Assert.Contains(key, names);
    }

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root() }.Concat(parts).ToArray()));

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "NavisHelper.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
