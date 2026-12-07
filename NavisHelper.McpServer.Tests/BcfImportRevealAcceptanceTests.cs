using System;
using System.IO;
using System.Linq;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #791: imported viewpoints of clash topics show the clash items
// even when the model hides them, as report viewpoints do since #771. The picture itself is checked at L3.
public sealed class BcfImportRevealAcceptanceTests
{
    [Fact]
    public void Import_RevealsTheClashItemsAroundEachSaveAndRestoresThem()
    {
        var import = Method(Host(), "SavedViewpointsImportResponse ImportBcfViewpoints(");
        var loop = import.Substring(import.IndexOf("foreach (var plan in plans.Viewpoints)", StringComparison.Ordinal));

        var reveal = loop.IndexOf("ClashReportHiddenItemReveal.Reveal(", StringComparison.Ordinal);
        var save = loop.IndexOf("SaveCurrentViewpointWithAppearance(", StringComparison.Ordinal);
        var restore = loop.IndexOf("ClashReportHiddenItemReveal.Restore(", StringComparison.Ordinal);
        Assert.True(reveal > 0 && save > reveal && restore > save, "reveal, save, restore — in that order");
        Assert.Contains("finally", loop.Substring(save, restore - save), StringComparison.Ordinal);
    }

    [Fact]
    public void Import_ReportsHowManyViewpointsShowedHiddenItems()
    {
        var import = Method(Host(), "SavedViewpointsImportResponse ImportBcfViewpoints(");

        Assert.Contains("Hidden clash items were shown", import, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_DoesNotClaimARestoreThatFailed()
    {
        var import = Method(Host(), "SavedViewpointsImportResponse ImportBcfViewpoints(");
        var summary = import.IndexOf("Hidden clash items were shown", StringComparison.Ordinal);
        var guard = import.LastIndexOf("if (", summary, StringComparison.Ordinal);

        Assert.Contains("if (restoreFailedCount == 0)", import.Substring(guard, summary - guard), StringComparison.Ordinal);
        Assert.Contains("restored afterwards", import.Substring(summary, 300), StringComparison.Ordinal);
    }

    // #786 GitHub review: an axis-aligned BCF or report box must not inherit the rotation of the user's current box.
    [Theory]
    [InlineData("DocumentCommandService.Viewpoints.Import.cs")]
    [InlineData("ClashReportItemProcessingService.cs")]
    public void AxisAlignedBoxes_DropTheCurrentRotation(string file)
    {
        var source = File.ReadAllText(Path.Combine(Root(), "NavisHelper", "Agent", "Services", file));
        var helper = File.ReadAllText(Path.Combine(Root(), "NavisHelper", "Core", "SectionBoxHelper.cs"));

        Assert.Contains("SetSectionBox(BoundingBox3D box, bool keepRotation = true)", helper, StringComparison.Ordinal);
        Assert.Contains("keepRotation: false", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ClashResults_AreEnumeratedOnceForRevealAndStatuses()
    {
        var host = Host();

        Assert.Equal(1, Count(host, "ClashWorkflowService.EnumerateResults("));
    }

    private static int Count(string text, string token)
    {
        var count = 0;
        for (var index = text.IndexOf(token, StringComparison.Ordinal); index >= 0; index = text.IndexOf(token, index + 1, StringComparison.Ordinal))
            count++;
        return count;
    }

    private static string Host() => File.ReadAllText(Path.Combine(Root(), "NavisHelper", "Agent", "Services", "DocumentCommandService.Viewpoints.Import.cs"));

    private static string Method(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature + " not found");
        var next = source.IndexOf("\n        private ", start + signature.Length, StringComparison.Ordinal);
        return next < 0 ? source.Substring(start) : source.Substring(start, next - start);
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "NavisHelper.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
