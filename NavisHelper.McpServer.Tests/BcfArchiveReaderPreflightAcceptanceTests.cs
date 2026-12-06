using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #758 (BCF reader preflight follow-up, blocks slice epsilon of #747).
// Archives are written byte by byte (stored entries) so ZIP64 fields, comments and signature records are exact.
public sealed class BcfArchiveReaderPreflightAcceptanceTests
{
    private const string TopicA = "c1000000-0000-4000-8000-000000000001";

    [Fact]
    public void Read_RejectsCentralHeadersThatContinuePastTheDeclaredDirectory()
    {
        var bytes = Build(Entries(), understateDirectory: true);

        var error = Assert.Throws<InvalidDataException>(() => BcfArchiveReader.Read(new MemoryStream(bytes)));
        Assert.Contains("declared size", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Read_MidnightAs24OnTheFirstDayIsStillADate()
    {
        var entries = Entries();
        entries[1] = (entries[1].Name, Encoding.UTF8.GetBytes(Markup("0001-01-01T24:00:00+01:00")));

        var result = BcfArchiveReader.Read(new MemoryStream(Build(entries)));

        Assert.DoesNotContain(result.Warnings, w => w.Contains("CreationDate"));
        Assert.Equal(new DateTimeOffset(1, 1, 2, 0, 0, 0, TimeSpan.FromHours(1)), result.Document.Topics.Single().CreationDate);
    }

    [Fact]
    public void Read_AcceptsZip64SizePlaceholders()
    {
        var result = BcfArchiveReader.Read(new MemoryStream(Build(Entries(), zip64Sizes: true)));

        Assert.Empty(result.Warnings);
        Assert.Equal("Real", result.Document.Topics.Single().Title);
    }

    [Theory]
    [InlineData("<Version VersionId=\"4.0\"")]
    [InlineData("not xml at all")]
    public void Read_RejectsAnUnreadableVersionFile(string version)
    {
        var entries = Entries();
        entries[0] = ("bcf.version", Encoding.UTF8.GetBytes(version));

        var error = Record.Exception(() => BcfArchiveReader.Read(new MemoryStream(Build(entries))));

        Assert.True(error is InvalidDataException || error is NotSupportedException, error?.GetType().Name ?? "no exception");
    }

    [Fact]
    public void Read_AnArchiveCommentHoldingAnEndSignatureIsRefusedWithAClearMessage()
    {
        // Decision for #758 item 4: ZipArchive takes the last end-record signature, so such an archive cannot be read
        // reliably on .NET Framework either; the preflight refuses it instead of guessing.
        var comment = BitConverter.GetBytes(0x06054b50u).Concat(new byte[16]).Concat(BitConverter.GetBytes((ushort)5)).ToArray();

        var error = Assert.Throws<InvalidDataException>(() => BcfArchiveReader.Read(new MemoryStream(Build(Entries(), archiveComment: comment))));

        Assert.Contains("comment", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Read_AnEntryCommentThatLooksLikeAZip64LocatorIsNotZip64()
    {
        var comment = BitConverter.GetBytes(0x07064b50u).Concat(new byte[16]).ToArray();

        var result = BcfArchiveReader.Read(new MemoryStream(Build(Entries(), lastEntryComment: comment)));

        Assert.Equal("Real", result.Document.Topics.Single().Title);
    }

    [Fact]
    public void Read_AcceptsACentralDirectoryDigitalSignatureRecord()
    {
        var result = BcfArchiveReader.Read(new MemoryStream(Build(Entries(), digitalSignature: true)));

        Assert.Equal("Real", result.Document.Topics.Single().Title);
    }

    [Fact]
    public void Read_MidnightAs24IsTheNextDay()
    {
        var entries = Entries();
        entries[1] = (entries[1].Name, Encoding.UTF8.GetBytes(Markup("2026-12-01T24:00:00Z")));

        var result = BcfArchiveReader.Read(new MemoryStream(Build(entries)));

        Assert.DoesNotContain(result.Warnings, w => w.Contains("CreationDate"));
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero), result.Document.Topics.Single().CreationDate);
    }

    [Fact]
    public void Read_ASmallSnapshotDoesNotCostAMegabyteBuffer()
    {
        var png = new byte[65 * 1024];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(png, 0);
        var entries = Entries();
        entries.Add((TopicA + "/snapshot.png", png));
        var bytes = Build(entries);
        BcfArchiveReader.Read(new MemoryStream(bytes));

        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = BcfArchiveReader.Read(new MemoryStream(bytes));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(png.Length, result.Document.Topics.Single().SnapshotPng.Length);
        Assert.True(allocated < 1024 * 1024, "allocated " + allocated);
    }

    private static List<(string Name, byte[] Data)> Entries()
    {
        return new List<(string Name, byte[] Data)>
        {
            ("bcf.version", Encoding.UTF8.GetBytes("<Version VersionId=\"2.1\"/>")),
            (TopicA + "/markup.bcf", Encoding.UTF8.GetBytes(Markup("2026-12-01T00:00:00Z"))),
        };
    }

    private static string Markup(string created)
    {
        return $"<Markup><Topic Guid=\"{TopicA}\"><Title>Real</Title><CreationDate>{created}</CreationDate>" +
            "<CreationAuthor>a</CreationAuthor></Topic></Markup>";
    }

    private static byte[] Build(List<(string Name, byte[] Data)> entries, bool zip64Sizes = false, bool understateDirectory = false,
        byte[] archiveComment = null, byte[] lastEntryComment = null, bool digitalSignature = false)
    {
        var stream = new MemoryStream();
        var w = new BinaryWriter(stream);
        var offsets = new List<long>();
        foreach (var (name, data) in entries)
        {
            offsets.Add(stream.Position);
            var nameBytes = Encoding.UTF8.GetBytes(name);
            w.Write(0x04034b50u); w.Write((ushort)45); w.Write((ushort)0); w.Write((ushort)0);
            w.Write((ushort)0); w.Write((ushort)0x5B81); w.Write(Crc(data));
            w.Write(zip64Sizes ? uint.MaxValue : (uint)data.Length); w.Write(zip64Sizes ? uint.MaxValue : (uint)data.Length);
            w.Write((ushort)nameBytes.Length); w.Write((ushort)(zip64Sizes ? 20 : 0)); w.Write(nameBytes);
            if (zip64Sizes) { w.Write((ushort)1); w.Write((ushort)16); w.Write((ulong)data.Length); w.Write((ulong)data.Length); }
            w.Write(data);
        }

        var directoryStart = stream.Position;
        long firstHeaderEnd = 0;
        for (var i = 0; i < entries.Count; i++)
        {
            var (name, data) = entries[i];
            var nameBytes = Encoding.UTF8.GetBytes(name);
            var comment = i == entries.Count - 1 && lastEntryComment != null ? lastEntryComment : new byte[0];
            w.Write(0x02014b50u); w.Write((ushort)45); w.Write((ushort)45); w.Write((ushort)0); w.Write((ushort)0);
            w.Write((ushort)0); w.Write((ushort)0x5B81); w.Write(Crc(data));
            w.Write(zip64Sizes ? uint.MaxValue : (uint)data.Length); w.Write(zip64Sizes ? uint.MaxValue : (uint)data.Length);
            w.Write((ushort)nameBytes.Length); w.Write((ushort)(zip64Sizes ? 20 : 0)); w.Write((ushort)comment.Length);
            w.Write((ushort)0); w.Write((ushort)0); w.Write(0u); w.Write((uint)offsets[i]); w.Write(nameBytes);
            if (zip64Sizes) { w.Write((ushort)1); w.Write((ushort)16); w.Write((ulong)data.Length); w.Write((ulong)data.Length); }
            w.Write(comment);
            if (i == 0) firstHeaderEnd = stream.Position;
        }
        if (digitalSignature) { w.Write(0x05054b50u); w.Write((ushort)0); }

        var directorySize = (understateDirectory ? firstHeaderEnd : stream.Position) - directoryStart;
        var count = (ushort)(understateDirectory ? 1 : entries.Count);
        var trailer = archiveComment ?? new byte[0];
        w.Write(0x06054b50u); w.Write((ushort)0); w.Write((ushort)0); w.Write(count); w.Write(count);
        w.Write((uint)directorySize); w.Write((uint)directoryStart); w.Write((ushort)trailer.Length); w.Write(trailer);
        w.Flush();
        return stream.ToArray();
    }

    private static uint Crc(byte[] data)
    {
        var crc = uint.MaxValue;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xEDB88320u);
        }
        return ~crc;
    }
}
