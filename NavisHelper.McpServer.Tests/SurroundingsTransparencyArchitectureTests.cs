using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class SurroundingsTransparencyArchitectureTests
{
    [Fact]
    public void ReapplyingForTheSameSelectionUpdatesTheNativeOverrideBeforeAnyInvertOrReset()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Core", "SurroundingsTransparencyPreview.cs"));
        var apply = Body(source, "internal bool Apply(");
        Assert.Matches(@"\Ainternal bool Apply\([^)]*\)\s*\{\s*if \(CanReuseSelection\(document, selection\)\)\s*return SetTransparency\(document, transparency\);" +
            @"\s*var originalSelection = new ModelItemCollection", apply);
        var reuse = Body(source, "private bool CanReuseSelection(");
        Assert.Contains("_appliedSelection.Count != selection.Count", reuse, StringComparison.Ordinal);
        Assert.Contains("Matches(document, roots) && _appliedSelection.IsSelected(selection)", reuse, StringComparison.Ordinal);
        Assert.Contains("requireExact: true", source, StringComparison.Ordinal);

        var update = Body(source, "private bool SetTransparency(");
        Assert.Contains("OverrideTemporaryTransparency(_affected, transparency)", update, StringComparison.Ordinal);
        Assert.DoesNotContain("CaptureMaterials(", update, StringComparison.Ordinal);
        Assert.DoesNotContain(".Invert(", update, StringComparison.Ordinal);
        Assert.Contains("_appliedSelection = null;", Body(source, "internal void Reset()"), StringComparison.Ordinal);
    }

    private static string Body(string source, string signature)
    {
        int start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature);
        int end = source.IndexOf("\n        }", start, StringComparison.Ordinal);
        Assert.True(end > start, signature);
        return source[start..end];
    }
}
