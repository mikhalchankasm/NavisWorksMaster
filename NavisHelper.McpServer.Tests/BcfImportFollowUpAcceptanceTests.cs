using System;
using System.IO;
using System.Linq;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #785: follow-ups of the BCF import (#773, #774).
// Host behaviour is checked at L3; these tests pin the structure the review asked for.
public sealed class BcfImportFollowUpAcceptanceTests
{
    [Fact]
    public void StatusEdit_FailureBecomesAWarningAndTheImportContinues()
    {
        var method = Method(Host(), "void UpdateBcfClashStatuses(");

        var edit = method.IndexOf("ClashWorkflowService.EditStatus(", StringComparison.Ordinal);
        var tryBlock = method.LastIndexOf("try", edit, StringComparison.Ordinal);
        var catchBlock = method.IndexOf("catch", edit, StringComparison.Ordinal);
        Assert.True(edit > 0 && tryBlock > 0 && catchBlock > edit, "each status edit is its own try/catch unit");
        var handler = method.Substring(catchBlock, method.IndexOf("}", catchBlock, StringComparison.Ordinal) - catchBlock);
        Assert.Contains("AddUniqueWarning(", handler, StringComparison.Ordinal);
        Assert.DoesNotContain("throw", handler, StringComparison.Ordinal);
    }

    [Fact]
    public void StatusImport_ReturnsEarlyWhenNoTopicCarriesAStatus()
    {
        var method = Method(Host(), "void UpdateBcfClashStatuses(");

        var guard = method.IndexOf("return;", StringComparison.Ordinal);
        var enumerate = method.IndexOf("EnumerateResults(", StringComparison.Ordinal);
        // #791: the lookup may be shared with the reveal step; it must then be lazy so this guard still saves the scan.
        Assert.True(guard > 0 && (enumerate < 0 || guard < enumerate), "no clash result is enumerated when no topic status maps");
        if (enumerate < 0)
        {
            Assert.Contains("Lazy<", Host(), StringComparison.Ordinal);
            var lookup = method.IndexOf("clashResults.Value", StringComparison.Ordinal);
            Assert.True(lookup < 0 || guard < lookup, "the lazy lookup is touched only after the early return");
        }
    }

    [Fact]
    public void Rollback_RunsInsideTheCatchAndItsWarningsReachTheError()
    {
        var import = Method(Host(), "SavedViewpointsImportResponse ImportBcfViewpoints(");

        // The outer try/catch/finally of the method is the last finally; #791 nests one inside the loop.
        var outerFinally = import.LastIndexOf("finally", StringComparison.Ordinal);
        var catchStart = import.LastIndexOf("catch", outerFinally, StringComparison.Ordinal);
        var catchBlock = import.Substring(catchStart, outerFinally - catchStart);
        Assert.Contains("RemoveImportedBcfItems(", catchBlock, StringComparison.Ordinal);
        Assert.Contains("throw new AgentCommandException(", catchBlock, StringComparison.Ordinal);
        Assert.Contains("rollbackWarnings)", catchBlock, StringComparison.Ordinal);
    }

    [Fact]
    // #795 (GitHub review of #790): the refresh sets the global status itself and never throws,
    // so it runs first and the import summary is the last status the user sees.
    public void Panel_ShowsTheImportSummaryAfterTheRefresh()
    {
        var workflow = Read("NavisHelper", "WPF", "ClashBcfImportWorkflow.cs");

        // Since #821 the summary is handed to the local mutation refresh, which reloads first and then publishes it.
        Assert.Contains("_scheduleLocalRefresh(\"Panel_Clash_BcfImport_Done_Format\"", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("_refreshClashData(", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("Panel_Clash_RefreshFailedAfterMutation_Format", workflow, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Resources.resx")]
    [InlineData("Resources.ru.resx")]
    public void Panel_FileFilterOffersZipArchives(string file)
    {
        var resx = Read("NavisHelper", "Properties", file);
        var start = resx.IndexOf("name=\"Panel_Clash_BcfImport_FileFilter\"", StringComparison.Ordinal);
        var value = resx.Substring(start, resx.IndexOf("</data>", start, StringComparison.Ordinal) - start);

        Assert.Contains("*.zip", value, StringComparison.Ordinal);
    }

    [Fact]
    public void Host_DispatchesZipArchivesToTheBcfReader()
    {
        var host = Host();
        var dispatch = host.Substring(0, host.IndexOf("ParseSavedViewpointsXml(inputPath", StringComparison.Ordinal));

        Assert.Contains("\".zip\"", dispatch, StringComparison.OrdinalIgnoreCase);
    }

    private static string Host() => string.Concat(Directory.GetFiles(
            Path.Combine(Root(), "NavisHelper", "Agent", "Services"), "DocumentCommandService.Viewpoints.*.cs")
        .OrderBy(path => path, StringComparer.Ordinal).Select(File.ReadAllText));

    private static string Method(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature + " not found");
        var next = source.IndexOf("\n        private ", start + signature.Length, StringComparison.Ordinal);
        return next < 0 ? source.Substring(start) : source.Substring(start, next - start);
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
