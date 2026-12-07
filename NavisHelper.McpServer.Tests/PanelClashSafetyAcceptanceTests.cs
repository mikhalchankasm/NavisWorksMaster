using System;
using System.IO;
using System.Linq;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #821 part A (post-2.31 audit Z04-01, Z04-02, Z04-06, Z04-08).
// The panel is not compiled into this project, so these are source checks anchored to the methods.
public sealed class PanelClashSafetyAcceptanceTests
{
    private const string OrbitFile = "NavisHelperPanel.ClashOrbitExport.cs";
    private const string OperationsFile = "NavisHelperPanel.Clash.Operations.cs";

    // Z04-01: a cancel after some frames ends as "cancelled", not as an encoded partial GIF.
    [Fact]
    public void OrbitGif_CancelAfterFramesDoesNotEncode()
    {
        var source = ReadWpf(OrbitFile);
        var loopEnd = source.IndexOf("progress.Update((double)(i + 1) / frameCount);", StringComparison.Ordinal);
        Assert.True(loopEnd > 0, "frame loop not found");
        var encode = source.IndexOf("WriteAnimatedGif(framePaths", loopEnd, StringComparison.Ordinal);
        Assert.True(encode > loopEnd, "encode call not found after the frame loop");
        var between = source.Substring(loopEnd, encode - loopEnd);

        Assert.Matches(@"IsCanceled|\bcancell?ed\b", between);
        Assert.Contains("Panel_Clash_Gif_Cancelled", between, StringComparison.Ordinal);
        Assert.Matches(@"""Panel_Clash_Gif_Cancelled""[^;]*;\s*return;", between);
    }

    // Z04-01: the GIF is encoded to a temporary file and moved into place, so a failed encode keeps the old file.
    [Fact]
    public void OrbitGif_EncodesToTemporaryFileThenMoves()
    {
        var source = ReadWpf(OrbitFile);
        var start = source.IndexOf("void WriteAnimatedGif(", StringComparison.Ordinal);
        Assert.True(start > 0, "WriteAnimatedGif not found");
        var body = source.Substring(start);

        Assert.DoesNotContain("File.Create(outputPath)", body, StringComparison.Ordinal);
        Assert.Matches(@"File\.(Move|Replace)\(", body);
    }

    // Z04-08: temporary frame folders are unique per run, not per second.
    [Theory]
    [InlineData(OrbitFile, "\"NavisHelper-ClashOrbitGif-\"")]
    [InlineData("NavisHelperPanel.ClashDiagnostics.cs", "\"NavisHelper-ClashCameraDiag-\"")]
    public void TemporaryFolders_HaveUniqueNames(string file, string prefix)
    {
        var source = ReadWpf(file);
        var at = source.IndexOf(prefix, StringComparison.Ordinal);
        Assert.True(at > 0, prefix + " not found");
        var lineEnd = source.IndexOf('\n', at);
        var line = source.Substring(at, lineEnd - at);

        Assert.Contains("Guid.NewGuid()", line, StringComparison.Ordinal);
    }

    // Z04-02: after the user confirms, the tests are re-read from the document and recounted before deletion.
    [Fact]
    public void DeleteZero_RecountsAfterConfirmation()
    {
        var source = ReadWpf(OperationsFile);
        var method = Slice(source, "private void DeleteZeroClashTests()", "private static string FormatClashTestPreview");
        var afterConfirm = method.Substring(method.IndexOf("MessageBoxResult.Yes", StringComparison.Ordinal));

        Assert.Contains("KeepStillEmptyClashTests(", afterConfirm, StringComparison.Ordinal);
        Assert.Contains("Panel_Clash_DeleteZero_Changed_Format", afterConfirm, StringComparison.Ordinal);

        var helperAt = source.IndexOf("List<ClashTest> KeepStillEmptyClashTests(", StringComparison.Ordinal);
        Assert.True(helperAt > 0, "KeepStillEmptyClashTests declaration not found");
        var helper = source.Substring(helperAt, Math.Min(2500, source.Length - helperAt));
        Assert.Contains("GetClashTests(", helper, StringComparison.Ordinal);
        Assert.Contains(".Children", helper, StringComparison.Ordinal);

        AssertResource("Panel_Clash_DeleteZero_Changed_Format");
    }

    // Z04-06: a cancelled Run All or Delete says so instead of "completed"/"deleted".
    [Theory]
    [InlineData("Panel_Clash_RunAll_Cancelled_Format")]
    [InlineData("Panel_Clash_Delete_Cancelled_Format")]
    public void CancelledBatches_HaveTheirOwnStatus(string key)
    {
        Assert.Contains("\"" + key + "\"", ReadWpf(OperationsFile), StringComparison.Ordinal);
        AssertResource(key);
    }

    [Fact]
    public void SelectedTestOperations_ReportCancellationWithBothCounts()
    {
        const string key = "Panel_Clash_Operation_Cancelled_Format";
        var method = Slice(ReadWpf(OperationsFile), "private void ApplySelectedClashTestOperation(",
            "private static string GetClashOperationCompletedResourceKey(");

        Assert.Matches(@"if\s*\(operationProgress\.IsCanceled\)\s*\{\s*cancelled\s*=\s*true;[^}]*break;", method);
        var refresh = method.IndexOf("RefreshClashResultsAfterTestOperation(", StringComparison.Ordinal);
        Assert.True(refresh > 0);
        var result = method.Substring(refresh);
        Assert.Matches(@"if\s*\(cancelled\)\s*\{\s*SetGlobalStatusResource\(\s*""" + key +
            @"""[^;]*affected\s*,\s*selectedTests\.Count\s*\)[^;]*;\s*\}\s*else", result);
        const string runWithWarning = "Panel_Clash_Operation_Run_CancelledWithWarning_Format";
        Assert.Matches(@"if\s*\(cancelled\s*&&\s*runWarnings\.Count\s*>\s*0\)\s*\{\s*SetGlobalStatusResource\(\s*""" +
            runWithWarning + @"""[^;]*affected\s*,\s*selectedTests\.Count\s*\)", result);
        AssertResource(key);
        AssertResource(runWithWarning);
    }

    private static void AssertResource(string key)
    {
        foreach (var file in new[] { "Resources.resx", "Resources.ru.resx" })
            Assert.Contains("name=\"" + key + "\"", Read("NavisHelper", "Properties", file), StringComparison.Ordinal);
    }

    private static string Slice(string source, string from, string to)
    {
        var start = source.IndexOf(from, StringComparison.Ordinal);
        Assert.True(start >= 0, from + " not found");
        var end = source.IndexOf(to, start, StringComparison.Ordinal);
        Assert.True(end > start, to + " not found");
        return source.Substring(start, end - start);
    }

    private static string ReadWpf(string file) => Read("NavisHelper", "WPF", file);

    private static string Read(params string[] parts)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return File.ReadAllText(Path.Combine(new[] { root!.FullName }.Concat(parts).ToArray()));
    }
}
