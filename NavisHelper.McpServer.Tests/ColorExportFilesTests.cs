using NavisHelper.Core;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// "Export colors" wrote one file per selected item named after the item, so two items whose names
// sanitize to the same file name overwrote each other. It walked every level below the item while
// "Import colors" only resolved three, so deeper entries never applied.
public sealed class ColorExportFilesTests
{
    [Fact]
    public void CollidingNamesGetDistinctStemsAndTheFirstKeepsTheLegacyName()
    {
        var stems = ColorExportFiles.AssignFileStems(new[] { "Pipe", "A/B", "pipe", "A_B", "  ", "Pipe", "Valve" });

        Assert.Equal(new[] { "Pipe", "A_B", "pipe (2)", "A_B (2)", null, "Pipe (3)", "Valve" }, stems);
    }

    [Fact]
    public void StemsDoNotReuseALiteralSuffixedNameOrTheLogFiles()
    {
        var stems = ColorExportFiles.AssignFileStems(new[] { "Pipe (2)", "Pipe", "Pipe", "_export_log", "_IMPORT_LOG" });

        Assert.Equal(new[] { "Pipe (2)", "Pipe", "Pipe (3)", "_export_log (2)", "_IMPORT_LOG (2)" }, stems);
        // An item named "A_B (2)" keeps its own name even when it comes after the duplicate.
        Assert.Equal(new[] { "A_B", "A_B (3)", "A_B (2)" }, ColorExportFiles.AssignFileStems(new[] { "A/B", "A_B", "A_B (2)" }));
    }

    [Fact]
    public void SuffixedStemsFitTheFileNameLimitAndStayLinear()
    {
        var longName = new string('x', 251);
        var stems = ColorExportFiles.AssignFileStems(new[] { longName, longName });
        Assert.Equal(longName, stems[0]);
        Assert.Equal(251, stems[1].Length);
        Assert.EndsWith("x (2)", stems[1], StringComparison.Ordinal);

        var many = ColorExportFiles.AssignFileStems(Enumerable.Repeat("Pipe", 20000).ToList());
        Assert.Equal("Pipe (20000)", many[19999]);
        Assert.Equal(20000, many.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void ImportWalksTheDepthTheExportRecorded()
    {
        Assert.Equal("#depth=all", ColorExportFiles.DepthHeader(null));
        Assert.Equal("#depth=3", ColorExportFiles.DepthHeader(3));
        Assert.Null(ColorExportFiles.ReadMaxDepth(new[] { ColorExportFiles.DepthHeader(null), "Pipe;10,20,30;0" }));
        Assert.Equal(3, ColorExportFiles.ReadMaxDepth(new[] { "", ColorExportFiles.DepthHeader(3), "Pipe;10,20,30;0" }));
    }

    [Fact]
    public void FilesWithoutAHeaderImportAsBefore()
    {
        Assert.Equal(ColorExportFiles.LegacyImportDepth, ColorExportFiles.ReadMaxDepth(new[] { "Pipe;10,20,30;0", "#depth=all" }));
        Assert.Equal(ColorExportFiles.LegacyImportDepth, ColorExportFiles.ReadMaxDepth(new[] { "#depth=deep" }));
        Assert.Equal(ColorExportFiles.LegacyImportDepth, ColorExportFiles.ReadMaxDepth(Array.Empty<string>()));
        Assert.Equal(3, ColorExportFiles.LegacyImportDepth);
        Assert.DoesNotContain(';', ColorExportFiles.DepthHeader(null));
    }

    [Fact]
    public void ExportAndImportShareTheNamingAndDepthRules()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "ExportImportColors.cs"));
        var export = source.Substring(0, source.IndexOf("public class ImportColors", StringComparison.Ordinal));
        var import = source.Substring(export.Length);

        Assert.Contains("ColorExportFiles.AssignFileStems(", export, StringComparison.Ordinal);
        Assert.Contains("fileStems[selIndex - 1] + \".txt\"", export, StringComparison.Ordinal);
        Assert.Contains("ColorExportFiles.DepthHeader(exportedDepth)", export, StringComparison.Ordinal);
        Assert.Contains("ColorExportFiles.AssignFileStems(", import, StringComparison.Ordinal);
        Assert.Contains("ColorExportFiles.ReadMaxDepth(fileLines)", import, StringComparison.Ordinal);
        Assert.DoesNotContain("CollectDescendantsLimited(selectedItem, descendants, 0, 3)", import, StringComparison.Ordinal);
    }
}
