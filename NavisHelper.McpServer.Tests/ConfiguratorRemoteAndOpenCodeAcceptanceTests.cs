using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using NavisHelper.McpConfigurator;
using Xunit;
using Configurator = NavisHelper.McpConfigurator.Program;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #827 part A (post-2.31 audit Z07-05, Z07-04, Z07-01).
public sealed class ConfiguratorRemoteAndOpenCodeAcceptanceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "nh-i827-" + Guid.NewGuid().ToString("N"));
    private readonly string _profile;
    private readonly string _appData;

    public ConfiguratorRemoteAndOpenCodeAcceptanceTests()
    {
        _profile = Path.Combine(_root, "profile");
        _appData = Path.Combine(_root, "appdata");
        Directory.CreateDirectory(_profile);
        Directory.CreateDirectory(_appData);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string Touch(params string[] parts)
    {
        var path = Path.Combine(parts);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{}");
        return path;
    }

    // Z07-05: OpenCode reads ~/.config/opencode/opencode.json(c); OPENCODE_CONFIG overrides it.
    [Fact]
    public void OpenCode_UsesTheStandardUserConfig()
    {
        var standard = Touch(_profile, ".config", "opencode", "opencode.json");

        Assert.Equal(standard, Configurator.ResolveOpenCodeConfigPath(_profile, _appData, null), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void OpenCode_UsesAJsoncConfig()
    {
        var jsonc = Touch(_profile, ".config", "opencode", "opencode.jsonc");

        Assert.Equal(jsonc, Configurator.ResolveOpenCodeConfigPath(_profile, _appData, null), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void OpenCode_EnvironmentOverrideWins()
    {
        Touch(_profile, ".config", "opencode", "opencode.json");
        var custom = Path.Combine(_root, "custom", "oc.json");

        Assert.Equal(custom, Configurator.ResolveOpenCodeConfigPath(_profile, _appData, custom), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void OpenCode_KeepsAnExistingLegacyConfig()
    {
        var legacy = Touch(_appData, "OpenCode", "opencode.json");

        Assert.Equal(legacy, Configurator.ResolveOpenCodeConfigPath(_profile, _appData, null), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void OpenCode_NewConfigGoesToTheStandardPath()
    {
        var expected = Path.Combine(_profile, ".config", "opencode", "opencode.json");

        Assert.Equal(expected, Configurator.ResolveOpenCodeConfigPath(_profile, _appData, null), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void OpenCode_ABlankOverrideIsIgnored()
    {
        var expected = Path.Combine(_profile, ".config", "opencode", "opencode.json");

        Assert.Equal(expected, Configurator.ResolveOpenCodeConfigPath(_profile, _appData, " "), StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OpenCode_ConfigureDoctorAndRemovalAgreeOnTheExistingSchema(bool nativeV2)
    {
        var path = nativeV2 ? Touch(_root, "custom", "opencode.jsonc") : Touch(_profile, ".config", "opencode", "opencode.json");
        var installed = Path.Combine(_root, "installed");
        var currentCommand = Path.Combine(installed, "McpServer", "NavisHelper.McpServer.exe");
        var previousCommand = Path.Combine(installed, "previous", "NavisHelper.McpServer.exe");
        var other = new JsonObject { ["type"] = "local", ["command"] = new JsonArray("other.exe") };
        var flag = nativeV2 ? "disabled" : "enabled";
        var entries = new JsonObject
        {
            [nativeV2 ? "type" : "other"] = other,
            ["navishelper"] = new JsonObject
            {
                ["type"] = "local",
                ["command"] = new JsonArray(previousCommand, "--keep"),
                [flag] = !nativeV2,
            },
        };
        var mcp = nativeV2 ? new JsonObject { ["servers"] = entries } : entries;
        var original = new JsonObject { ["mcp"] = mcp }.ToJsonString();
        File.WriteAllText(path, original);

        var target = Configurator.ResolveOpenCodeConfigPath(_profile, _appData, nativeV2 ? path : null);
        Assert.Equal(path, target, StringComparer.OrdinalIgnoreCase);
        var adapter = new Configurator.OpenCodeJsonAdapter(target, Path.GetDirectoryName(target)!);
        var changed = adapter.Configure(currentCommand, dryRun: false, createMissing: false);

        Assert.Equal("configured", changed.Status);
        Assert.Equal(original, File.ReadAllText(Assert.IsType<string>(changed.BackupPath)));
        var outputMcp = JsonNode.Parse(File.ReadAllText(path))!["mcp"]!.AsObject();
        var outputEntries = nativeV2 ? outputMcp["servers"]!.AsObject() : outputMcp;
        if (nativeV2)
            Assert.Null(outputMcp["navishelper"]);
        var changedEntry = outputEntries["navishelper"]!.AsObject();
        Assert.Equal(currentCommand, (string?)changedEntry["command"]![0]);
        Assert.Equal("--keep", (string?)changedEntry["command"]![1]);
        Assert.Equal(!nativeV2, (bool?)changedEntry[flag]);
        Assert.False(changedEntry.ContainsKey(nativeV2 ? "enabled" : "disabled"));
        Assert.True(JsonNode.DeepEquals(other, outputEntries[nativeV2 ? "type" : "other"]));
        Assert.Equal(new ClientBinding("configured", currentCommand), ClientConfigurationReader.Read("opencode", path));

        Assert.Equal("removed", adapter.Remove(dryRun: false, ownedByRoot: installed).Status);
        var finalMcp = JsonNode.Parse(File.ReadAllText(path))!["mcp"]!;
        var finalEntries = nativeV2 ? finalMcp["servers"]! : finalMcp;
        Assert.Null(finalEntries["navishelper"]);
        Assert.True(JsonNode.DeepEquals(other, finalEntries[nativeV2 ? "type" : "other"]));
        Assert.Equal("not_configured", ClientConfigurationReader.Read("opencode", path).Status);
    }

    [Fact]
    public void OpenCode_DoctorPrefersDisabledNativeEntryToEnabledLegacyDuplicate()
    {
        var path = Touch(_root, "opencode.json");
        var command = Path.Combine(_root, "NavisHelper.McpServer.exe");
        var legacy = new JsonObject { ["type"] = "local", ["command"] = new JsonArray(command), ["enabled"] = true };
        var native = new JsonObject { ["type"] = "local", ["command"] = new JsonArray(command), ["disabled"] = true };
        var mcp = new JsonObject { ["navishelper"] = legacy, ["servers"] = new JsonObject { ["navishelper"] = native } };
        File.WriteAllText(path, new JsonObject { ["mcp"] = mcp }.ToJsonString());

        Assert.Equal("disabled", ClientConfigurationReader.Read("opencode", path).Status);
        native["disabled"] = false;
        native["enabled"] = false;
        File.WriteAllText(path, mcp.Parent!.ToJsonString());
        Assert.Equal(new ClientBinding("configured", command), ClientConfigurationReader.Read("opencode", path));

        native["command"] = new JsonArray();
        File.WriteAllText(path, mcp.Parent!.ToJsonString());
        Assert.Equal("unsupported_command", ClientConfigurationReader.Read("opencode", path).Status);

        native["type"] = "remote";
        native["url"] = "";
        File.WriteAllText(path, mcp.Parent!.ToJsonString());
        Assert.Equal("unsupported_command", ClientConfigurationReader.Read("opencode", path).Status);

        mcp["servers"]!["navishelper"] = null;
        legacy["disabled"] = true;
        File.WriteAllText(path, mcp.Parent!.ToJsonString());
        Assert.Equal(new ClientBinding("configured", command), ClientConfigurationReader.Read("opencode", path));
    }

    [Fact]
    public void Setup_NamedCodexLeavesDesktopUntouchedAndExplicitDesktopSetupCleansUp()
    {
        var desktop = Touch(_appData, "Claude", "claude_desktop_config.json");
        var extension = Path.Combine(_appData, "Claude", "Claude Extensions", "local.mcpb.navishelper", "server", "NavisHelper.McpServer.exe");
        var server = Touch(_root, "server", "NavisHelper.McpServer.exe");
        Touch(extension);
        const string original = "{\"theme\":\"dark\",\"mcpServers\":{\"navishelper\":{\"command\":\"old.exe\"},\"other\":{\"command\":\"keep.exe\"}}}";
        File.WriteAllText(desktop, original);
        var originalBytes = File.ReadAllBytes(desktop);

        var codexRoot = Directory.CreateDirectory(Path.Combine(_profile, ".codex")).FullName;
        var codex = Path.Combine(codexRoot, "config.toml");
        var adapters = new Configurator.IMcpClientAdapter[]
        {
            new Configurator.CodexTomlAdapter(codex, codexRoot),
            new Configurator.GenericMcpServersJsonAdapter("claude-desktop", "Claude Desktop", desktop, Path.GetDirectoryName(desktop)!),
        };
        Assert.True(ConfigureClients(adapters, "codex", server));
        Assert.Equal(originalBytes, File.ReadAllBytes(desktop));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(desktop)!, "*.bak_navishelper_*"));
        Assert.Equal(new ClientBinding("configured", server), ClientConfigurationReader.Read("codex", codex));

        Assert.True(ConfigureClients(adapters, "claude-desktop", server));
        var document = JsonNode.Parse(File.ReadAllText(desktop))!;
        Assert.Equal("dark", (string?)document["theme"]);
        Assert.Equal("keep.exe", (string?)document["mcpServers"]!["other"]!["command"]);
        Assert.Null(document["mcpServers"]!["navishelper"]);
        var backup = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(desktop)!, "*.bak_navishelper_*"));
        Assert.Equal(originalBytes, File.ReadAllBytes(backup));
    }

    private bool ConfigureClients(IReadOnlyList<Configurator.IMcpClientAdapter> adapters, string clients, string server, bool createMissing = false)
    {
        // The CLI configure path accepts explicit file adapters here, so the fixture
        // cannot discover a native CLI or read a live profile.
        var method = typeof(Configurator).GetMethod("ConfigureClients", BindingFlags.Static | BindingFlags.NonPublic,
            null, new[] { typeof(IReadOnlyList<Configurator.IMcpClientAdapter>), typeof(string), typeof(string), typeof(string),
                typeof(bool), typeof(bool) }, null);
        Assert.NotNull(method);
        return Assert.IsType<bool>(method!.Invoke(null, new object[] { adapters, clients, _appData, server, false, createMissing }));
    }

    [Fact]
    public void Setup_BulkDoesNotCreateAMissingConfigInAnExistingClientDirectoryWithoutOptIn()
    {
        var directory = Directory.CreateDirectory(Path.Combine(_profile, ".codex")).FullName;
        var config = Path.Combine(directory, "config.toml");
        var server = Path.Combine(_root, "NavisHelper.McpServer.exe");
        var adapters = new Configurator.IMcpClientAdapter[] { new Configurator.CodexTomlAdapter(config, directory) };

        Assert.True(ConfigureClients(adapters, "all", server));
        Assert.False(File.Exists(config));
        Assert.True(ConfigureClients(adapters, "all", server, createMissing: true));
        Assert.True(File.Exists(config));
    }

    [Fact]
    public void Setup_BulkSkipsClaudeCodeWithoutAConfigBeforeLookingUpTheCli()
    {
        var cli = new Configurator.ClaudeCodeCliAdapter(Path.Combine(_profile, ".claude.json"),
            _ => throw new InvalidOperationException("Bulk setup must skip CLI discovery for absent configs."));
        Assert.True(ConfigureClients(new[] { cli }, "all", Path.Combine(_root, "NavisHelper.McpServer.exe")));
    }

    [Theory]
    [InlineData("serverUrl")]
    [InlineData("type")]
    public void ExplicitNullTransportFields_AreNotTreatedAsLocal(string field)
    {
        var server = (JsonObject)JsonNode.Parse("{\"command\":\"x.exe\",\"" + field + "\":null}")!;

        Assert.Throws<InvalidDataException>(() => Configurator.EnsureLocalTransport(server, "stdio"));
    }

    // Z07-04: Antigravity's remote fields are serverUrl (and sseUrl elsewhere); configure must refuse them.
    [Theory]
    [InlineData("serverUrl")]
    [InlineData("sseUrl")]
    [InlineData("url")]
    [InlineData("httpUrl")]
    public void RemoteFields_AreNeverRewrittenAsLocal(string field)
    {
        var server = new JsonObject { ["command"] = "x.exe", [field] = "https://example.invalid/mcp" };

        Assert.Throws<InvalidDataException>(() => Configurator.EnsureLocalTransport(server, "stdio"));
    }

    [Theory]
    [InlineData("antigravity", "serverUrl")]
    [InlineData("qwen", "sseUrl")]
    public void Doctor_DoesNotReportARemoteEntryAsConfigured(string client, string field)
    {
        var path = Path.Combine(_root, client + ".json");
        File.WriteAllText(path, "{\"mcpServers\":{\"navishelper\":{\"command\":\"C:\\\\NH\\\\McpServer\\\\NavisHelper.McpServer.exe\",\"" +
            field + "\":\"https://example.invalid/mcp\"}}}");

        Assert.Equal("unsupported_command", ClientConfigurationReader.Read(client, path).Status);
    }

    // Z07-01: uninstall owns only a purely local entry under its root.
    [Theory]
    [InlineData("qwen", "httpUrl")]
    [InlineData("qwen", "url")]
    [InlineData("antigravity", "serverUrl")]
    public void Removal_DoesNotOwnAnEntryWithARemoteTransport(string client, string field)
    {
        const string root = @"C:\NH";
        var document = JsonNode.Parse("{\"mcpServers\":{\"navishelper\":{\"command\":\"C:\\\\NH\\\\McpServer\\\\NavisHelper.McpServer.exe\",\"" +
            field + "\":\"https://example.invalid/mcp\"}}}")!.AsObject();
        var local = JsonNode.Parse("{\"mcpServers\":{\"navishelper\":{\"command\":\"C:\\\\NH\\\\McpServer\\\\NavisHelper.McpServer.exe\"}}}")!.AsObject();

        Assert.True(RemovalOwnership.IsOwnedDocument(client, local, root));
        Assert.False(RemovalOwnership.IsOwnedDocument(client, document, root));
    }
}
