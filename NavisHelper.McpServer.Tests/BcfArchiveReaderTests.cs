using System.IO.Compression;
using System.Text;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class BcfArchiveReaderTests
{
    private const string TopicId = "c1000000-0000-4000-8000-000000000001";
    private const string ViewId = "c1000000-0000-4000-8000-0000000000a1";

    [Theory]
    [InlineData(null)]
    [InlineData("<VisualizationInfo>")]
    public void Read_KeepsTopicWhenListedViewpointIsMissingOrBroken(string? viewpoint)
    {
        using var input = Archive("topic", "Guid=\"" + TopicId + "\"", "2026-12-01T10:00:00+03:00", viewpoint);

        var result = BcfArchiveReader.Read(input);

        var topic = Assert.Single(result.Document.Topics);
        Assert.Null(topic.Viewpoint);
        Assert.Equal("Keep me", topic.Title);
        Assert.Contains(result.Warnings, w => w.Contains("topic"));
        Assert.True(input.CanRead);
        input.Position = 0;
        Assert.Equal(0x50, input.ReadByte());
    }

    [Theory]
    [InlineData("", "not-a-date")]
    [InlineData("Guid=\"broken\"", "2026-12-01T10:00:00+03:00")]
    public void Read_UsesFolderGuidWhenTopicGuidIsMissingOrInvalid(string attribute, string creationDate)
    {
        using var input = Archive(TopicId, attribute, creationDate, "<VisualizationInfo Guid=\"" + ViewId + "\"/>");

        var result = BcfArchiveReader.Read(input);

        var topic = Assert.Single(result.Document.Topics);
        Assert.Equal(Guid.Parse(TopicId), topic.Guid);
        Assert.Equal(Guid.Parse(ViewId), topic.Viewpoint.Guid);
        Assert.Null(topic.ModifiedDate);
        Assert.Contains(result.Warnings, w => w.Contains(TopicId) && w.Contains("ModifiedDate"));
        if (creationDate == "not-a-date")
        {
            Assert.Equal(default(DateTimeOffset), topic.CreationDate);
            Assert.Contains(result.Warnings, w => w.Contains(TopicId) && w.Contains("CreationDate"));
        }
        else
        {
            Assert.Equal(TimeSpan.FromHours(3), topic.CreationDate.Offset);
            Assert.DoesNotContain(result.Warnings, w => w.Contains("CreationDate"));
        }
    }

    [Fact]
    public void Read_SkipsTopicWithoutAnyUsableGuid()
    {
        using var input = Archive("not-a-guid", "Guid=\"broken\"", "2026-12-01T00:00:00Z", null);

        var result = BcfArchiveReader.Read(input);

        Assert.Empty(result.Document.Topics);
        Assert.Contains(result.Warnings, w => w.Contains("not-a-guid"));
    }

    private static MemoryStream Archive(string folder, string attribute, string date, string? viewpoint)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            Write(zip, "bcf.version", "<Version VersionId=\"2.1\"/>");
            Write(zip, folder + "/MARKUP.BCF", "<Markup><Topic " + attribute + "><Title>Keep me</Title><CreationDate>" + date
                + "</CreationDate><ModifiedDate>broken</ModifiedDate></Topic><Viewpoints><Viewpoint>VIEW.BCFV</Viewpoint></Viewpoints></Markup>");
            if (viewpoint != null) Write(zip, folder + "/view.bcfv", viewpoint);
        }
        stream.Position = 0;
        return stream;
    }

    private static void Write(ZipArchive zip, string path, string value)
    {
        using var output = zip.CreateEntry(path).Open();
        var bytes = Encoding.UTF8.GetBytes(value);
        output.Write(bytes, 0, bytes.Length);
    }
}
