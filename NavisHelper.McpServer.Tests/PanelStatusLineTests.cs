using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #1235. The panel is not compiled into this project, so these are source checks anchored to the methods.
public sealed class PanelStatusLineTests
{
    [Fact]
    public void LongMessage_IsShownInFullInTheTooltipAndClearedWithTheStatus()
    {
        var panel = Read("NavisHelperPanel.cs");
        Assert.Contains("new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap", Method(panel, "private void ApplyGlobalStatusResource("),
            StringComparison.Ordinal);
        Assert.Contains("_globalStatusBar.ToolTip = null;", Method(panel, "private void ClearGlobalStatus("), StringComparison.Ordinal);
    }

    [Fact]
    public void OrangeStatus_IsDrawnInAReadableColour()
    {
        var panel = Read("NavisHelperPanel.cs");
        Assert.Contains("_globalStatusBar.Foreground = StatusForeground(color);", panel, StringComparison.Ordinal);
        var mapping = Method(panel, "private static Brush StatusForeground(");
        Assert.Contains("Colors.Orange", mapping, StringComparison.Ordinal);
        Assert.Contains("Colors.DarkOrange", mapping, StringComparison.Ordinal);
        Assert.Contains("UiTheme.StatusWarningText", mapping, StringComparison.Ordinal);

        var theme = Read("UiTheme.cs");
        var contrast = (Luminance(theme, "PanelBg") + 0.05) / (Luminance(theme, "StatusWarningText") + 0.05);
        Assert.True(contrast >= 4.5, "Contrast is " + contrast.ToString("0.00", CultureInfo.InvariantCulture));
    }

    // WCAG 2 relative luminance.
    private static double Luminance(string theme, string brush)
    {
        var match = Regex.Match(theme, @"Brush " + brush + @" = Rgb\(0x(\w\w), 0x(\w\w), 0x(\w\w)\)");
        Assert.True(match.Success, brush + " not found");
        double Channel(int group)
        {
            var value = int.Parse(match.Groups[group].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(1) + 0.7152 * Channel(2) + 0.0722 * Channel(3);
    }

    private static string Method(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature + " not found");
        var end = source.IndexOf("\n        }\n", start, StringComparison.Ordinal);
        return source.Substring(start, end - start);
    }

    private static string Read(string file)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return File.ReadAllText(Path.Combine(root!.FullName, "NavisHelper", "WPF", file)).Replace("\r\n", "\n");
    }
}
