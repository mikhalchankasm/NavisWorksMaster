using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class BcfArchiveWriterTests
{
    [Fact]
    public void Write_NullTopicsAndNoProjectProducesOnlyVersion()
    {
        using var output = new MemoryStream();
        BcfArchiveWriter.Write(new BcfDocument { Topics = null }, output);
        Assert.True(output.CanWrite);
        output.Position = 0;
        using var archive = new ZipArchive(output, ZipArchiveMode.Read);
        var entry = Assert.Single(archive.Entries);
        Assert.Equal("bcf.version", entry.FullName);
        var version = Xml(archive, "bcf.version");
        Assert.Equal("2.1", (string)version.Element("DetailedVersion"));
    }

    [Fact]
    public void Write_NullTopicCollectionsAndEmptyOptionalStringsAreOmitted()
    {
        var topic = Topic();
        topic.TopicType = topic.TopicStatus = topic.Priority = topic.ModifiedAuthor = string.Empty;
        topic.AssignedTo = topic.Description = string.Empty;
        topic.Labels = null;
        topic.Comments = null;
        using var output = new MemoryStream();
        BcfArchiveWriter.Write(new BcfDocument
        {
            Project = new BcfProject { ProjectId = string.Empty, Name = string.Empty },
            Topics = new List<BcfTopic> { topic }
        }, output);
        output.Position = 0;
        using var archive = new ZipArchive(output, ZipArchiveMode.Read);
        var project = Xml(archive, "project.bcfp");
        Assert.Equal("c8811d24-d6a0-3711-b1df-f1005565599d", (string)project.Element("Project").Attribute("ProjectId"));
        Assert.Equal(string.Empty, (string)project.Element("Project").Element("Name"));
        Assert.Equal(new[] { "Project", "ExtensionSchema" }, project.Elements().Select(e => e.Name.LocalName));
        var markup = Xml(archive, topic.Guid + "/markup.bcf");
        var metadata = markup.Element("Topic");
        Assert.Equal(new[] { "Title", "CreationDate", "CreationAuthor" }, metadata.Elements().Select(e => e.Name.LocalName));
        Assert.Equal(string.Empty, (string)metadata.Element("Title"));
        Assert.Equal(string.Empty, (string)metadata.Element("CreationAuthor"));
        Assert.Equal("Guid", Assert.Single(metadata.Attributes()).Name.LocalName);
        Assert.Equal("Topic", Assert.Single(markup.Elements()).Name.LocalName);
        Assert.Equal(4, archive.Entries.Count);
    }

    private static BcfTopic Topic() => new BcfTopic
    {
        Guid = Guid.NewGuid(), CreationDate = new DateTimeOffset(2026, 12, 6, 0, 0, 0, TimeSpan.Zero)
    };

    private static XElement Xml(ZipArchive archive, string path)
    {
        using var stream = archive.GetEntry(path).Open();
        return XDocument.Load(stream).Root;
    }
}
