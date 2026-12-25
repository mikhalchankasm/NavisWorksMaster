using System.Net.Mime;
using System.Text;
using System.Xml.Linq;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class SelectionDeliveryTests
{
    private const string Untrusted = "<script>alert(\"x\")</script><img src='https://evil.test/'>&Я😀\r\nBcc: injected@example.test";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HtmlEscapesEveryFieldAndPreservesPathsNumbersAndOptionalNames(bool internalNames)
    {
        var report = Report();
        var row = report.Rows[0];
        row.Path = @"C:\Модель\Этаж <1>\Насос & A";
        row.Value = "-1234.567890123456789";
        var html = Encoding.UTF8.GetString(Render(report, internalNames, false));
        var document = XDocument.Parse(html);
        Assert.Equal(internalNames ? 8 : 6, document.Descendants("th").Count());
        Assert.Equal(internalNames ? 8 : 6, document.Descendants("td").Count());
        Assert.Equal(row.Path, document.Descendants("td").First().Value);
        Assert.Contains(row.Value, document.Descendants("td").Select(cell => cell.Value));
        Assert.Equal(internalNames ? 6 : 4, document.Descendants("td").Count(cell => cell.Value == Untrusted));
        Assert.Empty(document.Descendants("script"));
        Assert.Empty(document.Descendants("img"));
        Assert.Empty(document.Descendants("a"));
        Assert.Empty(document.Descendants("link"));
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("&quot;", html);
        Assert.Contains("&#39;", html);
        Assert.Contains("@media print", html);
        Assert.Contains("thead{display:table-header-group}", html);
        Assert.Equal("Rows · 1  |  Items shown · 2  |  Selected · 3", document.Descendants("p").Single().Value);
        Assert.Equal(internalNames, html.Contains("<th>Category ID</th>", StringComparison.Ordinal));
        Assert.DoesNotContain("Partial report", html);
    }

    [Theory]
    [InlineData("itemsTruncated")]
    [InlineData("propertiesTruncated")]
    [InlineData("rowsTruncated")]
    [InlineData("budgetTruncated")]
    public void HtmlDisclosesEachTruncationReason(string flag)
    {
        var report = Report();
        typeof(SelectionPropertyReportResponse).GetProperty(char.ToUpperInvariant(flag[0]) + flag[1..])!.SetValue(report, true);
        var html = XDocument.Parse(Encoding.UTF8.GetString(Render(report, false, false)));
        Assert.Contains(English("SelectionDelivery_" + flag), html.Descendants("p").Single(p => (string)p.Attribute("role") == "note").Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(56)]
    [InlineData(57)]
    [InlineData(58)]
    [InlineData(4095)]
    [InlineData(20000)]
    public void MimeDraftParsesAsTheSameUtf8HtmlWithFixedHeadersAndBoundedLines(int length)
    {
        var report = Report();
        report.Rows[0].Value = new string('я', length) + "😀" + Untrusted;
        var bytes = Render(report, true, true);
        Assert.All(bytes, value => Assert.InRange(value, (byte)0, (byte)127));
        var parts = Encoding.ASCII.GetString(bytes).Split(new[] { "\r\n\r\n" }, 2, StringSplitOptions.None);
        Assert.Equal(2, parts.Length);
        var headers = parts[0].Split("\r\n").Select(line => line.Split(new[] { ':' }, 2))
            .ToDictionary(pair => pair[0], pair => pair[1].Trim(), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(5, headers.Count);
        Assert.Equal("1.0", headers["MIME-Version"]);
        Assert.Equal("1", headers["X-Unsent"]);
        Assert.Equal("Selection Properties", Encoding.UTF8.GetString(Convert.FromBase64String(headers["Subject"][10..^2])));
        Assert.Equal("base64", headers["Content-Transfer-Encoding"]);
        var contentType = new ContentType(headers["Content-Type"]);
        Assert.Equal("text/html", contentType.MediaType);
        Assert.Equal("utf-8", contentType.CharSet);
        Assert.DoesNotContain("Bcc", headers.Keys);
        Assert.DoesNotContain("To", headers.Keys);
        Assert.DoesNotContain("From", headers.Keys);
        Assert.All(parts[1].Split("\r\n"), line => Assert.InRange(line.Length, 0, 76));
        var decoded = Convert.FromBase64String(parts[1]);
        Assert.DoesNotContain((byte)'\n', decoded);
        Assert.Equal(Render(report, true, false), decoded);
        var html = XDocument.Parse(new UTF8Encoding(false, true).GetString(decoded));
        Assert.Contains(report.Rows[0].Value, html.Descendants("td").Select(cell => cell.Value));
    }

    [Theory]
    [InlineData("html")]
    [InlineData("eml")]
    public void FailedStreamingWritesAndOverwriteRefusalPreserveExistingBytes(string format)
    {
        var folder = Directory.CreateTempSubdirectory("nh-delivery-");
        var path = Path.Combine(folder.FullName, "Модель." + format);
        var original = new byte[] { 0, 255, 1, 42 };
        try
        {
            File.WriteAllBytes(path, original);
            Assert.Throws<IOException>(() => AtomicExport.Write(path, true, stream =>
                SelectionDeliveryRenderer.Write(new FailingStream(stream), Report(), true, format == "eml", English)));
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.Single(folder.GetFiles());
            Assert.Throws<IOException>(() => AtomicExport.Write(path, false, stream =>
                SelectionDeliveryRenderer.Write(stream, Report(), true, format == "eml", English)));
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.Single(folder.GetFiles());
            AtomicExport.Write(path, true, stream => SelectionDeliveryRenderer.Write(stream, Report(), true, format == "eml", English));
            Assert.Equal(Render(Report(), true, format == "eml"), File.ReadAllBytes(path));
            Assert.Single(folder.GetFiles());
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData("props.HTML", " HTML ", "html")]
    [InlineData("props.EML", "eml", "eml")]
    public void FormatsAreExplicitNormalizedAndExtensionMatched(string path, string format, string expected)
    {
        Assert.Null(SelectionPropertyExportRules.Validate(path, format, out var normalized));
        Assert.Equal(expected, normalized);
        Assert.NotNull(SelectionPropertyExportRules.Validate("props.csv", format, out _));
        Assert.NotNull(SelectionPropertyExportRules.Validate(path, null, out _));
    }

    [Fact]
    public void DeliveryKeepsFileOnlyEffectsAndDryRunDefaults()
    {
        var method = typeof(NavisworksSelectionReportTools).GetMethod("SelectionExportProperties")!;
        var parameters = method.GetParameters();
        Assert.Equal(false, parameters.Single(p => p.Name == "apply").DefaultValue);
        Assert.Equal(false, parameters.Single(p => p.Name == "overwrite").DefaultValue);
        Assert.Equal("csv", parameters.Single(p => p.Name == "format").DefaultValue);
        var capabilities = (ToolCapabilitiesAttribute)Attribute.GetCustomAttribute(method, typeof(ToolCapabilitiesAttribute))!;
        Assert.Equal(ToolEffects.Files, capabilities.Effects);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmptySelectionProducesACompletePrintableTable(bool internalNames)
    {
        var html = XDocument.Parse(Encoding.UTF8.GetString(Render(new SelectionPropertyReportResponse(), internalNames, false)));
        Assert.Empty(html.Descendants("td"));
        Assert.Equal(internalNames ? 8 : 6, html.Descendants("th").Count());
        Assert.Equal("Rows · 0  |  Items shown · 0  |  Selected · 0", html.Descendants("p").Single().Value);
    }

    private static readonly Func<string, string> English = Labels("");
    private static Func<string, string> Labels(string suffix)
    {
        var xml = XDocument.Load(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Properties", "Resources" + suffix + ".resx"));
        var labels = xml.Descendants("data").ToDictionary(d => d.Attribute("name")!.Value, d => d.Element("value")!.Value);
        return key => labels[key];
    }
    [Fact]
    public void RussianHeadingsAndSummary()
    {
        using var stream = new MemoryStream();
        SelectionDeliveryRenderer.Write(stream, Report(), false, false, Labels(".ru"));
        var page = XDocument.Parse(Encoding.UTF8.GetString(stream.ToArray()));
        Assert.Equal("Свойства выделения", page.Descendants("h1").Single().Value);
        Assert.Contains("Строк · 1", page.Descendants("p").Single().Value);
        Assert.Equal("Путь", page.Descendants("th").First().Value);
    }

    private static SelectionPropertyReportResponse Report() => new()
    {
        RowCount = 1, ReturnedItemCount = 2, SelectedItemCount = 3,
        Rows = new() { new() { Path = Untrusted, DisplayName = Untrusted, Category = Untrusted,
            CategoryInternalName = Untrusted, Property = Untrusted, PropertyInternalName = Untrusted, Value = Untrusted, ValueType = Untrusted } },
    };

    private static byte[] Render(SelectionPropertyReportResponse report, bool internalNames, bool eml)
    {
        using var stream = new MemoryStream();
        SelectionDeliveryRenderer.Write(stream, report, internalNames, eml, English);
        Assert.True(stream.CanWrite);
        return stream.ToArray();
    }

    private sealed class FailingStream(Stream output) : Stream
    {
        private int _remaining = 256;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Flush() => output.Flush();
        public override void Write(byte[] buffer, int offset, int count)
        {
            var take = Math.Min(count, _remaining);
            output.Write(buffer, offset, take);
            _remaining -= take;
            if (take < count) throw new IOException("Injected partial write failure");
        }
    }
}
