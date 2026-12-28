using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #1236: the button restores what the previews changed, so it must not promise to remove every color override.
public sealed class PanelResetPreviewTests
{
    [Theory]
    [InlineData("Resources.resx", "Colors set by other commands stay.", "all", "preview")]
    [InlineData("Resources.ru.resx", "Цвета, заданные другими командами, останутся.", "все", "просмотр")]
    public void Texts_NameThePreviewAndWhatStays(string file, string stays, string all, string preview)
    {
        var values = XDocument.Load(Path.Combine(Root(), "NavisHelper", "Properties", file)).Root!.Elements("data")
            .ToDictionary(item => (string)item.Attribute("name")!, item => (string)item.Element("value")!);
        foreach (var key in new[] { "Panel_Colors_ResetOverrides_ToolTip", "Panel_CommandPalette_ResetOverrides_Description" })
        {
            Assert.EndsWith(stays, values[key], StringComparison.Ordinal);
            Assert.Contains(preview, values[key], StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Section Box", values[key], StringComparison.Ordinal);
            Assert.DoesNotContain(" " + all + " ", values[key], StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(values["Panel_ResetOverrides"], values["Panel_CommandPalette_ResetOverrides_Title"]);
        Assert.Contains(preview, values["Panel_ResetOverrides"], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FailedRestore_IsNotReportedAsSuccess()
    {
        var source = File.ReadAllText(Path.Combine(Root(), "NavisHelper", "WPF", "NavisHelperPanel.Colors.cs")).Replace("\r\n", "\n");
        var start = source.IndexOf("private void ResetAllOverrides(", StringComparison.Ordinal);
        var body = source.Substring(start, source.IndexOf("\n        }\n", start, StringComparison.Ordinal) - start);
        Assert.Matches(@"_selMgr\.ResetView\(\);\s*var restored = _selMgr\.LastSuccess;\s*_clashMgr\.ResetView\(\);", body);
        Assert.Contains("restored = _clashMgr.ClearPairIsolation() && restored;", body, StringComparison.Ordinal);
        Assert.Contains("restored = _clashMgr.ResetOverrides() && restored;", body, StringComparison.Ordinal);
        var guard = body.IndexOf("if (restored)", StringComparison.Ordinal);
        var success = body.IndexOf("\"Panel_Colors_OverridesReset\"", StringComparison.Ordinal);
        var failure = body.IndexOf("\"Panel_Colors_OverridesReset_Failed\"", StringComparison.Ordinal);
        Assert.True(guard >= 0 && success > guard && failure > success);
    }

    private static string Root()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return root!.FullName;
    }
}
