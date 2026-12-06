using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #775: buffer allocations count against the archive-wide budget.
public sealed class BcfArchiveReaderAllocationAcceptanceTests
{
    [Fact]
    public void Read_ManyTruncatedEntriesStopAtTheAllocationBudget()
    {
        // Each markup.bcf declares 16 MiB but inflates to 70 KiB: every one forces the one-time expansion.
        var payload = Encoding.UTF8.GetBytes("<Markup>" + new string(' ', 70 * 1024) + "</Markup>");
        var entries = new List<(string Name, byte[] Data, uint DeclaredLength)> { ("bcf.version", Encoding.UTF8.GetBytes("<Version VersionId=\"2.1\"/>"), 0) };
        for (var i = 0; i < 70; i++)
            entries.Add((Guid.NewGuid().ToString("D") + "/markup.bcf", payload, 16u * 1024 * 1024));

        var error = Assert.Throws<InvalidDataException>(() => BcfArchiveReader.Read(new MemoryStream(Build(entries))));
        Assert.Contains("allocation limit", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Read_FortyTruncatedEntriesStayUnderTheBudget()
    {
        var payload = Encoding.UTF8.GetBytes("<Markup>" + new string(' ', 70 * 1024) + "</Markup>");
        var entries = new List<(string Name, byte[] Data, uint DeclaredLength)> { ("bcf.version", Encoding.UTF8.GetBytes("<Version VersionId=\"2.1\"/>"), 0) };
        for (var i = 0; i < 40; i++)
            entries.Add((Guid.NewGuid().ToString("D") + "/markup.bcf", payload, 16u * 1024 * 1024));

        var result = BcfArchiveReader.Read(new MemoryStream(Build(entries)));

        Assert.Empty(result.Document.Topics);
    }

    [Fact]
    public void Read_AFewTruncatedEntriesAreOnlyWarnings()
    {
        var payload = Encoding.UTF8.GetBytes("<Markup>" + new string(' ', 70 * 1024) + "</Markup>");
        var entries = new List<(string Name, byte[] Data, uint DeclaredLength)> { ("bcf.version", Encoding.UTF8.GetBytes("<Version VersionId=\"2.1\"/>"), 0) };
        for (var i = 0; i < 3; i++)
            entries.Add(("bad" + i + "/markup.bcf", payload, 16u * 1024 * 1024));

        var result = BcfArchiveReader.Read(new MemoryStream(Build(entries)));

        Assert.Empty(result.Document.Topics);
        Assert.Contains(result.Warnings, w => w.Contains("bad0") && w.Contains("Unreadable entry"));
    }

    // Deflated entries; DeclaredLength 0 means the real length. The CRC is the real data's.
    private static byte[] Build(List<(string Name, byte[] Data, uint DeclaredLength)> entries)
    {
        var stream = new MemoryStream();
        var w = new BinaryWriter(stream);
        var offsets = new List<long>();
        var packed = new List<byte[]>();
        var crcs = new List<uint>();
        foreach (var (name, data, declared) in entries)
        {
            var compressed = new MemoryStream();
            using (var deflate = new DeflateStream(compressed, CompressionLevel.Fastest, true))
                deflate.Write(data, 0, data.Length);
            var bytes = compressed.ToArray();
            packed.Add(bytes);
            crcs.Add(Crc(data));
            offsets.Add(stream.Position);
            var nameBytes = Encoding.UTF8.GetBytes(name);
            w.Write(0x04034b50u); w.Write((ushort)20); w.Write((ushort)0); w.Write((ushort)8);
            w.Write((ushort)0); w.Write((ushort)0x5B81); w.Write(crcs[crcs.Count - 1]);
            w.Write((uint)bytes.Length); w.Write(declared == 0 ? (uint)data.Length : declared);
            w.Write((ushort)nameBytes.Length); w.Write((ushort)0); w.Write(nameBytes);
            w.Write(bytes);
        }

        var directoryStart = stream.Position;
        for (var i = 0; i < entries.Count; i++)
        {
            var (name, data, declared) = entries[i];
            var nameBytes = Encoding.UTF8.GetBytes(name);
            w.Write(0x02014b50u); w.Write((ushort)20); w.Write((ushort)20); w.Write((ushort)0); w.Write((ushort)8);
            w.Write((ushort)0); w.Write((ushort)0x5B81); w.Write(crcs[i]);
            w.Write((uint)packed[i].Length); w.Write(declared == 0 ? (uint)data.Length : declared);
            w.Write((ushort)nameBytes.Length); w.Write((ushort)0); w.Write((ushort)0);
            w.Write((ushort)0); w.Write((ushort)0); w.Write(0u); w.Write((uint)offsets[i]); w.Write(nameBytes);
        }

        var directorySize = stream.Position - directoryStart;
        w.Write(0x06054b50u); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)entries.Count); w.Write((ushort)entries.Count);
        w.Write((uint)directorySize); w.Write((uint)directoryStart); w.Write((ushort)0);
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
