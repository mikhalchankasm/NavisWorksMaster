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
        Assert.Null(project.Element("Project").Attribute("ProjectId"));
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Write_NullViewpointCollectionsUseVisibilityWithoutEmptyContainers(bool defaultVisibility)
    {
        var topic = Topic();
        topic.Viewpoint = new BcfViewpoint
        {
            Guid = Guid.NewGuid(), DefaultVisibility = defaultVisibility,
            SelectedComponents = null, ClippingPlanes = null
        };
        using var output = new MemoryStream();
        BcfArchiveWriter.Write(new BcfDocument { Topics = new List<BcfTopic> { topic } }, output);
        output.Position = 0;
        using var archive = new ZipArchive(output, ZipArchiveMode.Read);
        var info = Xml(archive, topic.Guid + "/viewpoint.bcfv");
        var components = Assert.Single(info.Elements());
        Assert.Equal("Components", components.Name.LocalName);
        var visibility = Assert.Single(components.Elements());
        Assert.Equal("Visibility", visibility.Name.LocalName);
        Assert.Equal(defaultVisibility ? "true" : "false", (string)visibility.Attribute("DefaultVisibility"));
    }

    [Fact]
    public void Write_EmptyComponentStringsAreOmittedAndVisibilityDefaultsToTrue()
    {
        var topic = Topic();
        topic.Viewpoint = new BcfViewpoint
        {
            Guid = Guid.NewGuid(),
            SelectedComponents = new List<BcfComponent>
            {
                new BcfComponent { IfcGuid = string.Empty, OriginatingSystem = string.Empty, AuthoringToolId = string.Empty }
            }
        };
        using var output = new MemoryStream();
        BcfArchiveWriter.Write(new BcfDocument { Topics = new List<BcfTopic> { topic } }, output);
        output.Position = 0;
        using var archive = new ZipArchive(output, ZipArchiveMode.Read);
        var components = Xml(archive, topic.Guid + "/viewpoint.bcfv").Element("Components");
        var component = Assert.Single(components.Element("Selection").Elements());
        Assert.Empty(component.Attributes());
        Assert.Empty(component.Elements());
        Assert.Equal("true", (string)components.Element("Visibility").Attribute("DefaultVisibility"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Write_CommentsReferenceOnlyAnExistingRequestedViewpoint(bool hasViewpoint)
    {
        var topic = Topic();
        topic.Viewpoint = hasViewpoint ? new BcfViewpoint { Guid = Guid.NewGuid() } : null;
        topic.Comments = new List<BcfComment>
        {
            new BcfComment { Guid = Guid.NewGuid(), ReferencesViewpoint = true },
            new BcfComment { Guid = Guid.NewGuid(), ReferencesViewpoint = false, Author = string.Empty, Text = string.Empty }
        };
        using var output = new MemoryStream();
        BcfArchiveWriter.Write(new BcfDocument { Topics = new List<BcfTopic> { topic } }, output);
        output.Position = 0;
        using var archive = new ZipArchive(output, ZipArchiveMode.Read);
        var comments = Xml(archive, topic.Guid + "/markup.bcf").Elements("Comment").ToArray();
        Assert.Equal(2, comments.Length);
        Assert.Equal(hasViewpoint, comments[0].Element("Viewpoint") != null);
        Assert.Null(comments[1].Element("Viewpoint"));
        foreach (var comment in comments)
        {
            Assert.Equal(string.Empty, (string)comment.Element("Author"));
            Assert.Equal(string.Empty, (string)comment.Element("Comment"));
        }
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
