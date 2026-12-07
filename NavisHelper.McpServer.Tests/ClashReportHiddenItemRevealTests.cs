using System.Text.RegularExpressions;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #769: a model saved with clash items hidden gave empty report screenshots and viewpoints. The report
// shows hidden clash items (and their hidden ancestors) for each clash or cluster, then hides them again.
public sealed class ClashReportHiddenItemRevealTests
{
    private const string RevealFile = "ClashReportHiddenItemReveal.cs";

    [Fact]
    public void RevealShowsHiddenItemsAndAncestorsOfItem1AndItem2()
    {
        var source = Read("NavisHelper", "Agent", "Services", RevealFile);
        Assert.Contains("internal static class ClashReportHiddenItemReveal", source, StringComparison.Ordinal);
        var reveal = Body(source, "public static ModelItemCollection Reveal(Document document, IEnumerable<ClashResult> results)");
        foreach (var token in new[] { ".Item1", ".Item2", ".Parent", "if (item.IsHidden)", "catch (InvalidOperationException)", ".SetHidden(" })
            Assert.Contains(token, reveal, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"\.SetHidden\(\s*\w+\s*,\s*false\s*\)"), reveal);
        Assert.DoesNotContain("Selection1", reveal, StringComparison.Ordinal);
        Assert.DoesNotContain("Selection2", reveal, StringComparison.Ordinal);
        Assert.DoesNotContain("!item.IsHidden", reveal, StringComparison.Ordinal);
        var restore = Body(source, "public static bool Restore(Document document, ModelItemCollection revealed)");
        Assert.Matches(new Regex(@"\.SetHidden\(\s*revealed\s*,\s*true\s*\);\s*return true;"), restore);
        Assert.Contains("return false;", restore, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ClashReportItemProcessingService.cs", "ClashReportScreenshotSetService.Capture(", false)]
    [InlineData("ClashReportClusterProcessingService.cs", "ClashReportScreenshotSetService.CaptureCluster(", true)]
    public void ProcessingRevealsBeforeArtifactsAndRestoresInFinally(string file, string capture, bool previewFailureThrows)
    {
        var body = Body(Read("NavisHelper", "Agent", "Services", file), "public static ClashReportItemProcessingResult Process<TWorkItem>(");
        var reveal = body.IndexOf("ClashReportHiddenItemReveal.Reveal(document,", StringComparison.Ordinal);
        Assert.True(reveal >= 0, "Reveal call missing");
        Assert.True(reveal < body.IndexOf("SaveCurrentViewpointWithAppearance(", StringComparison.Ordinal), "Reveal must precede the viewpoint");
        Assert.True(reveal < body.IndexOf(capture, StringComparison.Ordinal), "Reveal must precede the screenshot");
        Assert.Matches(new Regex(@"finally\s*\{\s*if \(!ClashReportHiddenItemReveal\.Restore\(document,\s*revealed\)\)\s*\{?\s*"
            + @"(processed\.HiddenItemRestoreFailed = true;\s*)?processed\.Warnings\.Add\("), body);
        // A failed cluster preview throws before any artifact, so it must not count as revealed.
        if (previewFailureThrows)
        {
            var previewCheck = body.IndexOf("if (!preview.LastSuccess)", StringComparison.Ordinal);
            Assert.True(previewCheck >= 0 && previewCheck < reveal, "Reveal must follow the preview check");
        }
        Assert.Contains("processed.RevealedHiddenItems = revealed != null;", body, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportCountsRevealsInOneWarningAndCompilesTheNewType()
    {
        var service = Read("NavisHelper", "Agent", "Services", "ClashReportService.cs");
        Assert.Equal(2, Regex.Matches(service, @"if \(processed\.RevealedHiddenItems\)").Count);
        Assert.Contains("\"Hidden clash items were shown for the viewpoints and screenshots of \"", service, StringComparison.Ordinal);
        Assert.Contains("public bool RevealedHiddenItems;",
            Read("NavisHelper", "Agent", "Services", "ClashReportItemProcessingService.cs"), StringComparison.Ordinal);
        Assert.Contains("<Compile Include=\"Agent\\Services\\" + RevealFile + "\" />",
            Read("NavisHelper", "NavisHelper.csproj"), StringComparison.Ordinal);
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
