using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace NavisHelper.Agent.Contracts
{
    public static class SelectionDeliveryRenderer
    {
        public static void Write(Stream output, SelectionPropertyReportResponse report, bool includeInternalNames, bool eml)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            if (eml)
            {
                var headers = Encoding.ASCII.GetBytes("MIME-Version: 1.0\r\nSubject: Selection Properties\r\nX-Unsent: 1\r\n"
                    + "Content-Type: text/html; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n\r\n");
                output.Write(headers, 0, headers.Length);
                using (var encoded = new MimeBase64Stream(output))
                using (var writer = new StreamWriter(encoded, new UTF8Encoding(false), 4096, true))
                    WriteHtml(writer, report, includeInternalNames);
            }
            else
            {
                using (var writer = new StreamWriter(output, new UTF8Encoding(false), 4096, true))
                    WriteHtml(writer, report, includeInternalNames);
            }
        }

        private static void WriteHtml(TextWriter writer, SelectionPropertyReportResponse report, bool internalNames)
        {
            writer.Write("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\" />"
                + "<title>Selection Properties</title><style>"
                + "body{font-family:sans-serif}table{border-collapse:collapse;width:100%}"
                + "th,td{border:1px solid #888;padding:4px;text-align:left;white-space:pre-wrap;overflow-wrap:anywhere}"
                + "@media print{@page{size:landscape;margin:12mm}thead{display:table-header-group}tr{break-inside:avoid}}"
                + "</style></head><body><h1>Selection Properties</h1><p>RowCount: ");
            writer.Write(report.RowCount.ToString(CultureInfo.InvariantCulture));
            writer.Write("; ReturnedItemCount: ");
            writer.Write(report.ReturnedItemCount.ToString(CultureInfo.InvariantCulture));
            writer.Write("; SelectedItemCount: ");
            writer.Write(report.SelectedItemCount.ToString(CultureInfo.InvariantCulture));
            writer.Write("</p>");
            if (report.ItemsTruncated || report.PropertiesTruncated || report.RowsTruncated || report.BudgetTruncated)
            {
                writer.Write("<p role=\"note\">Truncated: ");
                if (report.ItemsTruncated) writer.Write("itemsTruncated ");
                if (report.PropertiesTruncated) writer.Write("propertiesTruncated ");
                if (report.RowsTruncated) writer.Write("rowsTruncated ");
                if (report.BudgetTruncated) writer.Write("budgetTruncated ");
                writer.Write("</p>");
            }
            writer.Write("<table><thead><tr><th>Path</th><th>DisplayName</th><th>Category</th>");
            if (internalNames) writer.Write("<th>CategoryInternalName</th>");
            writer.Write("<th>Property</th>");
            if (internalNames) writer.Write("<th>PropertyInternalName</th>");
            writer.Write("<th>Value</th><th>ValueType</th></tr></thead><tbody>");
            foreach (var row in report.Rows)
            {
                writer.Write("<tr>");
                Cell(writer, row.Path);
                Cell(writer, row.DisplayName);
                Cell(writer, row.Category);
                if (internalNames) Cell(writer, row.CategoryInternalName);
                Cell(writer, row.Property);
                if (internalNames) Cell(writer, row.PropertyInternalName);
                Cell(writer, row.Value);
                Cell(writer, row.ValueType);
                writer.Write("</tr>");
            }
            writer.Write("</tbody></table></body></html>");
        }

        private static void Cell(TextWriter writer, string text)
        {
            writer.Write("<td>");
            // Escape directly to the writer: even a very large property needs no intermediate copy.
            foreach (var c in text ?? string.Empty)
            {
                switch (c)
                {
                    case '&': writer.Write("&amp;"); break;
                    case '<': writer.Write("&lt;"); break;
                    case '>': writer.Write("&gt;"); break;
                    case '"': writer.Write("&quot;"); break;
                    case '\'': writer.Write("&#39;"); break;
                    case '\r': writer.Write("&#13;"); break;
                    default: writer.Write(c); break;
                }
            }
            writer.Write("</td>");
        }

        // 57 UTF-8 bytes become one 76-character MIME line, regardless of value/row boundaries.
        private sealed class MimeBase64Stream : Stream
        {
            private readonly Stream _output;
            private readonly byte[] _buffer = new byte[57];
            private int _count;
            public MimeBase64Stream(Stream output) { _output = output; }
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override int Read(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Flush() { _output.Flush(); }
            public override void Write(byte[] buffer, int offset, int count)
            {
                while (count > 0)
                {
                    var take = Math.Min(count, _buffer.Length - _count);
                    Buffer.BlockCopy(buffer, offset, _buffer, _count, take);
                    _count += take;
                    offset += take;
                    count -= take;
                    if (_count == _buffer.Length) WriteLine();
                }
            }
            private void WriteLine()
            {
                var line = Encoding.ASCII.GetBytes(Convert.ToBase64String(_buffer, 0, _count) + "\r\n");
                _output.Write(line, 0, line.Length);
                _count = 0;
            }
            protected override void Dispose(bool disposing)
            {
                if (disposing && _count > 0) WriteLine();
                base.Dispose(disposing);
            }
        }
    }
}
