using System.Text.RegularExpressions;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #766: ClashResult.Selection1/2 can hold detached proxy items that sit under an extra unnamed root
// and compare equal to Item1/Item2. Collected first, they failed the #659 live-document identity check.
public sealed class ClashPreviewDetachedItemsTests
{
    [Fact]
    public void DetachedItemsNeverEnterThePreviewCollections()
    {
        var clash = Read("NavisHelper", "ClashPreviewManager.cs");
        Assert.Contains("if (target == null || item == null || IsDetachedItem(item, documentRoots))",
            Body(clash, "private static void AddGeometryItems("), StringComparison.Ordinal);
        Assert.Matches(new Regex(@"if \(!IsDetachedItem\(item,\s*documentRoots\)\)\s*AddUniqueItem\(target,\s*seen,\s*item\);"),
            Body(clash, "private static void AddClashSideItems("));
        Assert.Contains("PanelDocumentIdentity.TryIsItemInRootSet(item, documentRoots, out var inRoot) && !inRoot", clash, StringComparison.Ordinal);
        foreach (var method in new[] { "public void ShowClashResult(", "public void ShowClashResults(" })
        {
            var body = Body(clash, method);
            Assert.Contains("var documentRoots = doc == null ? null : PanelDocumentIdentity.CaptureRootSet(doc);", body, StringComparison.Ordinal);
            var calls = Regex.Matches(body, @"AddClashSideItems\([^;]*\);");
            Assert.NotEmpty(calls);
            Assert.All(calls, call => Assert.EndsWith(", documentRoots);", call.Value, StringComparison.Ordinal));
        }
        Assert.Contains("if (groupItem != null && groupItemIsA.HasValue && !IsDetachedItem(groupItem, documentRoots))",
            Body(clash, "public void ShowClashResults("), StringComparison.Ordinal);
        Assert.Contains("AddGeometryItems(items1, seen1, groupItem, documentRoots);", Body(clash, "public void ShowClashResults("),
            StringComparison.Ordinal);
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
