using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.McpServer.Services;

internal sealed class McpCallLogger
{
    internal const string LogDirectoryEnvironmentVariable = "NAVISHELPER_MCP_LOG_DIR";
    private const long MaxLogFileBytes = 5 * 1024 * 1024;
    private const int BackupFileCount = 3;
    private const int RetentionDays = 14;

    private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly Mutex CrossProcessMutex = new Mutex(false, "NavisHelperMcpCallLogger");
    private readonly object _syncRoot = new object();
    private readonly string _logDirectory;
    private DateTime? _lastCleanupDateUtc;
    private string _clientName;
    private string _clientVersion;

    public McpCallLogger()
        : this(Environment.GetEnvironmentVariable(LogDirectoryEnvironmentVariable))
    {
    }

    internal McpCallLogger(string logDirectory)
    {
        var directory = ResolveLogDirectory(logDirectory);
        Directory.CreateDirectory(directory);
        _logDirectory = directory;
    }

    internal static string ResolveLogDirectory(string configuredDirectory)
    {
        if (!string.IsNullOrWhiteSpace(configuredDirectory))
            return configuredDirectory;

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NavisHelper",
            "Mcp",
            "logs");
    }

    public string LogFilePath
    {
        get { return GetCurrentLogFilePath(); }
    }

    public string ClientName
    {
        get { lock (_syncRoot) return _clientName; }
    }

    public McpRecentCallsResponse GetRecentCalls(int lineCount) => GetRecentCalls(lineCount, DateTime.UtcNow.Date);

    // The day is passed in so a read near UTC midnight sees one consistent "today".
    internal McpRecentCallsResponse GetRecentCalls(int lineCount, DateTime todayUtc)
    {
        if (lineCount < 1)
            lineCount = 1;
        if (lineCount > 200)
            lineCount = 200;

        todayUtc = todayUtc.Date;
        var logFilePath = GetLogFilePath(todayUtc);
        var lines = ReadTailLines(logFilePath, lineCount);
        for (var daysBack = 1; daysBack <= RetentionDays && lines.Count < lineCount; daysBack++)
        {
            var earlierLines = ReadTailLines(GetLogFilePath(todayUtc.AddDays(-daysBack)), lineCount - lines.Count);
            lines.InsertRange(0, earlierLines);
        }
        return new McpRecentCallsResponse
        {
            LogFilePath = logFilePath,
            RequestedLineCount = lineCount,
            ReturnedLineCount = lines.Count,
            Lines = lines,
        };
    }

    public void LogHostCall(
        string command,
        string requestId,
        InstanceDiscoveryRecord record,
        long elapsedMilliseconds,
        string status,
        string errorCode,
        string errorMessage,
        object responseSummary)
    {
        var elapsedHuman = ElapsedTimeFormatter.Format(elapsedMilliseconds);
        var reportElapsedToUser = elapsedMilliseconds >= ElapsedTimeFormatter.ReportThresholdMs;
        Log(new
        {
            event_name = "host_call",
            timestamp_utc = DateTime.UtcNow,
            command = command,
            request_id = requestId,
            status = status,
            elapsed_ms = elapsedMilliseconds,
            elapsed_human = elapsedHuman,
            report_elapsed_to_user = reportElapsedToUser,
            user_elapsed_message = reportElapsedToUser ? ElapsedTimeFormatter.BuildUserMessage(elapsedMilliseconds) : null,
            instance_id = record == null ? null : record.InstanceId,
            pipe_name = record == null ? null : record.PipeName,
            pid = record == null ? (int?)null : record.Pid,
            navisworks_version = record == null ? null : record.NavisworksVersion,
            document_title = record == null ? null : record.DocumentTitle,
            plugin_assembly_path = record == null ? null : record.PluginAssemblyPath,
            plugin_assembly_last_write_utc = record == null ? null : record.PluginAssemblyLastWriteUtc,
            plugin_assembly_length = record == null ? null : record.PluginAssemblyLength,
            error_code = errorCode,
            error_message = errorMessage,
            response_summary = responseSummary,
        });
    }

    public void LogStartNavisworks(StartNavisworksResponse response, WindowsLaunchEnvironmentFacts environmentFacts)
    {
        if (response == null)
            throw new ArgumentNullException(nameof(response));

        // A start that attached to an already-running host launched no process, so
        // there are no launch-environment facts to report. Rejecting null here turned
        // that outcome into an ArgumentNullException instead of an answer, which is
        // how the attach path failed the first time it ran end to end.
        Log(new
        {
            event_name = "start_navisworks",
            timestamp_utc = DateTime.UtcNow,
            status = response.HostReady ? "ok" : response.Outcome,
            outcome = response.Outcome,
            elapsed_ms = response.ElapsedMs,
            elapsed_human = response.ElapsedHuman,
            startup_elapsed_ms = response.StartupElapsedMs,
            navisworks_version = response.NavisworksVersion,
            roamer_file_name = string.IsNullOrWhiteSpace(response.RoamerPath) ? null : Path.GetFileName(response.RoamerPath),
            file_name = string.IsNullOrWhiteSpace(response.FilePath) ? null : Path.GetFileName(response.FilePath),
            opened_recent_file = response.OpenedRecentFile,
            wait_for_host = response.WaitedForHost,
            host_ready = response.HostReady,
            process_created = response.ProcessCreated,
            process_exited = response.ProcessExited,
            process_id = response.ProcessId,
            exit_code = response.ExitCode,
            failure_reason = response.FailureReason,
            instance_id = response.Host == null ? null : response.Host.InstanceId,
            environment = environmentFacts == null ? null : new
            {
                process_windir_present = environmentFacts.ProcessWindirPresent,
                process_windir_valid = environmentFacts.ProcessWindirValid,
                windir_source = environmentFacts.WindirSource,
                process_system_root_present = environmentFacts.ProcessSystemRootPresent,
                process_system_root_valid = environmentFacts.ProcessSystemRootValid,
                system_root_source = environmentFacts.SystemRootSource,
                fonts_uri_valid = environmentFacts.FontsUriValid,
                working_directory_set = environmentFacts.WorkingDirectorySet,
            },
        });
    }

    public void SetClient(string name, string version)
    {
        lock (_syncRoot)
        {
            _clientName = name;
            _clientVersion = version;
        }
    }

    /// <summary>
    /// Records the client the first time it becomes known and returns true only then.
    /// One stdio server process serves one client, so this is once per session.
    /// </summary>
    public bool TrySetClientOnce(string name, string version)
    {
        lock (_syncRoot)
        {
            if (_clientName != null)
                return false;
            _clientName = name;
            _clientVersion = version;
            return true;
        }
    }

    public void Log(object entry)
    {
        try
        {
            lock (_syncRoot)
            {
                var json = JsonSerializer.SerializeToNode(entry, JsonOptions);
                if (_clientName != null && json is JsonObject fields)
                {
                    fields["client_name"] = _clientName;
                    fields["client_version"] = _clientVersion;
                }
                var line = json?.ToJsonString(JsonOptions) ?? "null";
                var logFilePath = GetCurrentLogFilePath();
                var hasMutex = false;
                try
                {
                    try
                    {
                        hasMutex = CrossProcessMutex.WaitOne(TimeSpan.FromSeconds(2));
                    }
                    catch (AbandonedMutexException)
                    {
                        hasMutex = true;
                    }

                    if (!hasMutex)
                        return;

                    var cleanupDateUtc = DateTime.UtcNow.Date;
                    if (_lastCleanupDateUtc != cleanupDateUtc)
                    {
                        DeleteExpiredLogFiles(_logDirectory);
                        _lastCleanupDateUtc = cleanupDateUtc;
                    }

                    RotateLogFileIfNeeded(logFilePath);

                    using var stream = new FileStream(logFilePath, FileMode.Append, FileAccess.Write, FileShare.Read);
                    using var writer = new StreamWriter(stream, Encoding.UTF8);
                    writer.WriteLine(line);
                }
                finally
                {
                    if (hasMutex)
                        CrossProcessMutex.ReleaseMutex();
                }
            }
        }
        catch
        {
        }
    }

    private static List<string> ReadTailLines(string filePath, int lineCount)
    {
        var lines = new Queue<string>();
        try
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return new List<string>();

            foreach (var path in EnumerateLogReadPaths(filePath))
            {
                try
                {
                    if (!File.Exists(path))
                        continue;

                    foreach (var line in File.ReadLines(path, Encoding.UTF8))
                    {
                        lines.Enqueue(line);
                        while (lines.Count > lineCount)
                            lines.Dequeue();
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
            return new List<string>();
        }

        return lines.ToList();
    }

    private static IEnumerable<string> EnumerateLogReadPaths(string filePath)
    {
        for (var index = BackupFileCount; index >= 1; index--)
            yield return GetBackupPath(filePath, index);

        yield return filePath;
    }

    private string GetCurrentLogFilePath()
    {
        return GetLogFilePath(DateTime.UtcNow);
    }

    private string GetLogFilePath(DateTime dateUtc)
    {
        return Path.Combine(_logDirectory, "mcp-calls-" + dateUtc.ToString("yyyyMMdd") + ".jsonl");
    }

    private static void RotateLogFileIfNeeded(string logFilePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(logFilePath) || !File.Exists(logFilePath))
                return;

            var info = new FileInfo(logFilePath);
            if (info.Length < MaxLogFileBytes)
                return;

            var oldestBackupPath = GetBackupPath(logFilePath, BackupFileCount);
            if (File.Exists(oldestBackupPath))
                File.Delete(oldestBackupPath);

            for (var index = BackupFileCount - 1; index >= 1; index--)
            {
                var sourcePath = GetBackupPath(logFilePath, index);
                if (!File.Exists(sourcePath))
                    continue;

                File.Move(sourcePath, GetBackupPath(logFilePath, index + 1));
            }

            File.Move(logFilePath, GetBackupPath(logFilePath, 1));
        }
        catch
        {
        }
    }

    private static string GetBackupPath(string logFilePath, int index)
    {
        return logFilePath + "." + index;
    }

    private static void DeleteExpiredLogFiles(string directory)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                return;

            var cutoffUtc = DateTime.UtcNow.Date.AddDays(-RetentionDays);
            foreach (var path in Directory.EnumerateFiles(directory, "mcp-calls-*.jsonl*"))
            {
                try
                {
                    var fileName = Path.GetFileName(path);
                    if (string.IsNullOrWhiteSpace(fileName) || fileName.Length < "mcp-calls-yyyyMMdd".Length)
                        continue;

                    var dateText = fileName.Substring("mcp-calls-".Length, "yyyyMMdd".Length);
                    DateTime date;
                    if (!DateTime.TryParseExact(dateText, "yyyyMMdd", null, System.Globalization.DateTimeStyles.AssumeUniversal, out date))
                        continue;

                    if (date.Date < cutoffUtc)
                        File.Delete(path);
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }
}
