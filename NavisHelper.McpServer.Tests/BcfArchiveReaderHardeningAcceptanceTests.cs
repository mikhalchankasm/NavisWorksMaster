using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #756: BcfArchiveReader hardening before import (blocks slice epsilon of #747).
public sealed class BcfArchiveReaderHardeningAcceptanceTests
{
    private const string TopicA = "c1000000-0000-4000-8000-000000000001";
    private const string ViewA = "c1000000-0000-4000-8000-0000000000a1";

    [Theory]
    [InlineData(100)]
    [InlineData(100000)]
    public void Read_SkipsATopicNestedDeeperThanTheLimitAndKeepsTheRest(int depth)
    {
        var title = new StringBuilder();
        for (var i = 0; i < depth; i++) title.Append("<b>");
        title.Append("deep");
        for (var i = 0; i < depth; i++) title.Append("</b>");
        var entries = Valid();
        entries["deep/markup.bcf"] = Markup("c1000000-0000-4000-8000-0000000000d1", title.ToString());

        var result = BcfArchiveReader.Read(Zip(entries));

        Assert.Equal(new[] { Guid.Parse(TopicA) }, result.Document.Topics.Select(t => t.Guid));
        Assert.Contains(result.Warnings, w => w.Contains("deep"));
    }

    [Fact]
    public void Read_NormalBcfNestingIsNotTreatedAsTooDeep()
    {
        var result = BcfArchiveReader.Read(Zip(Valid()));

        Assert.Empty(result.Warnings);
        Assert.NotNull(result.Document.Topics.Single().Viewpoint.PerspectiveCamera);
    }

    [Fact]
    public void Read_StillRejectsTooManyEntries()
    {
        var entries = Valid();
        for (var i = 0; i < 100001; i++) entries["x/" + i] = "";

        Assert.Throws<InvalidDataException>(() => BcfArchiveReader.Read(Zip(entries, CompressionLevel.NoCompression)));
    }

    [Fact]
    public void Read_AStoredEntryWithABadChecksumCostsOnlyItsTopic()
    {
        var entries = Valid();
        entries["crc/markup.bcf"] = Markup("c1000000-0000-4000-8000-0000000000e1", "Original");
        var bytes = Zip(entries, CompressionLevel.NoCompression).ToArray();
        var original = Encoding.ASCII.GetBytes("Original");
        var at = Enumerable.Range(0, bytes.Length - original.Length).First(i => bytes.Skip(i).Take(original.Length).SequenceEqual(original));
        bytes[at] = (byte)'X';

        var result = BcfArchiveReader.Read(new MemoryStream(bytes));

        Assert.Equal(new[] { Guid.Parse(TopicA) }, result.Document.Topics.Select(t => t.Guid));
        Assert.Contains(result.Warnings, w => w.Contains("crc"));
    }

    [Fact]
    public void Read_AMarkupWithAnotherRootCannotClaimATopicGuid()
    {
        var entries = new Dictionary<string, string>
        {
            ["bcf.version"] = "<Version VersionId=\"2.1\"/>",
            ["aaa/markup.bcf"] = $"<Other><Topic Guid=\"{TopicA}\"><Title>Impostor</Title></Topic></Other>",
        };
        foreach (var pair in Valid()) entries[pair.Key] = pair.Value;

        var result = BcfArchiveReader.Read(Zip(entries));

        Assert.Equal("Real", result.Document.Topics.Single().Title);
        Assert.Contains(result.Warnings, w => w.Contains("aaa"));
    }

    [Fact]
    public void Read_CapsWarningsFromOneTopic()
    {
        var planes = string.Concat(Enumerable.Repeat("<ClippingPlane><Location><X>bad</X></Location></ClippingPlane>", 5000));
        var entries = Valid();
        entries[TopicA + "/viewpoint.bcfv"] = $"<VisualizationInfo Guid=\"{ViewA}\"><ClippingPlanes>{planes}</ClippingPlanes></VisualizationInfo>";

        var result = BcfArchiveReader.Read(Zip(entries));

        Assert.Single(result.Document.Topics);
        Assert.InRange(result.Warnings.Count(w => w.Contains(TopicA)), 1, 21);
    }

    [Fact]
    public void Read_Bcf20AcceptsAnyXmlSchemaTrueForSelected()
    {
        var entries = Valid();
        entries["bcf.version"] = "<Version VersionId=\"2.0\"/>";
        entries[TopicA + "/viewpoint.bcfv"] = $"<VisualizationInfo Guid=\"{ViewA}\"><Components>" +
            "<Component IfcGuid=\"one\" Selected=\"1\"/><Component IfcGuid=\"word\" Selected=\" true \"/>" +
            "<Component IfcGuid=\"no\" Selected=\"0\"/></Components></VisualizationInfo>";

        var view = BcfArchiveReader.Read(Zip(entries)).Document.Topics.Single().Viewpoint;

        Assert.Equal(new[] { "one", "word" }, view.SelectedComponents.Select(c => c.IfcGuid));
    }

    [Theory]
    [InlineData("12/01", false)]
    [InlineData("2026-12-01", false)]
    [InlineData("2026-12-01T10:00:00", true)]
    [InlineData("2026-12-01T10:00:00Z", true)]
    [InlineData("2026-12-01T10:00:00.1234567+03:00", true)]
    [InlineData("2026-12-01T10:00:00.123456789Z", true)]
    public void Read_DatesMustBeCompleteXmlDateTimes(string text, bool valid)
    {
        var entries = Valid();
        entries[TopicA + "/markup.bcf"] = Markup(TopicA, "Real").Replace("2026-12-01T00:00:00Z", text);

        var result = BcfArchiveReader.Read(Zip(entries));

        var topic = result.Document.Topics.Single();
        Assert.Equal(valid, topic.CreationDate != default(DateTimeOffset));
        Assert.Equal(!valid, result.Warnings.Any(w => w.Contains("CreationDate")));
        if (valid) Assert.Equal(new DateTime(2026, 12, 1), topic.CreationDate.UtcDateTime.Date);
    }

    // Pre-PR review of #756.
    [Fact]
    public void Read_RejectsAnEndRecordThatUnderstatesTheEntryCount()
    {
        var entries = Valid();
        entries["x/extra"] = "";
        var bytes = Zip(entries).ToArray();
        var end = Enumerable.Range(0, bytes.Length - 3).Last(i => BitConverter.ToUInt32(bytes, i) == 0x06054b50);
        bytes[end + 8] = 1; bytes[end + 9] = 0;
        bytes[end + 10] = 1; bytes[end + 11] = 0;

        Assert.Throws<InvalidDataException>(() => BcfArchiveReader.Read(new MemoryStream(bytes)));
    }

    [Fact]
    public void Read_DirectlySelectedComponentsSurviveAnyVersionLabel()
    {
        var entries = Valid();
        entries[TopicA + "/viewpoint.bcfv"] = $"<VisualizationInfo Guid=\"{ViewA}\"><Components>" +
            "<Component IfcGuid=\"one\" Selected=\"true\"/><Component IfcGuid=\"none\"/></Components></VisualizationInfo>";

        var view = BcfArchiveReader.Read(Zip(entries)).Document.Topics.Single().Viewpoint;

        Assert.Equal(new[] { "one" }, view.SelectedComponents.Select(c => c.IfcGuid));
    }

    private static Dictionary<string, string> Valid()
    {
        return new Dictionary<string, string>
        {
            ["bcf.version"] = "<Version VersionId=\"2.1\"/>",
            [TopicA + "/markup.bcf"] = Markup(TopicA, "Real"),
            [TopicA + "/viewpoint.bcfv"] = $"<VisualizationInfo Guid=\"{ViewA}\"><Components><Visibility DefaultVisibility=\"true\"/></Components>" +
                "<PerspectiveCamera><CameraViewPoint><X>1</X><Y>2</Y><Z>3</Z></CameraViewPoint><CameraDirection><X>0</X><Y>1</Y><Z>0</Z></CameraDirection>" +
                "<CameraUpVector><X>0</X><Y>0</Y><Z>1</Z></CameraUpVector><FieldOfView>60</FieldOfView></PerspectiveCamera></VisualizationInfo>",
        };
    }

    private static string Markup(string guid, string title)
    {
        return $"<Markup><Topic Guid=\"{guid}\"><Title>{title}</Title><CreationDate>2026-12-01T00:00:00Z</CreationDate>" +
            $"<CreationAuthor>a</CreationAuthor></Topic><Viewpoints Guid=\"{ViewA}\"><Viewpoint>viewpoint.bcfv</Viewpoint></Viewpoints></Markup>";
    }

    private static MemoryStream Zip(Dictionary<string, string> entries, CompressionLevel level = CompressionLevel.Fastest)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            foreach (var pair in entries)
            {
                var bytes = new UTF8Encoding(false).GetBytes(pair.Value);
                using (var entry = archive.CreateEntry(pair.Key, level).Open())
                    entry.Write(bytes, 0, bytes.Length);
            }
        }
        stream.Position = 0;
        return stream;
    }
}
