using System.Reflection;
using System.Text.Json;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class McpToolErrorsTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), "NavisHelper-McpToolErrors-" + Guid.NewGuid().ToString("N"));

    public McpToolErrorsTests() => Directory.CreateDirectory(_tempDirectory);

    // Both former copies treated any text before ':' as an error code, so a Windows path
    // reported "C" and free text reported its first words.
    [Theory]
    [InlineData(@"C:\work\model.nwd was not found.")]
    [InlineData("Unexpected state: the plan is empty.")]
    public void TextBeforeAColon_IsACodeOnlyWhenItIsAKnownErrorCode(string message)
    {
        Assert.Equal(nameof(InvalidOperationException), McpToolErrors.ExtractErrorCode(new InvalidOperationException(message)));
        Assert.Equal(
            ErrorCodes.NoActiveView,
            McpToolErrors.ExtractErrorCode(new InvalidOperationException(ErrorCodes.NoActiveView + ": No active view.")));
    }

    [Fact]
    public void HostTransportJsonAndCancellationExceptions_KeepTheirMapping()
    {
        Assert.Equal(ErrorCodes.HostBusy, McpToolErrors.ExtractErrorCode(new HostCallException(ErrorCodes.HostBusy, "busy")));
        Assert.Equal(ErrorCodes.TransportConnectFailed, McpToolErrors.ExtractErrorCode(new IOException("pipe broken")));
        Assert.Equal(ErrorCodes.TransportConnectFailed, McpToolErrors.ExtractErrorCode(new EndOfStreamException()));
        Assert.Equal(ErrorCodes.SchemaViolation, McpToolErrors.ExtractErrorCode(new JsonException("bad json")));
        Assert.Equal(ErrorCodes.RequestTimeout, McpToolErrors.ExtractErrorCode(new OperationCanceledException()));
    }

    [Fact]
    public void HostToolsNoLongerCarryTheirOwnErrorCodeParser()
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        Assert.Null(typeof(NavisworksHostTools).GetMethod("ExtractErrorCode", flags));
        Assert.Null(typeof(HostBridgeClient).GetMethod("ExtractErrorCode", flags));
    }

    [Fact]
    public async Task HealthStep_RethrowsCancellationWhenTheClientCancelled()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var response = new McpHealthCheckResponse();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NavisworksHostTools.RunHealthStep(
            response, "host_status", () => Task.FromCanceled(cancellation.Token), cancellation.Token));
    }

    [Fact]
    public async Task HealthStep_RecordsATimeoutThatIsNotAClientCancel()
    {
        var response = new McpHealthCheckResponse();

        await NavisworksHostTools.RunHealthStep(
            response, "host_status", () => throw new OperationCanceledException("host timed out"), CancellationToken.None);

        var step = Assert.Single(response.Checks);
        Assert.False(step.Ok);
        Assert.Equal(ErrorCodes.RequestTimeout, step.ErrorCode);
    }

    [Fact]
    public async Task HealthCheck_ReadsTheLogPathWithoutListingHosts()
    {
        var logger = new McpCallLogger(Path.Combine(_tempDirectory, "logs"));
        var instances = Path.Combine(_tempDirectory, "instances");
        Directory.CreateDirectory(instances);
        var client = new HostBridgeClient(logger, instances, _ => "stale", TimeSpan.FromMilliseconds(40));
        var tools = new NavisworksHostTools(
            new NavisworksToolContext(client, null, null, null, null),
            new McpReadOnlyMode(false, Array.Empty<MethodInfo>()));

        var response = await tools.McpHealthCheck(includeViewpointCheck: false, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(logger.LogFilePath, response.LogFilePath);
        Assert.DoesNotContain(
            logger.GetRecentCalls(200).Lines,
            line => line.Contains("\"list_navisworks_hosts\"", StringComparison.Ordinal));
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
