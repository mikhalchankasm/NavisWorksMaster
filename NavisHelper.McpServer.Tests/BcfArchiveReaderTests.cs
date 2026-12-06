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

    [Theory]
    [InlineData(false, 0, 67108865L)]
    [InlineData(true, 100001, 0L)]
    [InlineData(true, 0, 67108865L)]
    public void Read_RejectsDirectoryLimitsBeforeOpeningEntriesAndRestoresPosition(bool zip64, int count, long size)
    {
        using var input = new MemoryStream();
        using var writer = new BinaryWriter(input, Encoding.UTF8, true);
        if (zip64)
        {
            writer.Write(0x06064b50u);
            writer.Write(44L);
            input.Position = 24;
            writer.Write((ulong)count);
            writer.Write((ulong)count);
            writer.Write((ulong)size);
            writer.Write(0UL);
            writer.Write(0x07064b50u);
            writer.Write(0u);
            writer.Write(0UL);
            writer.Write(1u);
        }
        writer.Write(0x06054b50u);
        writer.Write(0u);
        writer.Write(zip64 ? uint.MaxValue : 0u);
        writer.Write(zip64 ? uint.MaxValue : (uint)size);
        writer.Write(0u);
        writer.Write((ushort)0);
        input.Position = 3;

        var error = Assert.Throws<InvalidDataException>(() => BcfArchiveReader.Read(input));

        Assert.Equal("BCF directory limit exceeded.", error.Message);
        Assert.Equal(3, input.Position);
    }

    [Fact]
    public void Read_SnapshotAllocatesOnlyOneFullSizedBuffer()
    {
        var snapshot = new byte[2 * 1024 * 1024];
        new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }.CopyTo(snapshot, 0);
        using var input = new MemoryStream();
        using (var zip = new ZipArchive(input, ZipArchiveMode.Create, true))
        {
            Write(zip, "bcf.version", "<Version VersionId=\"2.1\"/>");
            Write(zip, "topic/markup.bcf", $"<Markup><Topic Guid=\"{TopicId}\"><CreationDate>2026-12-01T00:00:00Z</CreationDate></Topic></Markup>");
            using var output = zip.CreateEntry("topic/snapshot.png", CompressionLevel.NoCompression).Open();
            output.Write(snapshot, 0, snapshot.Length);
        }
        input.Position = 0;
        BcfArchiveReader.Read(input); // Warm up parsing and static initialization outside the measurement.
        input.Position = 0;
        var before = GC.GetAllocatedBytesForCurrentThread();

        var result = BcfArchiveReader.Read(input);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(snapshot, Assert.Single(result.Document.Topics).SnapshotPng);
        Assert.InRange(allocated, snapshot.Length, snapshot.Length + 512 * 1024);
    }

    [Theory]
    [InlineData(2, 1, 0)]
    [InlineData(100001, 1, 0)]
    [InlineData(65535, 65535, 0)]
    [InlineData(0, 0, 4)]
    public void Read_WalksAllHeadersAndUsesTheLastEndSignature(int actual, int declared, int comment)
    {
        using var input = new MemoryStream();
        using var writer = new BinaryWriter(input, Encoding.UTF8, true);
        for (var i = 0; i < actual; i++) { writer.Write(0x02014b50u); writer.Write(new byte[42]); }
        var size = (uint)input.Position;
        writer.Write(0x06054b50u); writer.Write(0u);
        writer.Write((ushort)declared); writer.Write((ushort)declared);
        writer.Write(size); writer.Write(0u); writer.Write((ushort)comment);
        if (comment != 0) writer.Write(0x06054b50u);
        input.Position = 0;
        if (actual == 65535) { Assert.NotNull(BcfArchiveReader.Read(input)); return; }
        Assert.Throws<InvalidDataException>(() => BcfArchiveReader.Read(input));
        Assert.Equal(0, input.Position);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(24)]
    public void Read_RejectsSizesThatChangeAfterPreflight(int field)
    {
        using var original = Archive("topic", "Guid=\"" + TopicId + "\"", "2026-12-01T00:00:00Z", null);
        var bytes = original.ToArray();
        var header = Enumerable.Range(0, bytes.Length - 3).First(i => BitConverter.ToUInt32(bytes, i) == 0x02014b50);
        using var input = new ChangedDirectoryStream(bytes, header + field);
        Assert.Equal("ZIP entry size mismatch.", Assert.Throws<InvalidDataException>(() => BcfArchiveReader.Read(input)).Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Read_SnapshotUsesActualBytesRatherThanDeclaredCapacity(bool forged)
    {
        var png = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
        using var input = new MemoryStream();
        using (var zip = new ZipArchive(input, ZipArchiveMode.Create, true))
        {
            Write(zip, "topic/markup.bcf", $"<Markup><Topic Guid=\"{TopicId}\"/></Markup>");
            using var output = zip.CreateEntry("topic/snapshot.png", CompressionLevel.NoCompression).Open();
            output.Write(png);
        }
        var bytes = input.ToArray();
        var header = Enumerable.Range(0, bytes.Length - 3).Last(i => BitConverter.ToUInt32(bytes, i) == 0x02014b50);
        if (forged) BitConverter.GetBytes(32 * 1024 * 1024).CopyTo(bytes, header + 24);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var snapshot = Assert.Single(BcfArchiveReader.Read(new MemoryStream(bytes)).Document.Topics).SnapshotPng;
        Assert.Equal(forged ? null : png, snapshot);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1024 * 1024);
    }

    private sealed class ChangedDirectoryStream(byte[] bytes, int sizeOffset) : MemoryStream(bytes, 0, bytes.Length, true, true)
    {
        public override long Position
        {
            get => base.Position;
            set { if (value == 0 && base.Position == Length - 22) GetBuffer()[sizeOffset]++; base.Position = value; }
        }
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
