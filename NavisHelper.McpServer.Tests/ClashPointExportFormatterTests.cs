using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashPointExportFormatterTests
{
    [Fact]
    public void StreamCsv_WritesDistanceAndOptionalItemPathsAndEscapesValues()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), "nh_clash_points_" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            var rows = new[]
            {
                new ClashPointExportRow
                {
                    TestName = "ATX1 x EK",
                    GroupPath = "0001_ATX1",
                    Status = "Active",
                    DisciplinePair = "ATX1 x EK",
                    ResultHandle = "ct1:r1",
                    ResultName = "Конфликт; \"1\"",
                    DistanceMm = -142.5,
                    GlobalX = 1.25,
                    GlobalY = 2.5,
                    GlobalZ = 3.75,
                    LocalXM = 1.25,
                    LocalYM = 2.5,
                    ElevationM = 3.75,
                    Level = "L1",
                    GridCell = "A1",
                    ItemA = "PIPE;\"100\"",
                    ItemB = "BEAM 200",
                    ItemAPath = "RootA / PIPE;\"100\"",
                    ItemBPath = "RootB / BEAM 200",
                    ItemARoot = "ATX1.rvm",
                    ItemBRoot = "EK.rvm",
                },
            };

            var count = ClashPointExportFormatter.StreamCsv(tempPath, rows, includeItemPaths: true);
            Assert.Equal(1, count);

            var lines = File.ReadAllLines(tempPath);
            Assert.Equal(2, lines.Length);
            Assert.Contains("Distance_mm", lines[0], StringComparison.Ordinal);
            Assert.EndsWith(";ItemAPath;ItemBPath;ItemARoot;ItemBRoot;ResultName", lines[0], StringComparison.Ordinal);
            Assert.Contains(";-142.5;", lines[1], StringComparison.Ordinal);
            Assert.Contains("\"PIPE;\"\"100\"\"\"", lines[1], StringComparison.Ordinal);
            Assert.EndsWith(";ATX1.rvm;EK.rvm;\"Конфликт; \"\"1\"\"\"", lines[1], StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    [Fact]
    public void CsvWithoutPathsAppendsTheNameAndUsesTheExistingTextFieldGuard()
    {
        using var writer = new StringWriter();
        ClashPointExportFormatter.WriteCsvHeader(writer, includeItemPaths: false);
        ClashPointExportFormatter.WriteCsvRow(writer, new ClashPointExportRow
        {
            ItemB = "BEAM",
            ResultName = "=TEST()",
        }, includeItemPaths: false);

        var lines = writer.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.EndsWith(";ItemA;ItemB;ResultName", lines[0], StringComparison.Ordinal);
        Assert.EndsWith(";BEAM;'=TEST()", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void GetHeaders_OmitsPathColumnsWhenIncludeItemPathsIsFalse()
    {
        var headers = ClashPointExportFormatter.GetHeaders(includeItemPaths: false);
        Assert.Contains("Distance_mm", headers);
        Assert.DoesNotContain("ItemAPath", headers);
        Assert.DoesNotContain("ItemARoot", headers);
        Assert.DoesNotContain("ResultName", headers);
    }
}
