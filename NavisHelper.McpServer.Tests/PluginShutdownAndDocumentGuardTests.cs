using System.Text.RegularExpressions;
using Xunit;

namespace NavisHelper.McpServer.Tests;

/// <summary>
/// Source-scan guards for plugin code that needs the Navisworks runtime: the host must cancel every
/// background job kind when it stops, and ColorsByName must not run without an active document.
/// </summary>
public sealed class PluginShutdownAndDocumentGuardTests
{
    private const string ServicesDirectory = "NavisHelper/Agent/Services/";

    [Fact]
    public void Host_stop_cancels_every_background_job_kind_without_waiting()
    {
        var lifecycle = Read("NavisHelper/Agent/Host/AgentHostService.Lifecycle.cs");
        Assert.Contains("StopBackgroundJobsForShutdown();", MethodBody(lifecycle, "public void Stop()"));

        var shutdown = MethodBody(lifecycle, "private void StopBackgroundJobsForShutdown()");
        Assert.Contains("_clashBatchRunService.CancelAllForShutdown(", shutdown);
        Assert.Contains("_findItemsJobService.CancelForShutdown(", shutdown);
        Assert.Contains("_saveDocumentJobService.CancelForShutdown(", shutdown);
        Assert.Contains("_fbxLevelExportJobService.CancelForShutdown(", shutdown);
        foreach (var blocking in new[] { ".Wait(", ".Join(", "WaitOne(", "Thread.Sleep", ".Result" })
            Assert.DoesNotContain(blocking, shutdown);
    }

    [Fact]
    public void Shutdown_cancellation_marks_jobs_that_their_next_step_checks_first()
    {
        var clash = Read(ServicesDirectory + "ClashBatchRunService.cs");
        var clashCancel = MethodBody(clash, "public void CancelAllForShutdown(string reason)");
        Assert.Contains("operation.CancelRequested = true;", clashCancel);
        Assert.Contains("Complete(operation, \"cancelled\");", clashCancel);
        AssertReturnsBeforeDocument(MethodBody(clash, "private void ProcessNext(string id)"),
            @"if \(operation\.CancelRequested\)\s*\{\s*Complete\(operation, ""cancelled""\);\s*return;");

        var find = Read(ServicesDirectory + "FindItemsJobService.cs");
        Assert.Contains("RequestCancel(", MethodBody(find, "public void CancelForShutdown(string reason)"));
        var chunk = MethodBody(find, "private void ProcessChunk(ActiveJob job)");
        Assert.Contains("shouldCancel = job.State.CancelRequested;", chunk);
        AssertReturnsBeforeDocument(chunk, @"if \(shouldCancel\)\s*\{[^}]*MarkCanceled\([^}]*return;");

        var save = Read(ServicesDirectory + "SaveDocumentJobService.cs");
        Assert.Contains(".Fail(reason", MethodBody(save, "public void CancelForShutdown(string reason)"));
        AssertReturnsBeforeDocument(MethodBody(save, "private void RunSave("), @"if \(!IsCurrentRunningJob\(job\)\)\s*return;");

        var export = Read(ServicesDirectory + "FbxLevelExportJobService.cs");
        Assert.Contains("Fail(job, host, reason);", MethodBody(export, "public void CancelForShutdown(string reason)"));
        AssertReturnsBeforeDocument(MethodBody(export, "private void ProcessNext("), @"if \(!job\.IsRunning\)\s*return;");
    }

    [Fact]
    public void ColorsByName_reports_a_missing_document_before_and_after_the_file_dialog()
    {
        var source = Read("NavisHelper/ColorsByName.cs");
        var guard = MethodBody(source, "private static Document GetActiveDocumentOrWarn()");
        var warning = guard.Substring(guard.IndexOf("if (doc == null)", StringComparison.Ordinal));
        Assert.Contains("MessageBox.Show(", warning);
        Assert.Contains("GetString(\"HierarchyNoDocument\")", warning);

        var execute = MethodBody(source, "public override int Execute(");
        Assert.DoesNotContain("Application.ActiveDocument", execute);
        Assert.Matches(@"^\{\s*//[^\n]*\n\s*if \(GetActiveDocumentOrWarn\(\) == null\)\s*return 0;", execute);
        var dialog = execute.IndexOf("GetColorFilePath(", StringComparison.Ordinal);
        var reread = Regex.Match(execute, @"Document doc = GetActiveDocumentOrWarn\(\);\s*if \(doc == null\)\s*return 0;");
        Assert.True(reread.Success && reread.Index > dialog, "The document is not read and checked again after the dialog.");
        var firstUse = execute.IndexOf("doc.", StringComparison.Ordinal);
        Assert.True(firstUse < 0 || reread.Index < firstUse, "ColorsByName.Execute uses the document before checking it.");
    }

    private static void AssertReturnsBeforeDocument(string body, string earlyReturnPattern)
    {
        var earlyReturn = Regex.Match(body, earlyReturnPattern);
        var accessIndex = body.IndexOf("ActiveDocument", StringComparison.Ordinal);
        Assert.True(earlyReturn.Success, "Missing early return: " + earlyReturnPattern);
        Assert.True(accessIndex < 0 || earlyReturn.Index < accessIndex, earlyReturnPattern + " must return before ActiveDocument");
    }

    private static string Read(string relativePath) =>
        File.ReadAllText(Path.Combine(RepositoryPaths.Root, relativePath)).Replace("\r\n", "\n");

    private static string MethodBody(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, "Method not found: " + signature);
        var open = source.IndexOf('{', start);
        var depth = 0;
        for (var index = open; index < source.Length; index++)
        {
            if (source[index] == '{') depth++;
            else if (source[index] == '}' && --depth == 0)
                return source.Substring(open, index - open + 1);
        }

        throw new InvalidOperationException("Unbalanced braces after " + signature);
    }
}
