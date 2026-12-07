using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NavisHelper.Core.Localization;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #806 (post-2.30 audit F17, F18, T3, T4 and the #803 leftovers).
public sealed class AuditSmallItemsAcceptanceTests
{
    // F17: clash items from another document get their own localized panel status, not the generic failure.
    [Fact]
    public void Preview_ItemsNotInTheLoadedModelsHaveTheirOwnStatus()
    {
        var descriptor = PreviewManagerUiStatusMapper.ForClashPreview(
            new PreviewManagerUiOutcome(PreviewManagerUiOutcomeKind.ClashItemsNotInLoadedModels));

        Assert.Equal("Panel_Clash_Preview_ItemsNotInLoadedModels", descriptor.ResourceKey);
        foreach (var file in new[] { "Resources.resx", "Resources.ru.resx" })
            Assert.Contains("name=\"Panel_Clash_Preview_ItemsNotInLoadedModels\"", Read("NavisHelper", "Properties", file), StringComparison.Ordinal);
        var preview = Read("NavisHelper", "ClashPreviewManager.cs");
        var status = preview.IndexOf("do not belong to the models loaded", StringComparison.Ordinal);
        Assert.Contains("PreviewManagerUiOutcomeKind.ClashItemsNotInLoadedModels", preview.Substring(status, 300), StringComparison.Ordinal);
    }

    // T3: saved-item names go through the shared policy instead of private suffix loops.
    [Theory]
    [InlineData("DocumentCommandService.Viewpoints.Import.cs")]
    [InlineData("ClashSavedViewpointCreationService.cs")]
    public void SavedItemNames_UseTheSharedPolicy(string file)
    {
        var source = Read("NavisHelper", "Agent", "Services", file);

        Assert.Contains("SavedItemNamePolicy.MakeUnique(", source, StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex(@"suffix < 10000|i < 10000"), source);
    }

    // T4: MCP call summaries name the BCF report path and the BCF import counts.
    [Fact]
    public void CallSummaries_MentionBcf()
    {
        var formatter = Read("NavisHelper.McpServer", "Services", "ResponseSummaryFormatter.cs");

        Assert.Contains("BcfPath", formatter, StringComparison.Ordinal);
        Assert.Contains("BcfTopicCount", formatter, StringComparison.Ordinal);
    }

    // #803 leftover: the Saved Viewpoints XML path has a tighter size cap and an item-count cap.
    [Fact]
    public void XmlImport_CapsSizeAndItemCount()
    {
        var host = Read("NavisHelper", "Agent", "Services", "DocumentCommandService.Viewpoints.Import.cs");
        var cap = Regex.Match(host, @"MaxCharactersInDocument\s*=\s*(\d+)L?\s*\*\s*1024\s*\*\s*1024");

        Assert.True(cap.Success, "MaxCharactersInDocument as N * 1024 * 1024");
        Assert.True(int.Parse(cap.Groups[1].Value, CultureInfo.InvariantCulture) <= 64, "at most 64 M characters");
        Assert.Matches(new Regex(@"MaxSavedViewpointXmlItems\s*=\s*100000"), host);
        // Pass-1 review: folders count against the limit even when they are not preserved as plan rows.
        Assert.Matches(new Regex(@"\bxmlItemCount\b"), host);
    }

    // #803 leftover: the per-topic deadline check sits inside the loop body.
    [Fact]
    public void BcfImport_DeadlineCheckIsInsideTheLoopBody()
    {
        var host = Read("NavisHelper", "Agent", "Services", "DocumentCommandService.Viewpoints.Import.cs");
        var loop = host.IndexOf("foreach (var plan in plans.Viewpoints)", StringComparison.Ordinal);
        var statuses = host.IndexOf("UpdateBcfClashStatuses(document", loop, StringComparison.Ordinal);
        var body = host.Substring(loop, host.IndexOf("AddImportPreview(response, preview", loop, StringComparison.Ordinal) - loop);

        Assert.Contains("HostRequestDeadline.Current", body, StringComparison.Ordinal);
        // Pass-1 review: a second check still guards the status write-back after the loop.
        var lastCheck = host.LastIndexOf("HostRequestDeadline.Current", statuses, StringComparison.Ordinal);
        var revealSummary = host.LastIndexOf("Hidden clash items were shown", statuses, StringComparison.Ordinal);
        Assert.True(lastCheck > revealSummary, "a deadline check sits between the topic loop and the status write-back");
    }

    // F18: Python tests do not patch the process environment (restoring it deletes empty native variables on Windows).
    [Theory]
    [InlineData("test_agent_home_isolation.py")]
    [InlineData("test_external_worktree_executor.py")]
    public void PythonTests_DoNotPatchTheProcessEnvironment(string file)
    {
        Assert.DoesNotContain("patch.dict(subject.os.environ", Read("scripts", "tests", file), StringComparison.Ordinal);
    }

    private static string Read(params string[] parts)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return File.ReadAllText(Path.Combine(new[] { root!.FullName }.Concat(parts).ToArray()));
    }
}
