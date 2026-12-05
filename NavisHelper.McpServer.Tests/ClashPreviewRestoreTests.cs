using NavisHelper.Core;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Leaving a clash preview must put back the permanent materials it changed and nothing more. The
// restore used to write every captured value back as a new override, so items without an override
// before the preview kept one afterwards.
public sealed class ClashPreviewRestoreTests
{
    [Fact]
    public void TargetUsesCapturedValueOnlyForAttributesThePreviewChanged()
    {
        Assert.Equal(0.4, PreviewMaterialRestorePlan.Target(true, true, 0.4, 0.0, 0.9));
        Assert.Equal(0.0, PreviewMaterialRestorePlan.Target(true, false, 0.4, 0.0, 0.9));
        Assert.Equal(0.9, PreviewMaterialRestorePlan.Target(false, true, 0.4, 0.0, 0.9));
        Assert.False(PreviewMaterialRestorePlan.ColorNeedsOverride(0.2, 0.3, 0.4, 0.2, 0.3, 0.4));
        Assert.True(PreviewMaterialRestorePlan.ColorNeedsOverride(0.2, 0.3, 0.4001, 0.2, 0.3, 0.4));
        Assert.False(PreviewMaterialRestorePlan.TransparencyNeedsOverride(0.5, 0.5 + 1e-9));
        Assert.True(PreviewMaterialRestorePlan.TransparencyNeedsOverride(0.5, 0.0));
    }

    [Fact]
    public void RestoreResetsGeometryItemsInsteadOfOverridingThemWithCapturedValues()
    {
        var clash = Read("ClashPreviewManager.cs");
        foreach (var method in new[] { "private bool ResetOverridesCore(", "private bool RestorePreviousTransparency(" })
        {
            var body = Body(clash, method);
            Assert.Contains("PreviewMaterialRestore.Restore(doc,", body, StringComparison.Ordinal);
            Assert.DoesNotContain("OverridePermanentColor(", body, StringComparison.Ordinal);
            Assert.DoesNotContain("OverridePermanentTransparency(", body, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("Geometry.OriginalColor", clash, StringComparison.Ordinal);
        var restore = Body(Read("PreviewMaterialRestore.cs"), "private static int ResetAndApply(");
        var reset = restore.IndexOf("doc.Models.ResetPermanentMaterials(", StringComparison.Ordinal);
        Assert.True(reset >= 0, "geometry items must be reset, not overridden with their captured values");
        Assert.True(restore.IndexOf("state.ColorOverride)", reset, StringComparison.Ordinal) > reset);
        Assert.True(restore.IndexOf("state.TransparencyOverride)", reset, StringComparison.Ordinal) > reset);
    }

    [Fact]
    public void PreviewItemSetsUseHashLookupsNotCollectionScans()
    {
        // ModelItemCollection.Contains is a linear scan: inside a loop over up to 2000 items per
        // side it made filling and restoring a preview quadratic.
        var clash = Read("ClashPreviewManager.cs");
        Assert.DoesNotContain("_prevTransparentItems.Contains(", clash, StringComparison.Ordinal);
        Assert.DoesNotContain("target.Contains(item)", clash, StringComparison.Ordinal);
        Assert.Contains("!seen.Add(item)", Body(clash, "private static void AddUniqueItem("), StringComparison.Ordinal);
    }

    private static string Read(string file) => File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", file));

    private static string Body(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing: {signature}");
        for (int i = source.IndexOf('{', start), depth = 0; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            if (source[i] == '}' && --depth == 0) return source.Substring(start, i - start + 1);
        }
        throw new InvalidOperationException(signature);
    }
}
