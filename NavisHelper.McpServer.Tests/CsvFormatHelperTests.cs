using System.IO;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class CsvFormatHelperTests
{
    private const string FormulaPayload = "=HYPERLINK(\"x\")";

    [Theory]
    [InlineData(null, ',', false, "")]
    [InlineData("plain", ',', false, "plain")]
    [InlineData("a,b", ',', false, "\"a,b\"")]
    [InlineData("a;b", ';', false, "\"a;b\"")]
    [InlineData("a\"b", ',', false, "\"a\"\"b\"")]
    [InlineData("a\r\nb", ',', false, "\"a\r\nb\"")]
    [InlineData("=HYPERLINK(\"x\")", ',', false, "\"'=HYPERLINK(\"\"x\"\")\"")]
    [InlineData("=1+1", ',', false, "'=1+1")]
    [InlineData("+1+1", ';', false, "'+1+1")]
    [InlineData("-2+3", ';', false, "'-2+3")]
    [InlineData("@SUM(A1:A2)", ',', false, "'@SUM(A1:A2)")]
    [InlineData("\t=cmd", ',', false, "'\t=cmd")]
    [InlineData("  =1+1", ',', false, "'  =1+1")]
    [InlineData("\n=1+1", ',', false, "\"'\n=1+1\"")]
    [InlineData("\uFF1D1+1", ',', false, "'\uFF1D1+1")]
    [InlineData("\uFF0B1", ';', false, "'\uFF0B1")]
    [InlineData("\uFF0D1", ';', false, "'\uFF0D1")]
    [InlineData("\uFF20SUM(A1)", ',', false, "'\uFF20SUM(A1)")]
    [InlineData("plain", ';', true, "\"plain\"")]
    public void Escape_QuotesAndNeutralizesFormulaTriggers(string input, char delimiter, bool alwaysQuote, string expected)
    {
        Assert.Equal(expected, CsvFormatHelper.Escape(input, delimiter, alwaysQuote));
    }

    [Theory]
    [InlineData("-3.500", ',', false, "-3.500")]
    [InlineData("-3.300", ';', false, "-3.300")]
    [InlineData("-1e3", ',', false, "-1e3")]
    [InlineData("+5", ',', false, "+5")]
    [InlineData("+1.25E-2", ';', false, "+1.25E-2")]
    [InlineData("-0.5", ';', true, "\"-0.5\"")]
    [InlineData("=SUM(A1)", ',', false, "'=SUM(A1)")]
    [InlineData("-cmd", ',', false, "'-cmd")]
    [InlineData("@x", ',', false, "'@x")]
    [InlineData("-Infinity", ',', false, "'-Infinity")]
    [InlineData("+Infinity", ',', false, "'+Infinity")]
    [InlineData("-5\0", ',', false, "'-5\0")]
    [InlineData("\t-3.500", ',', false, "'\t-3.500")]
    [InlineData("  -3.500", ',', false, "'  -3.500")]
    public void Escape_KeepsFiniteSignedNumbersUnprefixedAndStillGuardsFormulas(
        string input, char delimiter, bool alwaysQuote, string expected)
    {
        Assert.Equal(expected, CsvFormatHelper.Escape(input, delimiter, alwaysQuote));
    }

    [Fact]
    public void Escape_GuardFormulaFalseKeepsNegativeNumbersUnprefixed()
    {
        Assert.Equal("-1.5", CsvFormatHelper.Escape("-1.5", ';', alwaysQuote: false, guardFormula: false));
    }

    [Fact]
    public void AllContractsCsvExporters_NeutralizeFormulaPayloadsAndKeepNumericColumnsNumeric()
    {
        // 1. ClashBboxPlanHelper
        var bboxRow = ClashBboxPlanHelper.BuildCsvRow(new ClashBboxCandidatePair
        {
            Index = 1,
            A = new ClashBboxRootItem { Name = FormulaPayload, Path = "+Root/A" },
            B = new ClashBboxRootItem { Name = "-Pipe", Path = "@Path" },
            CheckedChildPairCount = 2,
            ChildIntersectingPairCount = 1,
            Reason = "=1+2",
        });
        Assert.Contains("\"'=HYPERLINK(\"\"x\"\")\"", bboxRow, StringComparison.Ordinal);
        Assert.Contains(",'+Root/A,'-Pipe,'@Path,2,1,'=1+2", bboxRow, StringComparison.Ordinal);

        // 2. SelectionBoundingBoxExport & SubtreeBoundingBoxExport (negative coords remain numeric!)
        var negBox = new BoundingBoxInfo
        {
            Min = new Point3Info { X = -1.5, Y = -2.25, Z = -3.0 },
            Max = new Point3Info { X = 4.0, Y = 5.0, Z = 6.0 },
        };
        var selBboxRow = SelectionBoundingBoxExportRules.Row(0, FormulaPayload, "Root/A", "a.nwd", negBox);
        Assert.Contains("\"'=HYPERLINK(\"\"x\"\")\"", selBboxRow, StringComparison.Ordinal);
        Assert.EndsWith(",-1.5,-2.25,-3,4,5,6", selBboxRow, StringComparison.Ordinal);

        var subBboxRow = SubtreeBoundingBoxExportRules.Row(0, 2, FormulaPayload, "Root/A", "a.nwd", negBox);
        Assert.Contains("\"'=HYPERLINK(\"\"x\"\")\"", subBboxRow, StringComparison.Ordinal);
        Assert.EndsWith(",-1.5,-2.25,-3,4,5,6", subBboxRow, StringComparison.Ordinal);

        // 3. ClashPointExportFormatter (text columns guarded, numeric columns keep -1.5)
        using var sw = new StringWriter();
        ClashPointExportFormatter.WriteCsvRow(sw, new ClashPointExportRow
        {
            TestName = FormulaPayload,
            GroupPath = "+G1",
            Status = "Active",
            DisciplinePair = "A x B",
            ResultHandle = "ct1:r1",
            DistanceMm = -1.5,
            GlobalX = -2.5,
            GlobalY = -3.5,
            GlobalZ = -4.5,
            LocalXM = -5.5,
            LocalYM = -6.5,
            ElevationM = -7.5,
            Level = "@L1",
            GridCell = "-A1",
            ItemA = FormulaPayload,
            ItemB = "Beam",
            ItemAPath = "=PathA",
            ItemBPath = "+PathB",
            ItemARoot = "-RootA",
            ItemBRoot = "@RootB",
        }, includeItemPaths: true);
        var pointLine = sw.ToString().TrimEnd('\r', '\n');
        Assert.StartsWith("\"'=HYPERLINK(\"\"x\"\")\";'+G1;", pointLine, StringComparison.Ordinal);
        Assert.Contains(";-1.5;-2.5;-3.5;-4.5;-5.5;-6.5;-7.5;'@L1;'-A1;\"'=HYPERLINK(\"\"x\"\")\";Beam;'=PathA;'+PathB;'-RootA;'@RootB",
            pointLine, StringComparison.Ordinal);

        // 4. SubtreeDumpOutputFormatter (always-quoted text columns guarded, negative Depth stays numeric)
        var subtreeRow = SubtreeDumpOutputFormatter.BuildCsvRow(new SubtreeDumpOutputRow
        {
            Name = FormulaPayload,
            DisplayName = "+Disp",
            Depth = -2,
            IsHidden = false,
            Path = "-Root/A",
            SourceFile = "@file.nwd",
        }, includePath: true, includeSourceFile: true);
        Assert.Equal("\"'=HYPERLINK(\"\"x\"\")\";\"'+Disp\";-2;false;\"'-Root/A\";\"'@file.nwd\"", subtreeRow);
    }

    [Fact]
    public void PluginCsvWriters_DelegateToCsvFormatHelperWithoutHandRolledEscaping()
    {
        foreach (var relativePath in new[]
        {
            Path.Combine("NavisHelper", "Agent", "Services", "DocumentCommandService.PropertyReport.cs"),
            Path.Combine("NavisHelper", "Agent", "Services", "DocumentCommandService.Viewpoints.Export.cs"),
            Path.Combine("NavisHelper", "WPF", "NavisHelperPanel.Colors.cs"),
        })
        {
            var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root, relativePath));
            Assert.Contains("CsvFormatHelper.Escape(", source, StringComparison.Ordinal);
            Assert.DoesNotContain("guardFormula: false", source, StringComparison.Ordinal);
            Assert.DoesNotContain(".Replace(\"\\\"\", \"\\\"\\\"\")", source, StringComparison.Ordinal);
        }
    }
}
