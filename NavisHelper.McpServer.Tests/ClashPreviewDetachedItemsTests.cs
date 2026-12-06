using System.Text.RegularExpressions;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #766: ClashResult.Selection1/2 can hold detached proxy items that sit under an extra unnamed root
// and compare equal to Item1/Item2. Added first, they failed the #659 live-document identity check.
public sealed class ClashPreviewDetachedItemsTests
{
    [Fact]
    public void SideItemsTakeThePrimaryItemBeforeTheSelection()
    {
        var body = Body(Read("NavisHelper", "ClashPreviewManager.cs"), "private static void AddClashSideItems(");
        Assert.Matches(new Regex(
            @"AddGeometryItems\(target,\s*seen,\s*primaryItem\);.*foreach\s*\(var item in sideItems\)\s*AddGeometryItems\(target,\s*seen,\s*item\);",
            RegexOptions.Singleline), body);
    }

    [Fact]
    public void PreviewDropsDetachedItemsBeforeTheEmptyCheck()
    {
        var clash = Read("NavisHelper", "ClashPreviewManager.cs");
        Assert.Matches(new Regex(
            @"AddClashSideItems\(items2,\s*seen2,\s*cr\.Item2,\s*cr\.Selection2\);\s*KeepDocumentItems\(doc,\s*ref items1,\s*ref items2\);" +
            @"\s*if \(\(items1 == null"), Body(clash, "public void ShowClashResult("));
        Assert.Matches(new Regex(@"KeepDocumentItems\(doc,\s*ref items1,\s*ref items2\);\s*if \(items1\.Count == 0 && items2\.Count == 0\)"),
            Body(clash, "public void ShowClashResults("));
        var filter = Body(clash, "private static ModelItemCollection FilterDocumentItems(");
        Assert.Contains("PanelDocumentIdentity.TryIsItemInRootSet(item, roots, out var inRoot) && !inRoot", filter, StringComparison.Ordinal);
        Assert.Contains("PanelDocumentIdentity.CaptureRootSet(doc)", Body(clash, "private static void KeepDocumentItems("), StringComparison.Ordinal);
    }

    [Fact]
    public void FailedPreviewsSayWhy()
    {
        var clash = Read("NavisHelper", "ClashPreviewManager.cs");
        Assert.Matches(new Regex(@"LastStatus = ""[^""]+"";"), Body(clash, "private PanelDocumentIdentity CaptureLivePreviewIdentity("));
        var item = Read("NavisHelper", "Agent", "Services", "ClashReportItemProcessingService.cs");
        Assert.Contains("if (!preview.LastSuccess && !string.IsNullOrWhiteSpace(preview.LastStatus))", item, StringComparison.Ordinal);
    }

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { RepositoryPaths.Root }.Concat(parts).ToArray()));

    private static string Body(string source, string signature)
    {
        var s = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(s >= 0, $"Missing: {signature}");
        var b = source.IndexOf('{', s);
        for (int i = b, d = 0; i < source.Length; i++)
        {
            if (source[i] == '{') d++;
            if (source[i] == '}' && --d == 0) return source.Substring(s, i - s + 1);
        }
        throw new InvalidOperationException(signature);
    }
}
