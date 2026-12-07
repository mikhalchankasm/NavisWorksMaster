using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #821 part B (post-2.31 audit Z04-03, Z04-04, Z04-07).
// The panel is not compiled into this project, so these are source checks anchored to the methods.
public sealed class PanelClashStatusAcceptanceTests
{
    private const string LifecycleFile = "NavisHelperPanel.Clash.Lifecycle.cs";

    // Z04-04: result edits suppress the delayed TestsData refresh and publish their status after their own refresh.
    [Theory]
    [InlineData("SetSelectedClashStatus(")]
    [InlineData("SetClashAssignedToPrompt(")]
    [InlineData("AddClashCommentPrompt(")]
    public void ResultEdits_UseTheLocalMutationRefresh(string method)
    {
        var body = Method(ReadWpf(LifecycleFile), method);
        var begin = body.IndexOf("BeginLocalClashMutationRefresh()", StringComparison.Ordinal);
        var apply = body.IndexOf("ClashWorkflowService.Apply", StringComparison.Ordinal);
        var schedule = body.IndexOf("ScheduleLocalClashMutationRefresh(", StringComparison.Ordinal);

        Assert.True(begin >= 0 && apply > begin, method + " must begin the local refresh before applying");
        Assert.True(schedule > apply, method + " must schedule the local refresh after applying");
        Assert.Contains("CancelLocalClashMutationRefresh()", body, StringComparison.Ordinal);
        Assert.DoesNotContain("RefreshClashDataFromDocumentPreservingState(", body, StringComparison.Ordinal);
    }

    // Z04-04 (PR #834 review): the scheduled refresh keeps the selected result, like the preserving refresh.
    [Fact]
    public void ScheduledRefresh_KeepsTheSelectedResult()
    {
        var body = Method(ReadWpf(LifecycleFile),
            "private void ScheduleLocalClashMutationRefresh(\n            ICollection<ClashTestSelection> selectedTests,\n"
            + "            string successResourceKey,\n            Brush successColor,");
        var capture = body.IndexOf("CaptureSelectedClashResult()", StringComparison.Ordinal);
        var dispatch = body.IndexOf("Dispatcher.BeginInvoke(", StringComparison.Ordinal);
        var restore = body.IndexOf("RestoreClashResultSelection(", StringComparison.Ordinal);

        Assert.True(capture > 0 && dispatch > capture, "capture the selected result before the refresh is queued");
        Assert.True(restore > body.IndexOf("OnClashTestSelected();", StringComparison.Ordinal), "restore it after the test is reselected");
    }

    // Z04-04: the BCF import button goes through the same guard instead of its own immediate refresh.
    [Fact]
    public void BcfImport_UsesTheLocalMutationRefresh()
    {
        var shell = ReadWpf("NavisHelperPanel.Clash.Shell.cs");
        var at = shell.IndexOf("new ClashBcfImportWorkflow(", StringComparison.Ordinal);
        Assert.True(at > 0, "workflow construction not found");
        var construction = shell.Substring(at, Math.Min(600, shell.Length - at));
        Assert.Contains("BeginLocalClashMutationRefresh", construction, StringComparison.Ordinal);
        Assert.Contains("ScheduleLocalClashMutationRefresh", construction, StringComparison.Ordinal);

        var workflow = ReadWpf("ClashBcfImportWorkflow.cs");
        Assert.DoesNotContain("_refreshClashData(", workflow, StringComparison.Ordinal);
    }

    // Z04-03: status names reach the dialog and the status bar localized, not as raw enum names.
    [Fact]
    public void StatusNames_AreLocalized()
    {
        var body = Method(ReadWpf(LifecycleFile), "SetSelectedClashStatus(");

        Assert.Contains("\"Panel_Clash_Status_\" + status", body, StringComparison.Ordinal);
        // The engine call ApplyResultUpdates(..., status, ...) keeps the enum; the two user-facing texts must not.
        Assert.DoesNotMatch(new Regex(@"""Panel_Clash_(BulkStatus_Message|StatusUpdated)_Format""[^;]*[,(]\s*status\s*[,)]"), body);
    }

    // Z04-07: the palette reports "Executed" only when the command did not set a status of its own.
    [Fact]
    public void Palette_KeepsTheCommandsOwnStatus()
    {
        var panel = ReadWpf("NavisHelperPanel.cs");
        var setter = Method(panel, "SetGlobalStatusResource(\n            string resourceKey,");
        Assert.Contains("_globalStatusVersion++", setter, StringComparison.Ordinal);

        var execute = panel.Substring(panel.IndexOf("void ExecuteSelection()", StringComparison.Ordinal));
        var executed = execute.IndexOf("\"Panel_CommandPalette_Executed_Format\"", StringComparison.Ordinal);
        Assert.True(executed > 0, "Executed status not found");
        var before = execute.Substring(0, executed);
        Assert.Contains("_globalStatusVersion", before, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"if \(\s*(\w+\s*==\s*_globalStatusVersion|_globalStatusVersion\s*==\s*\w+)\s*\)\s*\{?\s*SetGlobalStatusResource\($"), before.TrimEnd());
    }

    private static string Method(string source, string signature)
    {
        var normalized = source.Replace("\r\n", "\n");
        var start = normalized.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature + " not found");
        var end = normalized.IndexOf("\n        private ", start + signature.Length, StringComparison.Ordinal);
        return normalized.Substring(start, (end > start ? end : normalized.Length) - start);
    }

    private static string ReadWpf(string file) => Read("NavisHelper", "WPF", file);

    private static string Read(params string[] parts)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return File.ReadAllText(Path.Combine(new[] { root!.FullName }.Concat(parts).ToArray()));
    }
}
