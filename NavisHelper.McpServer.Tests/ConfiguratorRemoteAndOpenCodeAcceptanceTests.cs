using System;
using System.IO;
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
