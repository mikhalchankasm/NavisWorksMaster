using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #657: selection_export_properties wrote "Double:0,660000026226044" and unsized columns.
public sealed class SelectionPropertyValueFormatterTests
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    [Fact]
    public void FormatNumber_WritesAFloatPropertyAsItsShortForm()
    {
        double stored = 0.66f;

        WithCulture("ru-RU", () => Assert.Equal("0.66", SelectionPropertyValueFormatter.FormatNumber(stored)));
    }

    [Theory]
    [InlineData(0.1, "0.1")]
    [InlineData(3.0, "3")]
    [InlineData(-2.5, "-2.5")]
    [InlineData(1234.5, "1234.5")]
    [InlineData(12345678.0, "12345678")]
    [InlineData(0.0, "0")]
    public void FormatNumber_IsInvariantAndDropsFloatNoise(double value, string expected)
    {
        WithCulture("ru-RU", () => Assert.Equal(expected, SelectionPropertyValueFormatter.FormatNumber(value)));
    }

    [Fact]
    public void FormatNumber_KeepsEveryDigitOfATrueDouble()
    {
        var value = 0.660000026226044;

        var text = SelectionPropertyValueFormatter.FormatNumber(value);

        Assert.Equal(value, double.Parse(text, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void TypedValues_HaveNoVariantPrefix()
    {
        WithCulture("ru-RU", () =>
        {
            Assert.Equal("False", SelectionPropertyValueFormatter.FormatBoolean(false));
            Assert.Equal("True", SelectionPropertyValueFormatter.FormatBoolean(true));
            Assert.Equal("-42", SelectionPropertyValueFormatter.FormatInteger(-42));
            Assert.Equal("Группа", SelectionPropertyValueFormatter.FormatNamedConstant("Группа", "LcOaNodeIcon:4"));
            Assert.Equal("LcOaNodeIcon", SelectionPropertyValueFormatter.FormatNamedConstant(" ", "LcOaNodeIcon"));
            Assert.Equal("2026-12-03 14:05:09",
                SelectionPropertyValueFormatter.FormatDateTime(new DateTime(2026, 12, 3, 14, 5, 9)));
            Assert.Equal("1.5, -2, 0.25", SelectionPropertyValueFormatter.FormatPoint(1.5, -2, 0.25f));
        });
    }

    [Theory]
    [InlineData("Int64:42", "Int64", "42")]
    [InlineData("Nat32:7", "Nat32", "7")]
    [InlineData("Double:0,66", "Int64", "Double:0,66")]
    [InlineData("plain", "", "plain")]
    [InlineData(null, "Int64", "")]
    public void StripTypePrefix_RemovesOnlyTheMatchingDataTypePrefix(string raw, string valueType, string expected)
    {
        Assert.Equal(expected, SelectionPropertyValueFormatter.StripTypePrefix(raw, valueType));
    }

    [Theory]
    [InlineData("0.66", "Double", 0.66)]
    [InlineData("-12", "Int32", -12.0)]
    [InlineData("1500", "DoubleLength", 1500.0)]
    public void ToXlsxCell_NumericTypesBecomeNumbers(string value, string valueType, double expected)
    {
        Assert.Equal(expected, Assert.IsType<double>(SelectionPropertyValueFormatter.ToXlsxCell(value, valueType)));
    }

    [Theory]
    [InlineData("False", "Boolean")]
    [InlineData("0.66", "DisplayString")]
    [InlineData("n/a", "Double")]
    [InlineData("NaN", "Double")]
    [InlineData("9007199254740993", "Int64")]
    [InlineData("18446744073709551615", "Nat64")]
    public void ToXlsxCell_EverythingElseStaysText(string value, string valueType)
    {
        Assert.Equal(value, Assert.IsType<string>(SelectionPropertyValueFormatter.ToXlsxCell(value, valueType)));
    }

    [Fact]
    public void BuildXlsxSheet_WritesNumericValueCellsAndSizedColumns()
    {
        var report = new SelectionPropertyReportResponse
        {
            Rows = new List<SelectionPropertyReportRow>
            {
                Row(new string('P', 200), "Thickness", "0.66", "Double"),
                Row("Root/A", "Hidden", "False", "Boolean"),
                Row("Root/A", "Icon", "Группа", "NamedConstant"),
            },
        };

        var sheet = WithCulture("ru-RU", () => Worksheet(SelectionPropertyValueFormatter.BuildXlsxSheet(report, false)));

        var widths = sheet.Descendants(Main + "col")
            .Select(c => double.Parse((string)c.Attribute("width"), CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(6, widths.Count);
        Assert.Equal(60, widths[0]);
        Assert.All(widths, w => Assert.InRange(w, 8, 60));
        Assert.Equal("frozen", (string)sheet.Descendants(Main + "pane").Single().Attribute("state"));

        var values = Cells(sheet, "E");
        Assert.Null(values[1].Attribute("t"));
        Assert.Equal("0.66", (string)values[1].Element(Main + "v"));
        Assert.Equal("False", values[2].Element(Main + "is").Element(Main + "t").Value);
        Assert.Equal("Группа", values[3].Element(Main + "is").Element(Main + "t").Value);
        Assert.Equal("Double", Cells(sheet, "F")[1].Element(Main + "is").Element(Main + "t").Value);
        Assert.DoesNotContain("Double:", sheet.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void BuildXlsxSheet_KeepsInternalNameColumnsInOrder()
    {
        var report = new SelectionPropertyReportResponse { Rows = new List<SelectionPropertyReportRow> { Row("Root", "P", "3", "Int32") } };

        var sheet = SelectionPropertyValueFormatter.BuildXlsxSheet(report, true);

        Assert.Equal(new[] { "Path", "DisplayName", "Category", "CategoryInternalName", "Property", "PropertyInternalName", "Value", "ValueType" },
            sheet.Columns);
        Assert.Equal(new object[] { "Root", "Item", "Cat", "LcCat", "P", "LcP", 3.0, "Int32" }, sheet.Rows.Single());
    }

    [Fact]
    public void XlsxWorkbookWriter_LeavesColumnsUnsizedUnlessAsked()
    {
        var sheet = new XlsxSheet { Name = "Zones", Columns = new[] { "zoneId" }, Rows = new List<IList<object>> { new object[] { "Z-1" } } };

        Assert.Empty(Worksheet(sheet).Descendants(Main + "cols"));
    }

    [Fact]
    public void PluginExport_UsesTheSharedWriterAndTypedValues()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root,
            "NavisHelper", "Agent", "Services", "DocumentCommandService.PropertyReport.cs"));

        Assert.Contains("XlsxWorkbookWriter.Write(", source, StringComparison.Ordinal);
        Assert.Contains("SelectionPropertyValueFormatter.BuildXlsxSheet(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("t=\\\"inlineStr\\\"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("GetType().Name", source, StringComparison.Ordinal);
    }

    private static SelectionPropertyReportRow Row(string path, string property, string value, string valueType)
    {
        return new SelectionPropertyReportRow
        {
            Path = path,
            DisplayName = "Item",
            Category = "Cat",
            CategoryInternalName = "LcCat",
            Property = property,
            PropertyInternalName = "Lc" + property,
            Value = value,
            ValueType = valueType,
        };
    }

    private static XElement Worksheet(XlsxSheet sheet)
    {
        using var stream = new MemoryStream();
        XlsxWorkbookWriter.Write(stream, new[] { sheet });
        stream.Position = 0;
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        using var reader = archive.GetEntry("xl/worksheets/sheet1.xml").Open();
        return XDocument.Load(reader).Root;
    }

    private static List<XElement> Cells(XElement sheet, string column)
    {
        return sheet.Descendants(Main + "c")
            .Where(c => ((string)c.Attribute("r")).StartsWith(column, StringComparison.Ordinal))
            .ToList();
    }

    private static void WithCulture(string name, Action action)
    {
        WithCulture(name, () =>
        {
            action();
            return 0;
        });
    }

    private static T WithCulture<T>(string name, Func<T> action)
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        Thread.CurrentThread.CurrentCulture = new CultureInfo(name);
        try
        {
            return action();
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
    }
}
