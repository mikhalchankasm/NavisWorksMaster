using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class AtomicExportTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("nh-export-");
    private string Target => Path.Combine(_folder.FullName, "Виды.csv");

    [Fact]
    public void FailureAfterPartialWriteLeavesPreviousExportIntact()
    {
        File.WriteAllText(Target, "original");
        Assert.Throws<IOException>(() => AtomicExport.Write(Target, true, stream =>
        {
            stream.WriteByte(1);
            throw new IOException("Interrupted export");
        }));
        Assert.Equal("original", File.ReadAllText(Target));
        Assert.Single(_folder.GetFiles());
    }

    [Fact]
    public void CompetingWriterWinsWithoutOverwrite()
    {
        Assert.Throws<IOException>(() => AtomicExport.Write(Target, false, stream =>
        {
            stream.WriteByte(2);
            File.WriteAllText(Target, "other");
        }));
        Assert.Equal("other", File.ReadAllText(Target));
        Assert.Single(_folder.GetFiles());
    }

    [Fact]
    public void LockedTargetSurvivesACompletedSerialization()
    {
        if (!OperatingSystem.IsWindows()) return;
        File.WriteAllText(Target, "original");
        using (File.Open(Target, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => AtomicExport.WriteText(Target, true, "replacement"));
        Assert.Equal("original", File.ReadAllText(Target));
        Assert.Single(_folder.GetFiles());
    }

    [Fact]
    public void CreateAndReplacePreserveEncodingAndPublishOnlyCompletedBytes()
    {
        AtomicExport.WriteText(Target, false, "Тест");
        Assert.Equal(new byte[] { 0xef, 0xbb, 0xbf }, File.ReadAllBytes(Target)[..3]);
        AtomicExport.Write(Target, true, stream =>
        {
            stream.WriteByte(42);
            Assert.Equal("Тест", File.ReadAllText(Target));
        });
        Assert.Equal(new byte[] { 42 }, File.ReadAllBytes(Target));
        Assert.Single(_folder.GetFiles());
    }

    public void Dispose() => _folder.Delete(true);
}
