using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #750 (BCF writer follow-up of #748).
public sealed class BcfArchiveWriterFollowupAcceptanceTests
{
    private static readonly Guid Topic = new Guid("d1000000-0000-4000-8000-000000000001");

    [Fact]
    public void Write_RejectsANullCommentBeforeWritingAnything()
    {
        var document = Document();
        document.Topics[0].Comments.Add(null);
        var stream = new MemoryStream();

        Assert.Throws<ArgumentException>(() => BcfArchiveWriter.Write(document, stream));
        Assert.Equal(0, stream.Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Write_RejectsEmptyOrDuplicateCommentGuids(bool empty)
    {
        var document = Document();
        var guid = empty ? Guid.Empty : Guid.NewGuid();
        document.Topics[0].Comments.Add(new BcfComment { Guid = guid, Text = "a" });
        if (!empty) document.Topics[0].Comments.Add(new BcfComment { Guid = guid, Text = "b" });
        var stream = new MemoryStream();

        Assert.Throws<ArgumentException>(() => BcfArchiveWriter.Write(document, stream));
        Assert.Equal(0, stream.Length);
    }

    [Fact]
    public void Write_DoesNotTruncateAStreamThatIsNotLongerThanTheArchive()
    {
        var stream = new NoSetLengthStream();

        BcfArchiveWriter.Write(Document(), stream);

        stream.Position = 0;
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, true))
            Assert.Contains(archive.Entries, e => e.FullName == "bcf.version");
    }

    [Fact]
    public void Write_ToAPathWorksForNamesNearTheComponentLimit()
    {
        var folder = Path.Combine(Path.GetTempPath(), "nh-bcf-long-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, new string('a', 236) + ".bcf");

            BcfArchiveWriter.Write(Document(), path);

            Assert.True(File.Exists(path));
            Assert.Single(Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Write_AProjectWithoutAnIdGetsAStableIdFromItsName()
    {
        var document = Document();
        document.Project = new BcfProject { Name = "Plant" };

        var first = ProjectXml(document);
        var second = ProjectXml(document);

        var project = first.Element("Project");
        Assert.True(Guid.TryParse(project.Attribute("ProjectId")?.Value, out var id));
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal("Plant", project.Element("Name").Value);
        Assert.Equal(project.Attribute("ProjectId").Value, second.Element("Project").Attribute("ProjectId").Value);
    }

    // Pre-PR review of #750.
    [Fact]
    public void Write_ToANewPathLeavesNoFilesWhenTheDocumentIsInvalid()
    {
        var folder = Path.Combine(Path.GetTempPath(), "nh-bcf-invalid-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var document = Document();
            document.Topics[0].Comments.Add(null);

            Assert.Throws<ArgumentException>(() => BcfArchiveWriter.Write(document, Path.Combine(folder, "new.bcf")));

            Assert.Empty(Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static XElement ProjectXml(BcfDocument document)
    {
        var stream = new MemoryStream();
        BcfArchiveWriter.Write(document, stream);
        stream.Position = 0;
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
        using (var entry = archive.GetEntry("project.bcfp").Open())
            return XDocument.Load(entry).Root;
    }

    private static BcfDocument Document()
    {
        return new BcfDocument
        {
            Topics = { new BcfTopic { Guid = Topic, Title = "T", CreationDate = DateTimeOffset.UnixEpoch, CreationAuthor = "a" } },
        };
    }

    // Seekable, but SetLength is not supported (as for some device or pipe-backed streams).
    private sealed class NoSetLengthStream : MemoryStream
    {
        public override void SetLength(long value) => throw new NotSupportedException("SetLength is not supported.");
    }
}
