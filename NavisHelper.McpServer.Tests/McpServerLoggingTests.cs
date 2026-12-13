using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using NavisHelper.McpServer.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Host.CreateApplicationBuilder adds an EventLog provider on Windows, so every
// tool failure the MCP SDK logs at Error landed in the Windows Application log.
// The server logs to stderr only; stdout belongs to the MCP protocol.
[Collection("MCP stdio")]
public sealed class McpServerLoggingTests
{
    [Fact]
    public void ServerLogsToStandardErrorOnlyAndNeverToTheWindowsEventLog()
    {
        var builder = Host.CreateApplicationBuilder(Array.Empty<string>());
        McpServerLogging.Configure(builder.Logging);
        using var host = builder.Build();

        var providers = host.Services.GetServices<ILoggerProvider>().Select(provider => provider.GetType().Name).ToList();
        Assert.DoesNotContain(providers, name => name.Contains("EventLog", StringComparison.Ordinal));
        Assert.Contains(providers, name => name.Contains("Console", StringComparison.Ordinal));

        var console = host.Services.GetRequiredService<IOptionsMonitor<ConsoleLoggerOptions>>().CurrentValue;
        Assert.Equal(LogLevel.Trace, console.LogToStandardErrorThreshold);
        Assert.Equal(ConsoleLoggerQueueFullMode.DropWrite, console.QueueFullMode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DiagnosticLoggingIsOptIn(bool verbose)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        if (verbose)
            builder.Logging.AddFilter("ModelContextProtocol", LogLevel.Information);
        McpServerLogging.Configure(builder.Logging);
        using var host = builder.Build();
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("ModelContextProtocol.Server");
        Assert.Equal(verbose, logger.IsEnabled(LogLevel.Information));
        Assert.True(logger.IsEnabled(LogLevel.Warning));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FiveThousandCallsCompleteWithUnreadStandardError(bool verbose)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { typeof(McpServerLogging).Assembly.Location },
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var key in start.Environment.Keys.ToArray())
        {
            if (key.Replace("__", ":").StartsWith("Logging:", StringComparison.OrdinalIgnoreCase))
                start.Environment.Remove(key);
        }
        if (verbose)
            start.Environment["Logging__LogLevel__Default"] = "Information";
        start.Environment.Remove(McpToolProfile.EnvironmentVariableName);
        using var process = Process.Start(start)!;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        try
        {
            // Leave stderr unread for the whole RPC loop, as in a synchronous Python client.
            var init = new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "stdio-probe", version = "1" } };
            await Exchange(0, "initialize", init);
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""".AsMemory(), token);
            var call = new { name = "mcp_error_contract", arguments = new { } };
            for (int id = 1; id <= 5000; id++)
                await Exchange(id, "tools/call", call);

            // In verbose mode let the writer flush queued diagnostics during shutdown.
            var diagnostics = verbose ? process.StandardError.ReadToEndAsync(token) : null;
            process.StandardInput.Close();
            await process.WaitForExitAsync(token);
            Assert.Equal(0, process.ExitCode);
            if (diagnostics != null)
                Assert.Contains("info:", await diagnostics);
            else
                Assert.DoesNotContain("info:", await process.StandardError.ReadToEndAsync(token));
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }

        async Task Exchange(int id, string method, object parameters)
        {
            var json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters });
            await process.StandardInput.WriteLineAsync(json.AsMemory(), token);
            await process.StandardInput.FlushAsync(token);
            using var reply = JsonDocument.Parse((await process.StandardOutput.ReadLineAsync(token))!);
            Assert.Equal(id, reply.RootElement.GetProperty("id").GetInt32());
            var result = reply.RootElement.GetProperty("result");
            Assert.False(result.TryGetProperty("isError", out var error) && error.GetBoolean());
        }
    }
}
