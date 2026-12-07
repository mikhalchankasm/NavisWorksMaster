using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NavisHelper.McpConfigurator;

internal static partial class Program
{
    internal abstract class CliAdapter : IMcpClientAdapter
    {
        protected CliAdapter(string id, string displayName, string executable)
        {
            Id = id;
            DisplayName = displayName;
            Executable = executable;
        }

        public string Id { get; }
        protected string DisplayName { get; }
        protected string Executable { get; }

        public DetectionResult Detect()
        {
            var command = FindExecutable(Executable);
            return command == null
                ? new DetectionResult("missing", DisplayName + " CLI was not found in PATH.")
                : new DetectionResult("found", DisplayName + " CLI found: " + command);
        }

        public virtual ConfigureResult Configure(string mcpServerPath, bool dryRun, bool createMissing)
        {
            var command = FindExecutable(Executable);
            if (command == null)
                return new ConfigureResult("skipped", DisplayName + " CLI was not found.");

            var removeArgs = BuildRemoveArguments().ToList();
            var addArgs = BuildAddArguments(mcpServerPath).ToList();
            if (dryRun)
            {
                return new ConfigureResult(
                    "dry-run",
                    $"Would run: {command} {string.Join(" ", removeArgs.Select(QuoteForDisplay))}; " +
                    $"then {command} {string.Join(" ", addArgs.Select(QuoteForDisplay))}");
            }

            var removeResult = RunProcess(command, removeArgs);
            if (removeResult.ExitCode == -1)
                return new ConfigureResult("failed", DisplayName + " CLI remove timed out: " + removeResult.Output);

            var result = RunProcess(command, addArgs);
            return result.ExitCode == 0
                ? new ConfigureResult("configured", DisplayName + " accepted MCP server '" + ServerName + "'.")
                : new ConfigureResult("failed", DisplayName + " CLI failed: " + result.Output);
        }

        protected abstract bool IsOwnedBy(string root);

        public ConfigureResult Remove(bool dryRun, string? ownedByRoot = null)
        {
            if (ownedByRoot != null && !IsOwnedBy(ownedByRoot))
                return new ConfigureResult("skipped", DisplayName);

            var command = FindExecutable(Executable);
            if (command == null)
                return new ConfigureResult("skipped", DisplayName + " CLI was not found.");

            var removeArgs = BuildRemoveArguments().ToList();
            if (dryRun)
                return new ConfigureResult("dry-run", $"Would run: {command} {string.Join(" ", removeArgs.Select(QuoteForDisplay))}");

            var result = RunProcess(command, removeArgs);
            if (result.ExitCode == -1)
                return new ConfigureResult("failed", DisplayName + " CLI remove timed out: " + result.Output);

            return result.ExitCode == 0
                ? new ConfigureResult("removed", DisplayName + " removed MCP server '" + ServerName + "'.")
                : new ConfigureResult("skipped", DisplayName + " CLI did not remove MCP server '" + ServerName + "': " + result.Output);
        }

        protected abstract IEnumerable<string> BuildRemoveArguments();

        protected abstract IEnumerable<string> BuildAddArguments(string mcpServerPath);
    }

    internal sealed class ClaudeCodeCliAdapter : CliAdapter
    {
        private readonly string _configPath;
        internal string ReadOnlyConfigPath => _configPath;
        private readonly Func<string, string?> _findExecutable;
        private readonly Func<string, IReadOnlyList<string>, string?, ProcessResult> _runProcess;

        protected override bool IsOwnedBy(string root) => RemovalOwnership.IsOwned("claude-code", _configPath, root);

        public ClaudeCodeCliAdapter() : this(Path.Combine(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR"))
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")!, ".claude.json")) { }

        internal ClaudeCodeCliAdapter(string configPath, Func<string, string?>? findExecutable = null,
            Func<string, IReadOnlyList<string>, string?, ProcessResult>? runProcess = null) : base("claude-code", "Claude Code", "claude")
        {
            _configPath = configPath;
            _findExecutable = findExecutable ?? (name => FindExecutable(name));
            _runProcess = runProcess ?? ((fileName, args, stdin) => RunProcess(fileName, args, stdin));
        }

        public override ConfigureResult Configure(string mcpServerPath, bool dryRun, bool createMissing)
        {
            var command = _findExecutable(Executable);
            if (command == null)
                return new ConfigureResult("skipped", DisplayName + " CLI was not found.");

            JsonObject? existing;
            try
            {
                existing = ReadUserServer(_configPath, throwOnError: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                return new ConfigureResult(
                    "failed",
                    $"Could not read {DisplayName} config at {_configPath}: {ex.Message}");
            }

            if (existing != null)
            {
                try
                {
                    EnsureLocalTransport(existing, "stdio");
                    if (existing["args"] != null && existing["args"] is not JsonArray)
                        throw new InvalidDataException("Client configuration property 'args' must be a JSON array.");
                }
                catch (InvalidDataException ex)
                {
                    return new ConfigureResult("failed", ex.Message);
                }
                if (existing["command"] is JsonValue cv &&
                    cv.TryGetValue<string>(out var cur) &&
                    string.Equals(cur, mcpServerPath, StringComparison.Ordinal))
                {
                    return new ConfigureResult("configured", DisplayName + " accepted MCP server '" + ServerName + "'.");
                }
            }
            var removeArgs = BuildRemoveArguments().ToList();
            if (dryRun)
                return new ConfigureResult("dry-run", $"Would configure {DisplayName} MCP server '{ServerName}' via {command}.");

            bool useStdin;
            try
            {
                var help = _runProcess(command, new[] { "mcp", "add-json", "--help" }, null);
                useStdin = help.ExitCode == 0 && help.Output.Contains("stdin", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException))
            {
                return new ConfigureResult("failed", DisplayName + " CLI failed: " + ex.Message);
            }
            if (existing != null && !useStdin)
            {
                try
                {
                    var root = ReadJsonObject(_configPath);
                    var servers = EnsureObject(root, "mcpServers");
                    var entry = servers[ServerName] as JsonObject
                        ?? throw new InvalidDataException("Client configuration property '" + ServerName + "' must be a JSON object.");
                    entry["command"] = mcpServerPath;
                    var backupPath = FileAdapter.BackupIfExists(_configPath);
                    WriteJson(_configPath, root);
                    return new ConfigureResult("configured", DisplayName + " accepted MCP server '" + ServerName + "'.", backupPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
                {
                    return new ConfigureResult("failed", $"Could not update {DisplayName} config at {_configPath}: {ex.Message}");
                }
            }

            var updated = existing == null
                ? new JsonObject { ["type"] = "stdio", ["command"] = mcpServerPath, ["args"] = new JsonArray() }
                : (JsonObject)existing.DeepClone();
            updated["command"] = mcpServerPath;
            var addArgs = useStdin ? new[] { "mcp", "add-json", "--scope", "user", ServerName, "-" } : BuildAddArguments(mcpServerPath).ToArray();
            string error;
            try
            {
                var removeResult = _runProcess(command, removeArgs, null);
                if (removeResult.ExitCode == -1 || (removeResult.ExitCode != 0 && existing != null && ReadUserServer(_configPath, false) != null))
                {
                    if (removeResult.ExitCode == -1 && existing != null) TryRestore(command, removeArgs, existing, updated);
                    return new ConfigureResult("failed", DisplayName + " CLI remove failed: " + removeResult.Output);
                }
                var result = _runProcess(command, addArgs, useStdin ? updated.ToJsonString() : null);
                if (result.ExitCode == 0) return new ConfigureResult("configured", DisplayName + " accepted MCP server '" + ServerName + "'.");
                error = result.Output;
            }
            catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException)) { error = ex.Message; }
            if (existing == null) return new ConfigureResult("failed", DisplayName + " CLI failed: " + error);
            var restored = TryRestore(command, removeArgs, existing, updated);
            return new ConfigureResult("failed",
                DisplayName + " CLI failed" + (restored ? " (restored previous entry): " : " (could not restore previous entry): ") + error);
        }

        private bool TryRestore(string command, List<string> removeArgs, JsonObject previous, JsonObject attempted)
        {
            var current = ReadUserServer(_configPath, false);
            if (current != null && JsonNode.DeepEquals(current, previous)) return true;
            if (current != null && !JsonNode.DeepEquals(current, attempted)) return false;
            try
            {
                if (current != null) _runProcess(command, removeArgs, null);
                if (_runProcess(command, new[] { "mcp", "add-json", "--scope", "user", ServerName, "-" }, previous.ToJsonString()).ExitCode == 0 &&
                    JsonNode.DeepEquals(ReadUserServer(_configPath, false), previous)) return true;
            }
            catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException)) { }
            try
            {
                if (!File.Exists(_configPath)) return false;
                var root = ReadJsonObject(_configPath);
                var servers = EnsureObject(root, "mcpServers");
                if (servers[ServerName] != null && !JsonNode.DeepEquals(servers[ServerName], attempted)) return false;
                servers[ServerName] = previous.DeepClone();
                try { FileAdapter.BackupIfExists(_configPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                WriteJson(_configPath, root);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException) { return false; }
        }

        private static JsonObject? ReadUserServer(string configPath, bool throwOnError)
        {
            try
            {
                if (!File.Exists(configPath)) return null;
                var root = ReadJsonObject(configPath);
                if (root["mcpServers"] == null) return null;
                var servers = root["mcpServers"] as JsonObject ??
                    throw new InvalidDataException("Client configuration property 'mcpServers' must be a JSON object.");
                return servers[ServerName] == null ? null : servers[ServerName] as JsonObject ??
                    throw new InvalidDataException("Client configuration property '" + ServerName + "' must be a JSON object.");
            }
            catch (Exception ex) when (!throwOnError && (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException))
            {
                return null;
            }
        }

        protected override IEnumerable<string> BuildAddArguments(string mcpServerPath)
        {
            yield return "mcp";
            yield return "add";
            yield return "--scope";
            yield return "user";
            yield return ServerName;
            yield return "--";
            yield return mcpServerPath;
        }

        protected override IEnumerable<string> BuildRemoveArguments()
        {
            yield return "mcp";
            yield return "remove";
            yield return "--scope";
            yield return "user";
            yield return ServerName;
        }
    }

}
