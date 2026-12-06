using System;
using System.IO;
using System.Linq;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #777 (BCF writer follow-up of #750).
public sealed class BcfArchiveWriterStreamAcceptanceTests
{
    [Fact]
    public void Write_TruncatesAStreamWhoseLengthIsUnavailable()
    {
        var stream = new LengthlessStream();
        BcfArchiveWriter.Write(Document(50), stream);
        var longLength = stream.RealLength;
        stream.Position = 0;

        BcfArchiveWriter.Write(Document(1), stream);

        Assert.True(stream.RealLength < longLength);
        Assert.Equal(stream.Position, stream.RealLength);
    }

    private static BcfDocument Document(int topics)
    {
        var document = new BcfDocument();
        document.Topics.AddRange(Enumerable.Range(0, topics).Select(i => new BcfTopic
        {
            Guid = Guid.NewGuid(),
            Title = "Topic " + i,
            CreationDate = DateTimeOffset.UnixEpoch,
            CreationAuthor = "a",
            Description = new string('d', 200),
        }));
        return document;
    }

    // Seekable and truncatable, but reports no length (as some wrapper streams do).
    private sealed class LengthlessStream : Stream
    {
        private readonly MemoryStream inner = new MemoryStream();

        public long RealLength => inner.Length;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException("Length is not supported.");
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }
}
