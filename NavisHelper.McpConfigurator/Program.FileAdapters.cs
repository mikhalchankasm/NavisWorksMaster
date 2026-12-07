using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NavisHelper.McpConfigurator;

internal static partial class Program
{
    internal interface IMcpClientAdapter
    {
        string Id { get; }
        DetectionResult Detect();
        ConfigureResult Configure(string mcpServerPath, bool dryRun, bool createMissing);
        ConfigureResult Remove(bool dryRun, string? ownedByRoot = null);
    }

    internal sealed record DetectionResult(string Status, string Detail, string? ConfigPath = null);

    internal sealed record ConfigureResult(string Status, string Detail, string? BackupPath = null);

    internal abstract class FileAdapter : IMcpClientAdapter
    {
        protected FileAdapter(string id, string displayName, string configPath, string clientRootPath)
        {
            Id = id;
            DisplayName = displayName;
            ConfigPath = configPath;
            ClientRootPath = clientRootPath;
        }

        public string Id { get; }
        protected string DisplayName { get; }
        protected string ConfigPath { get; }
        internal string ReadOnlyConfigPath => ConfigPath;
        protected string ClientRootPath { get; }

        public virtual DetectionResult Detect()
        {
            if (!Directory.Exists(ClientRootPath))
                return new DetectionResult("missing", DisplayName + " client directory was not found; it will be skipped.", ConfigPath);

            return File.Exists(ConfigPath)
                ? new DetectionResult("found", DisplayName + " config found.", ConfigPath)
                : new DetectionResult("missing", DisplayName + " config not found. It will be created when configuring.", ConfigPath);
        }

        public ConfigureResult Configure(string mcpServerPath, bool dryRun, bool createMissing)
        {
            if (!Directory.Exists(ClientRootPath))
            {
                if (!createMissing)
                {
                    return new ConfigureResult(
                        "skipped",
                        $"{DisplayName} client directory was not found. Re-run with --create-missing to create {Path.GetDirectoryName(ConfigPath)}.");
                }
            }

            if (dryRun)
                return new ConfigureResult("dry-run", $"Would configure {DisplayName} at {ConfigPath}.");

            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            var backupPath = BackupIfExists(ConfigPath);
            ConfigureFile(mcpServerPath);
            return new ConfigureResult("configured", $"{DisplayName} now has MCP server '{ServerName}'.", backupPath);
        }

        public ConfigureResult Remove(bool dryRun, string? ownedByRoot = null)
        {
            if (!File.Exists(ConfigPath))
                return new ConfigureResult("skipped", $"{DisplayName} config was not found.");

            object? document = null;
            if (ownedByRoot != null)
            {
                try { document = RemovalOwnership.ReadDocument(Id, ConfigPath); }
                catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException))
                {
                    return new ConfigureResult("skipped", DisplayName);
                }
                if (!OwnsDocument(document, ownedByRoot))
                    return new ConfigureResult("skipped", DisplayName);
            }

            if (dryRun)
                return new ConfigureResult("dry-run", $"Would remove NavisHelper MCP server from {DisplayName} at {ConfigPath}.");

            var backupPath = BackupIfExists(ConfigPath);
            var removed = RemoveFileEntry(document ?? RemovalOwnership.ReadDocument(Id, ConfigPath), ownedByRoot);
            return removed
                ? new ConfigureResult("removed", $"{DisplayName} no longer has MCP server '{ServerName}'.", backupPath)
                : new ConfigureResult("skipped", $"{DisplayName} config did not contain MCP server '{ServerName}'.", backupPath);
        }

        protected virtual bool OwnsDocument(object document, string owner) =>
            RemovalOwnership.IsOwnedDocument(Id, document, owner);

        protected abstract void ConfigureFile(string mcpServerPath);

        protected abstract bool RemoveFileEntry(object document);

        protected virtual bool RemoveFileEntry(object document, string? ownedByRoot) => RemoveFileEntry(document);

        internal const int MaxRetainedBackupsPerFile = 5;

        internal static string? BackupIfExists(string path)
        {
            if (!File.Exists(path))
                return null;

            var prefix = path + ".bak_navishelper_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff");
            string? createdPath = null;
            for (var attempt = 0; attempt < 100; attempt++)
            {
                var backupPath = attempt == 0 ? prefix : prefix + "_" + attempt;
                if (File.Exists(backupPath))
                    continue;
                try
                {
                    File.Copy(path, backupPath, overwrite: false);
                    createdPath = backupPath;
                    break;
                }
                catch (IOException) when (File.Exists(backupPath))
                {
                }
            }

            if (createdPath == null)
            {
                createdPath = prefix + "_" + Guid.NewGuid().ToString("N");
                File.Copy(path, createdPath, overwrite: false);
            }

            PruneOldBackups(path, createdPath);
            return createdPath;
        }

        private static readonly Regex GeneratedBackupSuffixRegex = new(
            @"^\d{8}_\d{6}_\d{3}(?:_\d+|_[0-9a-fA-F]{32})?$",
            RegexOptions.CultureInvariant);

        private static void PruneOldBackups(string configPath, string newestBackupPath)
        {
            var fullConfigPath = Path.GetFullPath(configPath);
            var directory = Path.GetDirectoryName(fullConfigPath);
            var fileName = Path.GetFileName(fullConfigPath);
            if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(fileName))
                return;

            var exactPrefix = fileName + ".bak_navishelper_";
            var newestFull = Path.GetFullPath(newestBackupPath);
            List<string> others;
            try
            {
                others = Directory
                    .EnumerateFiles(directory, exactPrefix + "*")
                    .Where(candidate =>
                    {
                        var candidateName = Path.GetFileName(candidate);
                        if (!candidateName.StartsWith(exactPrefix, StringComparison.OrdinalIgnoreCase))
                            return false;
                        if (string.Equals(Path.GetFullPath(candidate), newestFull, StringComparison.OrdinalIgnoreCase))
                            return false;
                        return GeneratedBackupSuffixRegex.IsMatch(candidateName.Substring(exactPrefix.Length));
                    })
                    .OrderByDescending(candidate => ParseBackupOrderKey(Path.GetFileName(candidate).Substring(exactPrefix.Length)))
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            var keepOthers = Math.Max(0, MaxRetainedBackupsPerFile - 1);
            foreach (var stale in others.Skip(keepOthers))
            {
                try
                {
                    File.Delete(stale);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        private static (string Timestamp, int Sequence, string RawSuffix) ParseBackupOrderKey(string suffix)
        {
            var timestamp = suffix.Length >= 19 ? suffix.Substring(0, 19) : suffix;
            if (suffix.Length <= 20)
                return (timestamp, 0, suffix);
            var tail = suffix.Substring(20);
            return int.TryParse(tail, out var attempt)
                ? (timestamp, attempt, suffix)
                : (timestamp, int.MaxValue, suffix);
        }
    }

    internal sealed class GenericMcpServersJsonAdapter : FileAdapter
    {
        public GenericMcpServersJsonAdapter(string id, string displayName, string configPath, string clientRootPath)
            : base(id, displayName, configPath, clientRootPath)
        {
        }

        protected override void ConfigureFile(string mcpServerPath)
        {
            var root = ReadJsonObject(ConfigPath);
            var servers = EnsureObject(root, "mcpServers");
            var server = EnsureObject(servers, ServerName);
            EnsureLocalTransport(server, "stdio");
            EnsureArray(server, "args");
            server["command"] = mcpServerPath;
            WriteJson(ConfigPath, root);
        }

        protected override bool RemoveFileEntry(object document)
        {
            var root = (JsonObject)document;
            var servers = root["mcpServers"] as JsonObject;
            if (servers == null || !servers.Remove(ServerName))
                return false;

            WriteJson(ConfigPath, root);
            return true;
        }
    }

    internal sealed class OpenCodeJsonAdapter : FileAdapter
    {
        public OpenCodeJsonAdapter(string configPath, string clientRootPath)
            : base("opencode", "opencode", configPath, clientRootPath)
        {
        }

        protected override void ConfigureFile(string mcpServerPath)
        {
            var root = ReadJsonObject(ConfigPath);
            root["$schema"] ??= "https://opencode.ai/config.json";
            var mcp = EnsureObject(root, "mcp");
            var entries = OpenCodeConfig.Entries(root, forMutation: true)!;
            var server = EnsureObject(entries, ServerName);
            EnsureLocalTransport(server, "local");
            var command = EnsureArray(server, "command");
            server["type"] ??= "local";
            if (command.Count == 0)
                command.Add(mcpServerPath);
            else
                command[0] = mcpServerPath;
            if (ReferenceEquals(entries, mcp))
                server["enabled"] ??= true;
            else if (!OpenCodeConfig.IsUsableNativeServer(server))
                throw new InvalidDataException("The native OpenCode NavisHelper entry is malformed; correct it before retrying.");
            WriteJson(ConfigPath, root);
        }

        protected override bool OwnsDocument(object document, string owner) =>
            MatchingEntries((JsonObject)document, owner).Any();

        protected override bool RemoveFileEntry(object document) => RemoveFileEntry(document, null);

        protected override bool RemoveFileEntry(object document, string? ownedByRoot)
        {
            var root = (JsonObject)document;
            var removed = false;
            foreach (var entries in MatchingEntries(root, ownedByRoot))
                removed |= entries.Remove(ServerName);
            if (!removed) return false;
            WriteJson(ConfigPath, root);
            return true;
        }

        private IEnumerable<JsonObject> MatchingEntries(JsonObject root, string? owner)
        {
            if (root["mcp"] is not JsonObject mcp) yield break;
            foreach (var entries in new[] { OpenCodeConfig.NativeServers(mcp), mcp })
            {
                if (entries?.ContainsKey(ServerName) != true) continue;
                if (owner == null || RemovalOwnership.IsOwnedDocument(Id, AsSingleBinding(entries[ServerName]), owner))
                    yield return entries;
            }
        }

        private static JsonObject AsSingleBinding(JsonNode? entry) =>
            new() { ["mcp"] = new JsonObject { [ServerName] = entry?.DeepClone() } };
    }

    internal sealed class ZCodeCliJsonAdapter : FileAdapter
    {
        public ZCodeCliJsonAdapter(string id, string displayName, string configPath, string clientRootPath)
            : base(id, displayName, configPath, clientRootPath)
        {
        }

        protected override void ConfigureFile(string mcpServerPath)
        {
            var root = ReadJsonObject(ConfigPath);
            ZCodeConfig.SetServer(root, mcpServerPath);
            WriteJson(ConfigPath, root);
        }

        protected override bool RemoveFileEntry(object document)
        {
            var root = (JsonObject)document;
            if (!ZCodeConfig.RemoveServer(root))
                return false;

            WriteJson(ConfigPath, root);
            return true;
        }
    }

    internal sealed class DeepSeekHarnessAdapter : FileAdapter
    {
        public DeepSeekHarnessAdapter(string configPath, string clientRootPath)
            : base("deepseek", "DeepSeek Harness", configPath, clientRootPath) { }

        private string ReadText() => File.Exists(ConfigPath) ? File.ReadAllText(ConfigPath, Encoding.UTF8) : "";

        protected override void ConfigureFile(string mcpServerPath)
        {
            var updated = DeepSeekPatchConfig.SetServer(ReadText(), mcpServerPath, out var changed);
            if (changed) WriteTextAtomic(ConfigPath, updated);
        }

        protected override bool RemoveFileEntry(object document)
        {
            var updated = DeepSeekPatchConfig.RemoveServer((string)document, out var changed);
            if (changed) WriteTextAtomic(ConfigPath, updated);
            return changed;
        }
    }

    internal sealed class CodexTomlAdapter : FileAdapter
    {
        public CodexTomlAdapter(string configPath, string clientRootPath)
            : base("codex", "Codex", configPath, clientRootPath)
        {
        }

        protected override void ConfigureFile(string mcpServerPath)
        {
            var original = CodexTomlConfig.ReadFile(ConfigPath);
            var updated = CodexTomlConfig.Configure(original, mcpServerPath);
            if (!string.Equals(original, updated, StringComparison.Ordinal))
                WriteTextAtomic(ConfigPath, updated);
        }
        protected override bool RemoveFileEntry(object document)
        {
            var original = (string)document;
            var updated = CodexTomlConfig.Remove(original);
            if (string.Equals(original, updated, StringComparison.Ordinal))
                return false;

            WriteTextAtomic(ConfigPath, updated);
            return true;
        }
    }
}
