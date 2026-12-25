using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.VisualBasic.FileIO;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashPointExportWriterTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("nh-clash-export-");
    private static readonly byte[] Original = { 0, 255, 42, 13, 10 };
    private static readonly XNamespace Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CsvSerializationFailurePreservesExistingBytesAndRemovesStaging(bool includeItemPaths)
    {
        var path = Path.Combine(_folder.FullName, "points.csv");
        File.WriteAllBytes(path, Original);
        var failure = new IOException("Interrupted row enumeration");

        IEnumerable<ClashPointExportRow> FailingRows()
        {
            var row = CreateRows()[0];
            row.TestName = new string('x', 150000); // Exceed the CSV buffer before failing.
            yield return row;
            Assert.Equal(Original, File.ReadAllBytes(path));
            // NTFS may delay length metadata until close. Verify the staging entry and original bytes.
            Assert.Single(_folder.GetFiles(), file => file.FullName != path);
            throw failure;
        }

        Assert.Same(failure, Assert.Throws<IOException>(() =>
            ClashPointExportWriter.WriteCsv(path, FailingRows(), includeItemPaths)));
        Assert.Equal(Original, File.ReadAllBytes(path));
        Assert.Single(_folder.GetFiles());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(11)]
    [InlineData(0xd800)]
    [InlineData(0xdc00)]
    [InlineData(0xfffe)]
    [InlineData(0xffff)]
    public void XlsxInvalidXmlPreservesExistingBytesAndRemovesStaging(int invalidCharacter)
    {
        var path = Path.Combine(_folder.FullName, "points.xlsx");
        File.WriteAllBytes(path, Original);
        var rows = CreateRows();
        rows[1].ItemBPath += (char)invalidCharacter;

        Assert.Throws<XmlException>(() => ClashPointExportWriter.WriteXlsx(path, rows, includeItemPaths: true));
        Assert.Equal(Original, File.ReadAllBytes(path));
        Assert.Single(_folder.GetFiles());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void XlsxInvalidBaseColumnPreservesExistingBytesAndRemovesStaging(bool includeItemPaths)
    {
        var path = Path.Combine(_folder.FullName, "points.xlsx");
        File.WriteAllBytes(path, Original);
        var rows = CreateRows();
        rows[1].TestName = "invalid\0name";

        Assert.Throws<XmlException>(() => ClashPointExportWriter.WriteXlsx(path, rows, includeItemPaths));
        Assert.Equal(Original, File.ReadAllBytes(path));
        Assert.Single(_folder.GetFiles());
    }

    [Theory]
    [InlineData("csv", false, false)]
    [InlineData("csv", false, true)]
    [InlineData("csv", true, false)]
    [InlineData("csv", true, true)]
    [InlineData("xlsx", false, false)]
    [InlineData("xlsx", false, true)]
    [InlineData("xlsx", true, false)]
    [InlineData("xlsx", true, true)]
    public void SuccessfulExportCreatesOrReplacesAndPreservesRowsAndSourceValues(
        string format, bool includeItemPaths, bool existingDestination)
    {
        var path = Path.Combine(_folder.FullName, "Коллизии." + format);
        if (existingDestination)
            File.WriteAllBytes(path, Original);
        var source = CreateRows();
        List<string[]> table;
        if (format == "csv")
        {
            Assert.Equal(source.Count, ClashPointExportWriter.WriteCsv(path, source, includeItemPaths));
            Assert.Equal(new byte[] { 0xef, 0xbb, 0xbf }, File.ReadAllBytes(path)[..3]);
            table = ReadCsv(path);
        }
        else
        {
            ClashPointExportWriter.WriteXlsx(path, source, includeItemPaths);
            using var archive = ZipFile.OpenRead(path);
            Assert.Equal(8, archive.Entries.Count);
            foreach (var entry in archive.Entries)
            {
                using var stream = entry.Open();
                XDocument.Load(stream); // Parse every XML part, including relationships and summaries.
            }
            table = ReadSheet(archive, "sheet1");
            var summary = ReadSheet(archive, "sheet2");
            Assert.Equal(3, summary.Count);
            Assert.Equal(new[] { "Level", "ClashCount" }, summary[0]);
            Assert.Equal(new[] { "L1", "2" }, summary[1]);
            Assert.Equal(new[] { "L2", "1" }, summary[2]);
            var matrix = ReadSheet(archive, "sheet3");
            Assert.Equal(3, matrix.Count);
            Assert.Equal(new[] { "GridCell", "L1", "L2" }, matrix[0]);
            Assert.Equal(new[] { "A1", "1", "1" }, matrix[1]);
            Assert.Equal(new[] { "B2", "1", "0" }, matrix[2]);
        }

        Assert.Equal(source.Count + 1, table.Count);
        Assert.Equal(ClashPointExportFormatter.GetHeaders(includeItemPaths), table[0]);
        for (var index = 0; index < source.Count; index++)
        {
            var row = table[index + 1];
            Assert.Equal(includeItemPaths ? 20 : 16, row.Length);
            Assert.Equal(source[index].TestName, row[0]);
            Assert.Equal(source[index].ResultHandle, row[4]);
            Assert.Equal("-142.5", row[5]);
            Assert.Equal("1.25", row[6]);
            Assert.Equal(format == "csv" ? "'=1+1" : "=1+1", row[14]);
            if (includeItemPaths)
            {
                Assert.Equal(source[index].ItemAPath, row[16]);
                Assert.Equal(source[index].ItemBPath, row[17]);
                Assert.Equal(source[index].ItemARoot, row[18]);
                Assert.Equal(source[index].ItemBRoot, row[19]);
            }
        }
        Assert.Single(_folder.GetFiles());
    }

    [Fact]
    public void CsvStillSkipsNullRowsAndHandlesAnEmptySource()
    {
        var path = Path.Combine(_folder.FullName, "points.csv");
        var row = CreateRows()[0];
        Assert.Equal(1, ClashPointExportWriter.WriteCsv(path, new[] { null, row, null }));
        Assert.Equal(2, ReadCsv(path).Count);
        Assert.Equal(0, ClashPointExportWriter.WriteCsv(path, null));
        Assert.Single(ReadCsv(path));
        Assert.Single(_folder.GetFiles());
    }

    private static List<ClashPointExportRow> CreateRows()
    {
        return Enumerable.Range(1, 3).Select(index => new ClashPointExportRow
        {
            TestName = "Тест; \"A & B <C>\"\n\U0001f600",
            GroupPath = "Group / Child",
            Status = "Active",
            DisciplinePair = "ATX1 x EK",
            ResultHandle = "clash-result:2:" + index,
            DistanceMm = -142.5,
            GlobalX = 1.25,
            GlobalY = 2.5,
            GlobalZ = 3.75,
            LocalXM = 1.25,
            LocalYM = 2.5,
            ElevationM = 3.75,
            Level = index == 3 ? "L2" : "L1",
            GridCell = index == 2 ? "B2" : "A1",
            ItemA = "=1+1",
            ItemB = "BEAM 200",
            ItemAPath = "Root A / PIPE;\"100\"\n& <B>",
            ItemBPath = "Root B / BEAM " + index,
            ItemARoot = "ATX1.rvm",
            ItemBRoot = "ЭК.rvm",
        }).ToList();
    }

    private static List<string[]> ReadCsv(string path)
    {
        using var parser = new TextFieldParser(path, new UTF8Encoding(false, true));
        parser.SetDelimiters(";");
        parser.HasFieldsEnclosedInQuotes = true;
        parser.TrimWhiteSpace = false;
        var rows = new List<string[]>();
        while (!parser.EndOfData)
            rows.Add(parser.ReadFields()!);
        return rows;
    }

    private static List<string[]> ReadSheet(ZipArchive archive, string name)
    {
        using var stream = archive.GetEntry("xl/worksheets/" + name + ".xml")!.Open();
        return XDocument.Load(stream).Descendants(Spreadsheet + "row")
            .Select(row => row.Elements(Spreadsheet + "c")
                .Select(cell => cell.Element(Spreadsheet + "is")!.Element(Spreadsheet + "t")!.Value).ToArray())
            .ToList();
    }

    public void Dispose() => _folder.Delete(true);
}
