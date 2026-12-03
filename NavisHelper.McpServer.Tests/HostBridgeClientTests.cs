using System.Text.Json;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class InstanceDiscoveryStoreTests : IDisposable
{
    private readonly string _tempDirectory;

    public InstanceDiscoveryStoreTests()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), "NavisHelper-HostBridgeClientTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDirectory);
    }

    [Fact]
    public void TryDelete_RemovesUnreachableRecordEvenWhenPidIsPresent()
    {
        var record = new InstanceDiscoveryRecord
        {
            InstanceId = "nw-2027-unreachable",
            Pid = Environment.ProcessId,
        };
        var path = Path.Combine(_tempDirectory, record.InstanceId + ".json");
        File.WriteAllText(path, "{}");

        var deleted = InstanceDiscoveryStore.TryDelete(record, _tempDirectory);

        Assert.True(deleted);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void TryDelete_RejectsMissingOrUnsafeInstanceId()
    {
        var missing = InstanceDiscoveryStore.TryDelete(new InstanceDiscoveryRecord(), _tempDirectory);
        var unsafePath = InstanceDiscoveryStore.TryDelete(
            new InstanceDiscoveryRecord { InstanceId = "..\\outside" },
            _tempDirectory);

        Assert.False(missing);
        Assert.False(unsafePath);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDirectory))
                Directory.Delete(_tempDirectory, true);
        }
        catch
        {
        }
    }
}

public sealed class HostBridgeClientTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), "NavisHelper-HostBridgeClient-" + Guid.NewGuid().ToString("N"));

    public HostBridgeClientTests() => Directory.CreateDirectory(_tempDirectory);

    [Theory]
    [InlineData("alive", true)]
    [InlineData("unverified", true)]
    [InlineData("stale", false)]
    public async Task ConnectTimeout_DeletesDiscoveryRecordOnlyWhenHostProcessIsStale(string probeAfterTimeout, bool shouldKeep)
    {
        var record = new InstanceDiscoveryRecord
        {
            InstanceId = "nw-2027-" + Guid.NewGuid().ToString("N"),
            PipeName = "navishelper-missing-" + Guid.NewGuid().ToString("N"),
            Pid = 424242,
            NavisworksVersion = "2027",
        };
        var path = Path.Combine(_tempDirectory, record.InstanceId + ".json");
        File.WriteAllText(path, JsonSerializer.Serialize(record, HostBridgeClient.RequestJsonOptions));

        var probeCalls = 0;
        var client = new HostBridgeClient(
            new McpCallLogger(),
            _tempDirectory,
            _ => Interlocked.Increment(ref probeCalls) == 1 ? "alive" : probeAfterTimeout,
            TimeSpan.FromMilliseconds(40));

        var ex = await Assert.ThrowsAsync<HostCallException>(() =>
            client.FindItemsAsync(new FindItemsRequest(), TestContext.Current.CancellationToken));

        Assert.Equal(ErrorCodes.TransportConnectFailed, ex.ErrorCode);
        Assert.Equal(shouldKeep, File.Exists(path));
    }

    [Fact]
    public void TryDeleteIfStale_RespectsRealHostProcessProbe()
    {
        var record = new InstanceDiscoveryRecord
        {
            InstanceId = "nw-2027-dead-" + Guid.NewGuid().ToString("N"),
            Pid = int.MaxValue,
        };
        var path = Path.Combine(_tempDirectory, record.InstanceId + ".json");
        File.WriteAllText(path, JsonSerializer.Serialize(record, HostBridgeClient.RequestJsonOptions));

        Assert.False(InstanceDiscoveryStore.TryDeleteIfStale(record, _tempDirectory, _ => "alive"));
        Assert.True(File.Exists(path));
        Assert.False(InstanceDiscoveryStore.TryDeleteIfStale(record, _tempDirectory, _ => "unverified"));
        Assert.Empty(InstanceDiscoveryStore.LoadAliveRecords(_tempDirectory, HostBridgeClient.RequestJsonOptions, _ => "unverified"));
        Assert.True(File.Exists(path));

        Assert.True(InstanceDiscoveryStore.TryDeleteIfStale(record, _tempDirectory));
        Assert.False(File.Exists(path));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDirectory))
                Directory.Delete(_tempDirectory, true);
        }
        catch
        {
        }
    }
}
