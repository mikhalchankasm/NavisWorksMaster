using NavisHelper.McpServer.Services;
using NavisHelper.Agent.Contracts;
using System.Text.Json;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class McpCallLoggerTests : IDisposable
{
    private readonly string _tempDirectory;

    public McpCallLoggerTests()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), "NavisHelper-McpCallLoggerTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDirectory);
    }

    [Fact]
    public void ThisAssemblyRedirectsMcpLogsAwayFromLocalAppData()
    {
        var realDefaultDir = Path.GetFullPath(McpCallLogger.ResolveLogDirectory(null))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var configured = Environment.GetEnvironmentVariable(McpCallLogger.LogDirectoryEnvironmentVariable);
        Assert.False(
            string.IsNullOrWhiteSpace(configured),
            "the module initializer did not set " + McpCallLogger.LogDirectoryEnvironmentVariable + ".");
        var resolved = Path.GetFullPath(McpCallLogger.ResolveLogDirectory(configured))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        Assert.NotEqual(realDefaultDir, resolved, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Log_UsesCurrentDatedFileAndDeletesExpiredDatedLogs()
    {
        var expiredDate = DateTime.UtcNow.Date.AddDays(-30).ToString("yyyyMMdd");
        var expiredLogPath = Path.Combine(_tempDirectory, "mcp-calls-" + expiredDate + ".jsonl");
        File.WriteAllText(expiredLogPath, "{}" + Environment.NewLine);

        var logger = new McpCallLogger(_tempDirectory);
        var expectedCurrentLogPath = Path.Combine(_tempDirectory, "mcp-calls-" + DateTime.UtcNow.ToString("yyyyMMdd") + ".jsonl");

        Assert.Equal(expectedCurrentLogPath, logger.LogFilePath);

        logger.Log(new { event_name = "test" });

        Assert.True(File.Exists(expectedCurrentLogPath));
        Assert.False(File.Exists(expiredLogPath));
    }

    [Fact]
    public void Log_FirstCallOnALoggerDeletesExpiredDatedLogFile()
    {
        var expiredDate = DateTime.UtcNow.Date.AddDays(-30).ToString("yyyyMMdd");
        var expiredLogPath = Path.Combine(_tempDirectory, "mcp-calls-" + expiredDate + ".jsonl");
        File.WriteAllText(expiredLogPath, "{}" + Environment.NewLine);

        var logger = new McpCallLogger(_tempDirectory);
        logger.Log(new { event_name = "first" });

        Assert.False(File.Exists(expiredLogPath));
    }

    [Fact]
    public void Log_SecondCallOnTheSameUtcDayKeepsExpiredDatedLogFileCreatedAfterTheFirst()
    {
        var logger = new McpCallLogger(_tempDirectory);
        logger.Log(new { event_name = "first" });

        var expiredDate = DateTime.UtcNow.Date.AddDays(-30).ToString("yyyyMMdd");
        var expiredLogPath = Path.Combine(_tempDirectory, "mcp-calls-" + expiredDate + ".jsonl");
        File.WriteAllText(expiredLogPath, "{}" + Environment.NewLine);

        logger.Log(new { event_name = "second" });

        Assert.True(File.Exists(expiredLogPath));
    }

    [Fact]
    public void GetRecentCalls_FillsFromEarlierDaysAndBackupsInOrder()
    {
        var logger = new McpCallLogger(_tempDirectory);
        var today = DateTime.UtcNow.Date;
        string LogPath(int daysBack) =>
            Path.Combine(_tempDirectory, "mcp-calls-" + today.AddDays(-daysBack).ToString("yyyyMMdd") + ".jsonl");
        File.WriteAllLines(LogPath(3), new[] { "oldest", "older" });
        File.WriteAllLines(LogPath(1) + ".3", new[] { "yesterday-backup-3" });
        File.WriteAllLines(LogPath(1) + ".1", new[] { "yesterday-backup-1" });
        File.WriteAllLines(LogPath(1), new[] { "yesterday" });
        File.WriteAllLines(LogPath(0) + ".1", new[] { "today-backup" });
        File.WriteAllLines(LogPath(0), new[] { "today" });

        var recent = logger.GetRecentCalls(6, today);

        Assert.Equal(LogPath(0), recent.LogFilePath);
        Assert.Equal(6, recent.RequestedLineCount);
        Assert.Equal(6, recent.ReturnedLineCount);
        Assert.Equal(new[] { "older", "yesterday-backup-3", "yesterday-backup-1", "yesterday", "today-backup", "today" }, recent.Lines);
    }

    [Fact]
    public void GetRecentCalls_WithoutTodaysLogIncludesRetentionBoundaryButExcludesExpiredLogs()
    {
        var today = DateTime.UtcNow.Date;
        var retained = Path.Combine(_tempDirectory, "mcp-calls-" + today.AddDays(-14).ToString("yyyyMMdd") + ".jsonl.1");
        var expired = Path.Combine(_tempDirectory, "mcp-calls-" + today.AddDays(-15).ToString("yyyyMMdd") + ".jsonl");
        File.WriteAllLines(retained, new[] { "retained" });
        File.WriteAllLines(expired, new[] { "expired" });

        var recent = new McpCallLogger(_tempDirectory).GetRecentCalls(5, today);

        Assert.Equal(1, recent.ReturnedLineCount);
        Assert.Equal(new[] { "retained" }, recent.Lines);
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 1)]
    [InlineData(201, 200)]
    public void GetRecentCalls_ClampsCountWhenReadingEarlierLogs(int requested, int expected)
    {
        var today = DateTime.UtcNow.Date;
        var yesterday = Path.Combine(_tempDirectory, "mcp-calls-" + today.AddDays(-1).ToString("yyyyMMdd") + ".jsonl");
        var lines = Enumerable.Range(1, 250).Select(value => value.ToString()).ToArray();
        File.WriteAllLines(yesterday, lines);

        var recent = new McpCallLogger(_tempDirectory).GetRecentCalls(requested, today);

        Assert.Equal(expected, recent.RequestedLineCount);
        Assert.Equal(expected, recent.ReturnedLineCount);
        Assert.Equal(lines.TakeLast(expected), recent.Lines);
    }

    [Theory]
    [InlineData(StartNavisworksOutcomes.HostReady, true, "ok")]
    [InlineData(StartNavisworksOutcomes.ProcessExited, false, "process_exited")]
    [InlineData(StartNavisworksOutcomes.HostTimeout, false, "host_timeout")]
    [InlineData(StartNavisworksOutcomes.ProcessCreated, false, "process_created")]
    public void LogStartNavisworks_UsesOutcomeStatusAndSafeEnvironmentFacts(
        string outcome,
        bool hostReady,
        string expectedStatus)
    {
        var logger = new McpCallLogger(_tempDirectory);
        logger.LogStartNavisworks(
            new StartNavisworksResponse
            {
                Outcome = outcome,
                HostReady = hostReady,
                ProcessCreated = true,
                ProcessExited = outcome == StartNavisworksOutcomes.ProcessExited,
                ExitCode = outcome == StartNavisworksOutcomes.ProcessExited ? -1 : null,
                ProcessId = 123,
                RoamerPath = @"C:\Program Files\Autodesk\Navisworks Manage 2027\Roamer.exe",
                FilePath = @"D:\Example Project\sample model.nwd",
                WaitedForHost = outcome != StartNavisworksOutcomes.ProcessCreated,
                FailureReason = hostReady ? null : "test failure",
                StartupElapsedMs = 25,
                ElapsedMs = 25,
                ElapsedHuman = "25 ms",
            },
            new WindowsLaunchEnvironmentFacts
            {
                ProcessWindirPresent = false,
                ProcessWindirValid = false,
                WindirSource = "machine",
                ProcessSystemRootPresent = true,
                ProcessSystemRootValid = true,
                SystemRootSource = "process",
                FontsUriValid = true,
                WorkingDirectorySet = true,
            });

        using var document = JsonDocument.Parse(File.ReadLines(logger.LogFilePath).Last());
        var root = document.RootElement;
        Assert.Equal(expectedStatus, root.GetProperty("status").GetString());
        Assert.Equal(outcome, root.GetProperty("outcome").GetString());
        Assert.Equal("sample model.nwd", root.GetProperty("file_name").GetString());
        Assert.False(root.TryGetProperty("file_path", out _));
        Assert.Equal("machine", root.GetProperty("environment").GetProperty("windir_source").GetString());
        Assert.True(root.GetProperty("environment").GetProperty("fonts_uri_valid").GetBoolean());
    }

    [Fact]
    public void LogStartNavisworks_CleanHandoffTimeoutPreservesTimeoutAndExitFacts()
    {
        var logger = new McpCallLogger(_tempDirectory);
        logger.LogStartNavisworks(
            new StartNavisworksResponse
            {
                Outcome = StartNavisworksOutcomes.HostTimeout,
                ProcessCreated = true,
                ProcessExited = true,
                ExitCode = 0,
                ProcessId = 123,
                WaitedForHost = true,
                FailureReason = "Clean handoff timed out.",
                StartupElapsedMs = 1000,
                ElapsedMs = 1001,
                ElapsedHuman = "1.001 s",
            },
            new WindowsLaunchEnvironmentFacts
            {
                WindirSource = "process",
                SystemRootSource = "process",
                FontsUriValid = true,
                WorkingDirectorySet = true,
            });

        using var document = JsonDocument.Parse(File.ReadLines(logger.LogFilePath).Last());
        var root = document.RootElement;
        Assert.Equal("host_timeout", root.GetProperty("status").GetString());
        Assert.Equal("host_timeout", root.GetProperty("outcome").GetString());
        Assert.True(root.GetProperty("process_exited").GetBoolean());
        Assert.Equal(0, root.GetProperty("exit_code").GetInt32());
        Assert.Equal(1000, root.GetProperty("startup_elapsed_ms").GetInt64());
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
