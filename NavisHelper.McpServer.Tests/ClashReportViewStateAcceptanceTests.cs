using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #823 part A (post-2.31 audit Z03-04, Z03-01, Z03-03).
// Plugin services are not compiled into this project; these are source checks. Rotation is checked live at L3.
public sealed class ClashReportViewStateAcceptanceTests
{
    // Z03-04: report and save-viewpoint section boxes are axis-aligned like the BCF box, whatever the user's rotation.
    [Theory]
    [InlineData("ClashReportService.cs")]
    [InlineData("ClashReportMarkerViewService.cs")]
    public void ReportSectionBoxes_DropTheUsersRotation(string file)
    {
        var source = Read("NavisHelper", "Agent", "Services", file);
        var calls = Regex.Matches(source, @"SectionBoxHelper\.SetSectionBox\(([^;]*)\);");

        Assert.NotEmpty(calls);
        foreach (Match call in calls)
            Assert.Contains("keepRotation: false", call.Groups[1].Value, StringComparison.Ordinal);
    }

    // Z03-04: the preview manager's cluster boxes follow a switch that the report previews turn off.
    [Fact]
    public void PreviewManager_RotationFollowsASwitchReportsTurnOff()
    {
        var preview = Read("NavisHelper", "ClashPreviewManager.cs");
        Assert.Contains("public bool KeepSectionBoxRotation { get; set; } = true;", preview, StringComparison.Ordinal);
        var calls = Regex.Matches(preview, @"SectionBoxHelper\.SetSectionBox\(([^;]*)\);");
        Assert.NotEmpty(calls);
        foreach (Match call in calls)
            Assert.Contains("KeepSectionBoxRotation", call.Groups[1].Value, StringComparison.Ordinal);

        var report = Read("NavisHelper", "Agent", "Services", "ClashReportService.cs");
        Assert.Equal(
            Regex.Matches(report, @"new ClashPreviewManager\b").Count,
            Regex.Matches(report, @"KeepSectionBoxRotation = false").Count);
    }

    // Z03-01: redline restore reads the view back and warns when primitives were lost.
    [Fact]
    public void RedlineRestore_ReadsBackAndWarns()
    {
        var source = StateService();
        var restore = Method(source, "private static string RestoreRedlines(");
        var set = restore.IndexOf("SetRedlines(snapshot.Redlines)", StringComparison.Ordinal);
        var readBack = restore.IndexOf("GetRedlines()", StringComparison.Ordinal);

        Assert.True(set > 0 && readBack > set, "RestoreRedlines must read the redlines back after setting them");
        Assert.Matches(@"warnings\.Add\(\s*redline", Method(source, "public static string RestoreAll("));
    }

    // Z03-03: the snapshot owns copies of the viewpoint and selection and releases them after restore.
    [Fact]
    public void Snapshot_IsDisposedAfterRestore()
    {
        Assert.Matches(@"internal sealed class ClashDocumentStateSnapshot\s*:\s*IDisposable", StateService());

        foreach (var (file, variable) in new[]
                 {
                     ("ClashIsolationService.cs", "_originalState"),
                     ("ClashReportService.cs", "originalState"),
                     ("DocumentCommandService.Viewpoints.Import.cs", "snapshot"),
                 })
        {
            var source = Read("NavisHelper", "Agent", "Services", file);
            var disposals = Regex.Matches(source, Regex.Escape(variable) + @"\??\.Dispose\(\)").Count;
            // The report service captures in two paths (report and save-viewpoints); each disposes its own.
            Assert.True(disposals >= (file == "ClashReportService.cs" ? 2 : 1), file + " disposes its snapshot " + disposals + " time(s)");
        }
    }

    private static string StateService() => Read("NavisHelper", "Agent", "Services", "ClashDocumentStateService.cs");

    private static string Method(string source, string signature)
    {
        var normalized = source.Replace("\r\n", "\n");
        var start = normalized.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature + " not found");
        var end = normalized.IndexOf("\n        p", start + signature.Length, StringComparison.Ordinal);
        return normalized.Substring(start, (end > start ? end : normalized.Length) - start);
    }

    private static string Read(params string[] parts)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return File.ReadAllText(Path.Combine(new[] { root!.FullName }.Concat(parts).ToArray()));
    }
}
