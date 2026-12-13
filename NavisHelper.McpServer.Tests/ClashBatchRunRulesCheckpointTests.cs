using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashBatchRunRulesCheckpointTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory().FullName;
    private string Source => Path.Combine(_directory, "model.nwd");
    private string Root => Path.Combine(_directory, "checkpoints");
    private readonly string _id = "clash-run-" + Guid.NewGuid().ToString("N");
    private readonly List<string> _catalog = new() { Guid.NewGuid().ToString("N") + "A", Guid.NewGuid().ToString("N") + "B" };

    public ClashBatchRunRulesCheckpointTests() => File.WriteAllText(Source, "first");
    public void Dispose() => Directory.Delete(_directory, true);

    private ClashRunCheckpoint Open(int interval = 2) => new(Root, interval, Source, new[] { "source 1" }, _catalog);
    private ClashRunBatchResponse Snapshot(int count) => new()
    {
        Applied = true, State = "running", IsRunning = true, OperationId = _id, TotalTestCount = 2,
        ProcessedTestCount = count, SucceededTestCount = count, RemainingTestCount = 2 - count,
        Tests = Enumerable.Range(1, 2).Select(i => new ClashRunTestResult
        {
            Index = i, TestName = i == 1 ? "A" : "B", Status = i <= count ? "completed" : "pending", TestHandle = ClashHandleHelper.BuildTestHandle(i),
        }).ToList(),
    };

    [Fact]
    public void DefaultAndDryRunCreateNothing()
    {
        Assert.Null(new ClashRunBatchRequest().CheckpointEveryNTests);
        Assert.False(Open(0).Due(2));
        Assert.False(Open().Due(1));
        Assert.True(Open().Due(2));
        Assert.False(Directory.Exists(Root));
    }

    [Fact]
    public void FreshReaderRecoversProgressButNeverALiveOperation()
    {
        var writer = Open();
        writer.Save(Snapshot(0));
        writer.Save(Snapshot(1));
        Assert.Equal(1, writer.Saved);
        var history = Open(0).Read(_id);
        Assert.False(history.Applied);
        Assert.False(history.IsRunning);
        Assert.Null(history.OperationId);
        Assert.Equal(_id, history.CheckpointId);
        Assert.Equal("checkpoint", history.State);
        Assert.Equal(new[] { "completed", "pending" }, history.Tests.Select(t => t.Status));
        Assert.Single(history.Warnings);
        Assert.Single(Directory.GetFiles(Root));
    }

    [Fact]
    public void InterruptedAtomicReplacementLeavesPriorProgressReadable()
    {
        var writer = Open();
        writer.Save(Snapshot(1));
        Assert.Throws<IOException>(() => AtomicExport.Write(writer.FileName, true, stream =>
        {
            stream.WriteByte(1);
            throw new IOException("interrupted");
        }));
        Assert.Equal(1, Open(0).Read(_id).ProcessedTestCount);
        Assert.Single(Directory.GetFiles(Root));
    }

    [Fact]
    public void RejectChangedContentOrTestsAndNeverAcceptACallerPath()
    {
        Open().Save(Snapshot(1));
        Assert.Throws<InvalidDataException>(() => Open().Read("../" + _id));
        var changed = new ClashRunCheckpoint(Root, 0, Source, new[] { "other" }, _catalog);
        Assert.Throws<InvalidDataException>(() => changed.Read(_id));
        _catalog.Reverse();
        Assert.Throws<InvalidDataException>(() => Open().Read(_id));
        _catalog.Reverse();
        File.WriteAllText(Source, "other");
        Assert.Throws<InvalidDataException>(() => Open().Read(_id));
    }

    [Fact]
    public void ReferencedFileChangesInvalidateNwfIdentityEvenWithUnchangedGuid()
    {
        string Key() => ClashRunCheckpoint.ModelIdentity(Path.ChangeExtension(Source, ".nwf"), Guid.Empty, Path.GetFileName(Source));
        var before = Key();
        File.WriteAllText(Source, "other");
        Assert.NotEqual(before, Key());
    }

    [Fact]
    public void RejectContradictoryOutcomesEvenWithAMatchingTotal()
    {
        var run = Snapshot(1);
        run.Tests[0].Status = "failed";
        Open().Save(run);
        Assert.Throws<InvalidDataException>(() => Open().Read(_id));
    }

    [Fact]
    public void RejectInconsistentRows()
    {
        var writer = Open();
        var run = Snapshot(1);
        run.Tests[0].TestHandle = run.Tests[1].TestHandle;
        writer.Save(run);
        Assert.Throws<InvalidDataException>(() => Open().Read(_id));
    }
}
