using System.Text.Json.Nodes;
using NavisHelper.McpConfigurator;
using Xunit;
using Configurator = NavisHelper.McpConfigurator.Program;

namespace NavisHelper.McpServer.Tests;

public sealed class ConfiguratorFileSafetyTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "NavisHelperTests", Guid.NewGuid().ToString("N"));

    public ConfiguratorFileSafetyTests() => Directory.CreateDirectory(_directory);

    [Theory]
    [InlineData("[1,2]")]
    [InlineData("\"settings\"")]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("null")]
    public void ReadJsonObject_RejectsUnsupportedRootWithoutChangingFile(string json)
    {
        var path = Path.Combine(_directory, "config.json");
        File.WriteAllText(path, json);

        Assert.Throws<InvalidDataException>(() => Configurator.ReadJsonObject(path));

        Assert.Equal(json, File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("\"custom\"")]
    public void EnsureObject_RejectsUnsupportedContainerWithoutChangingTree(string value)
    {
        var root = JsonNode.Parse("{\"mcpServers\":" + value + ",\"theme\":\"dark\"}").AsObject();
        var before = root.ToJsonString();

        Assert.Throws<InvalidDataException>(() => Configurator.EnsureObject(root, "mcpServers"));

        Assert.Equal(before, root.ToJsonString());
    }

    [Fact]
    public void ZCode_RejectsUnsupportedContainerWithoutChangingTree()
    {
        var root = JsonNode.Parse("{\"mcp\":{\"servers\":[\"custom\"]},\"theme\":\"dark\"}").AsObject();
        var before = root.ToJsonString();

        Assert.Throws<InvalidDataException>(() => ZCodeConfig.SetServer(root, "server.exe"));

        Assert.Equal(before, root.ToJsonString());
    }

    [Fact]
    public void WriteTextAtomic_FailedCommitCleansOwnedTemporaryFile()
    {
        var destination = Path.Combine(_directory, "config.json");
        Directory.CreateDirectory(destination);
        var sibling = Path.Combine(_directory, "unrelated.tmp");
        File.WriteAllText(sibling, "keep");

        var error = Record.Exception(() => Configurator.WriteTextAtomic(destination, "replacement"));
        Assert.True(error is IOException or UnauthorizedAccessException);

        Assert.True(Directory.Exists(destination));
        Assert.Equal("keep", File.ReadAllText(sibling));
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Fact]
    public void SupportedObject_RoundTripPreservesOtherSettings()
    {
        var path = Path.Combine(_directory, "config.json");
        File.WriteAllText(path, "{\"theme\":\"dark\",\"mcpServers\":{\"other\":{\"command\":\"other.exe\"}}}");
        var root = Configurator.ReadJsonObject(path);
        Configurator.EnsureObject(Configurator.EnsureObject(root, "mcpServers"), "navishelper")["command"] = "server.exe";

        Configurator.WriteTextAtomic(path, root.ToJsonString());

        var saved = Configurator.ReadJsonObject(path);
        Assert.Equal("dark", (string)saved["theme"]);
        Assert.Equal("other.exe", (string)saved["mcpServers"]["other"]["command"]);
        Assert.Equal("server.exe", (string)saved["mcpServers"]["navishelper"]["command"]);
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Theory]
    [InlineData("cursor")]
    [InlineData("opencode")]
    [InlineData("zcode")]
    [InlineData("codex")]
    public void Configure_PreservesArgsAndEnvAcrossFileClients(string client)
    {
        const string oldExe = @"C:\Old\NavisHelper.McpServer.exe", newExe = @"C:\New\NavisHelper.McpServer.exe";
        var rootDir = Path.Combine(_directory, client); Directory.CreateDirectory(rootDir);
        var path = Path.Combine(rootDir, client == "codex" ? "config.toml" : "config.json");
        Configurator.IMcpClientAdapter adapter = client switch { "opencode" => new Configurator.OpenCodeJsonAdapter(path, rootDir),
            "zcode" => new Configurator.ZCodeCliJsonAdapter(client, client, path, rootDir), "codex" => new Configurator.CodexTomlAdapter(path, rootDir),
            _ => new Configurator.GenericMcpServersJsonAdapter(client, client, path, rootDir) };
        var entry = new JsonObject { ["command"] = oldExe, ["args"] = new JsonArray("--read-only"), ["env"] = new JsonObject { ["KEY"] = "VAL" } };
        File.WriteAllText(path,
            client switch { "codex" => $"[mcp_servers.navishelper]\ncommand = '{oldExe}'\nargs = ['--read-only']\n[mcp_servers.navishelper.env]\nKEY = 'VAL'\n",
            "opencode" => new JsonObject { ["mcp"] = new JsonObject { ["navishelper"] = new JsonObject { ["type"] = "local", ["command"] = new JsonArray(oldExe,
            "--read-only"), ["enabled"] = false, ["env"] = new JsonObject { ["KEY"] = "VAL" } } } }.ToJsonString(),
            "zcode" => new JsonObject { ["mcp"] = new JsonObject { ["servers"] = new JsonObject { ["navishelper"] = entry } } }.ToJsonString(),
            _ => new JsonObject { ["mcpServers"] = new JsonObject { ["navishelper"] = entry } }.ToJsonString() });
        Assert.Equal("configured", adapter.Configure(newExe, false, false).Status);
        Assert.Equal(client == "opencode" ? "disabled" : "configured", ClientConfigurationReader.Read(client, path).Status);
        if (client == "codex")
        {
            var t = CodexTomlConfig.ReadServer(File.ReadAllText(path))!;
            Assert.Equal((newExe, "--read-only", "VAL"), (t["command"], ((Tomlyn.Model.TomlArray)t["args"])[0], ((Tomlyn.Model.TomlTable)t["env"])["KEY"]));
            return;
        }
        var saved = Configurator.ReadJsonObject(path);
        var s = client == "opencode" ? saved["mcp"]!["navishelper"]! : client == "zcode" ? saved["mcp"]!["servers"]!["navishelper"]! :
            saved["mcpServers"]!["navishelper"]!;
        Assert.Equal((newExe, "--read-only", "VAL"), (client == "opencode" ? (string)s["command"]![0] : (string)s["command"],
            client == "opencode" ? (string)s["command"]![1] : (string)s["args"]![0], (string)s["env"]!["KEY"]));
        if (client == "opencode")
        {
            File.WriteAllText(path, "{\"mcp\":{\"navishelper\":{\"type\":\"remote\",\"url\":\"https://example.com\"}}}");
            Assert.Throws<InvalidDataException>(() => adapter.Configure(newExe, false, false));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClaudeCodeCliAdapter_PreservesArgsEnvAndRestoresOnAddFailure(bool supportsStdin)
    {
        var cfg = Path.Combine(_directory, ".claude.json");
        File.WriteAllText(cfg,
            "{\"mcpServers\":{\"navishelper\":{\"type\":\"stdio\",\"command\":\"C:\\\\Old.exe\",\"args\":[\"--read-only\"],\"env\":{\"KEY\":\"VAL%TEMP%\"}}}}");
        var adapter = new Configurator.ClaudeCodeCliAdapter(cfg, _ => "claude.cmd", (_, args, stdin) =>
        {
            if (args.Contains("--help")) return new(0, supportsStdin ? "or - to read it from stdin" : "Add an MCP server");
            var root = Configurator.ReadJsonObject(cfg);
            if (args.Contains("remove"))
            {
                root["mcpServers"]!.AsObject().Remove("navishelper");
                File.WriteAllText(cfg, root.ToJsonString());
                return new(0, "");
            }
            Assert.True(args.Contains("add-json") && args[^1] == "-");
            var entry = JsonNode.Parse(stdin!)!.AsObject();
            if ((string)entry["command"]! == @"C:\Fail.exe") return new(1, "boom");
            if ((string)entry["command"]! == @"C:\Throw.exe")
            {
                root["mcpServers"]!["navishelper"] = entry;
                File.WriteAllText(cfg, root.ToJsonString());
                throw new InvalidOperationException("crash");
            }
            root["mcpServers"]!["navishelper"] = entry; File.WriteAllText(cfg, root.ToJsonString()); return new(0, "");
        });
        foreach (var (target, status, cmd) in supportsStdin
            ? new[] { (@"C:\Fail.exe", "failed", @"C:\Old.exe"), (@"C:\Throw.exe", "failed", @"C:\Old.exe"), (@"C:\New.exe", "configured", @"C:\New.exe") }
            : new[] { (@"C:\New.exe", "configured", @"C:\New.exe") })
        {
            Assert.Equal(status, adapter.Configure(target, false, false).Status);
            var node = Configurator.ReadJsonObject(cfg)["mcpServers"]!["navishelper"]!;
            Assert.Equal((cmd, "--read-only", "VAL%TEMP%"), ((string)node["command"], (string)node["args"]![0], (string)node["env"]!["KEY"]));
        }
        var bin = Path.Combine(_directory, "npm"); Directory.CreateDirectory(bin);
        var noExt = Path.Combine(bin, "claude"); File.WriteAllText(noExt, "#!/bin/sh\n");
        var shim = Path.Combine(bin, "claude.cmd"); File.WriteAllText(shim, "@echo off\r\n");
        Assert.Equal(OperatingSystem.IsWindows() ? shim : noExt, Configurator.FindExecutable("claude", bin, ".EXE;.CMD;.BAT"),
            StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void ClaudeCodeCliAdapter_OldCliCreatesBackupNextToClaudeJsonAndReturnsBackupPath()
    {
        var cfg = Path.Combine(_directory, ".claude.json");
        var originalJson =
            "{\"theme\":\"dark\",\"mcpServers\":{\"navishelper\":{\"type\":\"stdio\",\"command\":\"C:\\\\Old.exe\",\"args\":[\"--read-only\"]}}}";
        File.WriteAllText(cfg, originalJson);

        var adapter = new Configurator.ClaudeCodeCliAdapter(
            cfg,
            _ => "claude.cmd",
            (_, args, _) => new(0, "Usage: claude mcp add-json <name> <json>"));

        var result = adapter.Configure(@"C:\New.exe", dryRun: false, createMissing: false);

        Assert.Equal("configured", result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.BackupPath));
        Assert.True(File.Exists(result.BackupPath));
        Assert.Contains(".claude.json.bak_navishelper_", Path.GetFileName(result.BackupPath!), StringComparison.Ordinal);
        Assert.Equal(originalJson, File.ReadAllText(result.BackupPath!));

        var updated = Configurator.ReadJsonObject(cfg)["mcpServers"]!["navishelper"]!;
        Assert.Equal(@"C:\New.exe", (string)updated["command"]!);
        Assert.Equal("--read-only", (string)updated["args"]![0]!);
    }

    [Theory]
    [InlineData("{not-valid-json")]
    [InlineData("{\"mcpServers\":[]}")]
    [InlineData("{\"mcpServers\":{\"navishelper\":{\"type\":\"http\",\"url\":\"https://example.com\"}}}")]
    public void ClaudeCodeCliAdapter_DryRunOnMalformedOrInvalidFileFailsWithoutThrowing(string content)
    {
        var cfg = Path.Combine(_directory, ".claude.json");
        File.WriteAllText(cfg, content);

        var adapter = new Configurator.ClaudeCodeCliAdapter(
            cfg,
            _ => "claude.cmd",
            (_, _, _) => throw new InvalidOperationException("CLI should not be invoked during dry-run"));

        var result = adapter.Configure(@"C:\New.exe", dryRun: true, createMissing: false);

        Assert.Equal("failed", result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Detail));
        Assert.Null(result.BackupPath);
        Assert.Equal(content, File.ReadAllText(cfg));
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Fact]
    public void ClaudeCodeCliAdapter_DryRunOnUnreadableFileFailsWithoutThrowing()
    {
        var cfg = Path.Combine(_directory, ".claude.json");
        File.WriteAllText(cfg, "{\"mcpServers\":{}}");
        using var lockStream = new FileStream(cfg, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var adapter = new Configurator.ClaudeCodeCliAdapter(
            cfg,
            _ => "claude.cmd",
            (_, _, _) => throw new InvalidOperationException("CLI should not be invoked during dry-run"));

        var result = adapter.Configure(@"C:\New.exe", dryRun: true, createMissing: false);

        Assert.Equal("failed", result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Detail));
        Assert.Null(result.BackupPath);
    }

    [Fact]
    public void BackupIfExists_PrunesOldBackupsBeyondRetentionCapWithoutTouchingManualOrOtherFiles()
    {
        var cfg = Path.Combine(_directory, ".claude.json");
        File.WriteAllText(cfg, "{\"version\":1}");
        var unrelated = Path.Combine(_directory, ".claude.json.extra.bak_navishelper_20200101_000000_000");
        File.WriteAllText(unrelated, "keep");
        var manual = Path.Combine(_directory, ".claude.json.bak_navishelper_before-migration");
        File.WriteAllText(manual, "keep-manual");
        var olderGenerated = Path.Combine(_directory, ".claude.json.bak_navishelper_20200101_000000_000");
        File.WriteAllText(olderGenerated, "stale");
        File.SetLastWriteTimeUtc(olderGenerated, DateTime.UtcNow.AddDays(5));

        string lastBackup = null;
        for (var i = 0; i < Configurator.FileAdapter.MaxRetainedBackupsPerFile + 2; i++)
        {
            File.WriteAllText(cfg, $"{{\"version\":{i}}}");
            File.SetLastWriteTimeUtc(cfg, DateTime.UtcNow.AddDays(-10 - i));
            lastBackup = Configurator.FileAdapter.BackupIfExists(cfg);
            Assert.NotNull(lastBackup);
        }

        var generatedBackups = Directory
            .GetFiles(_directory, ".claude.json.bak_navishelper_*")
            .Where(path => !string.Equals(path, manual, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.Equal(Configurator.FileAdapter.MaxRetainedBackupsPerFile, generatedBackups.Length);
        Assert.True(File.Exists(lastBackup));
        Assert.False(File.Exists(olderGenerated));
        Assert.True(File.Exists(manual));
        Assert.True(File.Exists(unrelated));
    }

    public void Dispose() => Directory.Delete(_directory, true);
}
