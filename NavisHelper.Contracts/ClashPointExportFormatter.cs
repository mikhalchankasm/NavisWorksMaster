using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace NavisHelper.Agent.Contracts
{
    public sealed class ClashPointExportRow
    {
        public string TestName { get; set; }
        public string GroupPath { get; set; }
        public string Status { get; set; }
        public string DisciplinePair { get; set; }
        public string ResultHandle { get; set; }
        public string ResultName { get; set; }
        public double DistanceMm { get; set; }
        public double GlobalX { get; set; }
        public double GlobalY { get; set; }
        public double GlobalZ { get; set; }
        public double LocalXM { get; set; }
        public double LocalYM { get; set; }
        public double ElevationM { get; set; }
        public string Level { get; set; }
        public string GridCell { get; set; }
        public string ItemA { get; set; }
        public string ItemB { get; set; }
        public string ItemAPath { get; set; }
        public string ItemBPath { get; set; }
        public string ItemARoot { get; set; }
        public string ItemBRoot { get; set; }
    }

    public static class ClashPointExportFormatter
    {
        private static readonly string[] BaseHeaders =
        {
            "Test", "Group", "Status", "DisciplinePair", "ResultHandle", "Distance_mm",
            "GlobalX", "GlobalY", "GlobalZ", "LocalX_m", "LocalY_m", "Elevation_m",
            "Level", "GridCell", "ItemA", "ItemB"
        };

        private static readonly string[] ExtendedHeaders =
        {
            "Test", "Group", "Status", "DisciplinePair", "ResultHandle", "Distance_mm",
            "GlobalX", "GlobalY", "GlobalZ", "LocalX_m", "LocalY_m", "Elevation_m",
            "Level", "GridCell", "ItemA", "ItemB",
            "ItemAPath", "ItemBPath", "ItemARoot", "ItemBRoot"
        };

        public static string[] GetHeaders(bool includeItemPaths)
        {
            return includeItemPaths ? ExtendedHeaders : BaseHeaders;
        }

        public static string[] ToValues(ClashPointExportRow row, bool includeItemPaths)
        {
            if (row == null)
                throw new ArgumentNullException(nameof(row));

            if (!includeItemPaths)
            {
                return new[]
                {
                    row.TestName, row.GroupPath, row.Status, row.DisciplinePair, row.ResultHandle, F(row.DistanceMm),
                    F(row.GlobalX), F(row.GlobalY), F(row.GlobalZ), F(row.LocalXM), F(row.LocalYM), F(row.ElevationM),
                    row.Level, row.GridCell, row.ItemA, row.ItemB,
                };
            }

            return new[]
            {
                row.TestName, row.GroupPath, row.Status, row.DisciplinePair, row.ResultHandle, F(row.DistanceMm),
                F(row.GlobalX), F(row.GlobalY), F(row.GlobalZ), F(row.LocalXM), F(row.LocalYM), F(row.ElevationM),
                row.Level, row.GridCell, row.ItemA, row.ItemB,
                row.ItemAPath, row.ItemBPath, row.ItemARoot, row.ItemBRoot,
            };
        }

        private const int FirstNumericColumnIndex = 5;
        private const int LastNumericColumnIndex = 11;

        public static void WriteCsvHeader(TextWriter writer, bool includeItemPaths)
        {
            if (writer == null)
                throw new ArgumentNullException(nameof(writer));
            WriteCsvLine(writer, GetHeaders(includeItemPaths), "ResultName", isDataRow: false);
        }

        public static void WriteCsvRow(TextWriter writer, ClashPointExportRow row, bool includeItemPaths)
        {
            if (writer == null)
                throw new ArgumentNullException(nameof(writer));
            WriteCsvLine(writer, ToValues(row, includeItemPaths), row.ResultName, isDataRow: true);
        }

        public static int StreamCsv(string path, IEnumerable<ClashPointExportRow> rows, bool includeItemPaths)
        {
            var count = 0;
            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(true), 65536))
            {
                WriteCsvHeader(writer, includeItemPaths);
                if (rows != null)
                {
                    foreach (var row in rows)
                    {
                        if (row == null)
                            continue;
                        WriteCsvRow(writer, row, includeItemPaths);
                        count++;
                    }
                }
            }
            return count;
        }

        public static string EscapeCsv(string value)
        {
            return CsvFormatHelper.Escape(value, ';');
        }

        private static void WriteCsvLine(TextWriter writer, string[] fields, string lastField, bool isDataRow)
        {
            for (var i = 0; i < fields.Length; i++)
            {
                if (i > 0)
                    writer.Write(';');
                var guardFormula = isDataRow && (i < FirstNumericColumnIndex || i > LastNumericColumnIndex);
                writer.Write(CsvFormatHelper.Escape(fields[i], ';', alwaysQuote: false, guardFormula: guardFormula));
            }
            writer.Write(';');
            writer.WriteLine(CsvFormatHelper.Escape(lastField, ';', guardFormula: isDataRow));
        }

        private static string F(double value)
        {
            return value.ToString("0.######", CultureInfo.InvariantCulture);
        }
    }
}
