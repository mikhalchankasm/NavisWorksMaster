using System.IO.Pipes;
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

    [Theory]
    [InlineData("alive", "its process is still running", "host_status")]
    [InlineData("stale", "closed before it answered", "start_navisworks")]
    public async Task ConnectionLostDuringACall_SaysWhatHappenedAndThatTheResultIsUnknown(string probeAfterLoss, string expected, string nextStep)
    {
        var record = new InstanceDiscoveryRecord
        {
            InstanceId = "nw-2027-" + Guid.NewGuid().ToString("N"),
            PipeName = "navishelper-drop-" + Guid.NewGuid().ToString("N"),
            Pid = Environment.ProcessId,
            NavisworksVersion = "2027",
        };
        File.WriteAllText(Path.Combine(_tempDirectory, record.InstanceId + ".json"),
            JsonSerializer.Serialize(record, HostBridgeClient.RequestJsonOptions));

        var probeCalls = 0;
        var client = new HostBridgeClient(new McpCallLogger(), _tempDirectory,
            _ => Interlocked.Increment(ref probeCalls) == 1 ? "alive" : probeAfterLoss, TimeSpan.FromSeconds(10));

        // Reads the whole request, then closes the pipe instead of answering, as a closing Navisworks does.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var cancellationToken = deadline.Token;
        var server = Task.Run(async () =>
        {
            await using var pipe = new NamedPipeServerStream(record.PipeName, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            await pipe.WaitForConnectionAsync(cancellationToken);
            var length = new byte[4];
            await pipe.ReadExactlyAsync(length, cancellationToken);
            await pipe.ReadExactlyAsync(new byte[BitConverter.ToInt32(length)], cancellationToken);
        }, cancellationToken);

        var ex = await Assert.ThrowsAsync<HostCallException>(() =>
            client.FindItemsAsync(new FindItemsRequest(), cancellationToken));
        await server;

        Assert.Equal(ErrorCodes.TransportConnectFailed, ex.ErrorCode);
        Assert.Contains("Navisworks 2027 (pid " + Environment.ProcessId + ")", ex.Message, StringComparison.Ordinal);
        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
        Assert.Contains(nextStep, ex.Message, StringComparison.Ordinal);
        Assert.Contains("result of this call is unknown", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("frame", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NoRunningHost_PointsAtStartNavisworks()
    {
        var client = new HostBridgeClient(new McpCallLogger(), _tempDirectory);

        var ex = await Assert.ThrowsAsync<HostCallException>(() =>
            client.FindItemsAsync(new FindItemsRequest(), TestContext.Current.CancellationToken));

        Assert.Equal(ErrorCodes.InstanceNotFound, ex.ErrorCode);
        Assert.Contains("start_navisworks", ex.Message, StringComparison.Ordinal);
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
