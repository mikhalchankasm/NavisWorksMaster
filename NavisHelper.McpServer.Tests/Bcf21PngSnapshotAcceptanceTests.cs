using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for #824 Z05-01 (curator decision): a BCF 2.1 report.bcf stores PNG
// snapshots, as the 2.1 text names them; the report's JPEG screenshots in images\ stay as they are.
public sealed class Bcf21PngSnapshotAcceptanceTests
{
    [Fact]
    public void ReportSnapshots_ReEncodeJpegToPng()
    {
        var writer = Read("NavisHelper", "Agent", "Services", "ClashReportArtifactWriter.cs");
        var start = writer.IndexOf("private static byte[] ConvertToPng(", StringComparison.Ordinal);
        Assert.True(start > 0, "ConvertToPng not found");
        var body = writer.Substring(start, writer.IndexOf("\n        }", start, StringComparison.Ordinal) - start);

        Assert.DoesNotContain("isJpeg || isPng", body, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"if \(isPng\)\s*return bytes;"), body);
        Assert.Contains("ImageFormat.Png", body, StringComparison.Ordinal);
    }

    // A JPEG on disk becomes a larger PNG, so its file size cannot pre-judge the budget; only a PNG file can.
    [Fact]
    public void BudgetPrecheck_TrustsOnlyPngFileSizes()
    {
        var export = Read("NavisHelper.Contracts", "ClashReportBcfExport.cs");
        var at = export.IndexOf("var passesThrough", StringComparison.Ordinal);
        Assert.True(at > 0, "passesThrough not found");
        var line = export.Substring(at, export.IndexOf(';', at) - at);

        Assert.DoesNotContain(".jpg", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".jpeg", line, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(".png", line, StringComparison.OrdinalIgnoreCase);
    }

    private static string Read(params string[] parts)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return File.ReadAllText(Path.Combine(new[] { root!.FullName }.Concat(parts).ToArray())).Replace("\r\n", "\n");
    }
}
