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
        AssertCheckedBefore(MethodBody(clash, "private void ProcessNext(string id)"), "operation.CancelRequested", "ActiveDocument");

        var find = Read(ServicesDirectory + "FindItemsJobService.cs");
        Assert.Contains("RequestCancel(", MethodBody(find, "public void CancelForShutdown(string reason)"));
        AssertCheckedBefore(MethodBody(find, "private void ProcessChunk(ActiveJob job)"), "CancelRequested", "ActiveDocument");

        var save = Read(ServicesDirectory + "SaveDocumentJobService.cs");
        Assert.Contains(".Fail(reason", MethodBody(save, "public void CancelForShutdown(string reason)"));
        AssertCheckedBefore(MethodBody(save, "private void RunSave("), "IsCurrentRunningJob(job)", "ActiveDocument");

        var export = Read(ServicesDirectory + "FbxLevelExportJobService.cs");
        Assert.Contains("Fail(job, host, reason);", MethodBody(export, "public void CancelForShutdown(string reason)"));
        AssertCheckedBefore(MethodBody(export, "private void ProcessNext("), "job.IsRunning", "ActiveDocument");
    }

    [Fact]
    public void ColorsByName_reports_a_missing_document_before_using_it()
    {
        var execute = MethodBody(Read("NavisHelper/ColorsByName.cs"), "public override int Execute(");
        var guard = execute.IndexOf("if (doc == null)", StringComparison.Ordinal);
        Assert.True(guard >= 0, "ColorsByName.Execute has no null check for the active document.");
        var firstUse = execute.IndexOf("doc.", StringComparison.Ordinal);
        Assert.True(firstUse < 0 || guard < firstUse, "ColorsByName.Execute uses the document before checking it.");
        Assert.True(guard < execute.IndexOf("ProcessColorLineUniversal(", StringComparison.Ordinal));

        var guardBlock = execute.Substring(guard, execute.IndexOf("return 0;", guard, StringComparison.Ordinal) - guard);
        Assert.Contains("MessageBox.Show(", guardBlock);
        Assert.Contains("GetString(\"HierarchyNoDocument\")", guardBlock);
    }

    private static void AssertCheckedBefore(string body, string check, string documentAccess)
    {
        var checkIndex = body.IndexOf(check, StringComparison.Ordinal);
        var accessIndex = body.IndexOf(documentAccess, StringComparison.Ordinal);
        Assert.True(checkIndex >= 0, "Missing check: " + check);
        Assert.True(accessIndex < 0 || checkIndex < accessIndex, check + " must be checked before " + documentAccess);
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
