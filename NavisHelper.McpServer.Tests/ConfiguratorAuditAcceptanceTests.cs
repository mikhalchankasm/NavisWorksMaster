using System;
using System.IO;
using NavisHelper.McpConfigurator;
using Xunit;
using Configurator = NavisHelper.McpConfigurator.Program;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #804 (post-2.30 audit F03, F21, F13, F12).
public sealed class ConfiguratorAuditAcceptanceTests : IDisposable
{
    private const string ServerPath = @"C:\Users\Me\AppData\Local\NavisHelper\McpServer\NavisHelper.McpServer.exe";
    private readonly string directory = Path.Combine(Path.GetTempPath(), "nh-config-audit-" + Guid.NewGuid().ToString("N"));

    public ConfiguratorAuditAcceptanceTests() => Directory.CreateDirectory(directory);

    public void Dispose() => Directory.Delete(directory, true);

    // F03: layouts the line editor would rewrite into invalid YAML or a duplicate mcp item are refused.
    [Theory]
    [InlineData("  - id: other\n    config:\n      a: 1\n")]
    [InlineData("  - id: mcp\n    config:\n      servers:\n        navishelper:\n          command: x.exe\n")]
    [InlineData("- \"id\": mcp\n  config:\n    servers:\n      github:\n        command: npx\n")]
    [InlineData("- {id: mcp, config: {servers: {}}}\n")]
    [InlineData("key: value\n- id: mcp\n")]
    public void DeepSeek_RefusesRootLayoutsItCannotEditSafely(string patch)
    {
        Assert.Throws<InvalidDataException>(() => DeepSeekPatchConfig.SetServer(patch, ServerPath, out _));
    }

    // F21: updating the command keeps the user's args and enabled flag.
    [Fact]
    public void DeepSeek_UpdatesOnlyTheCommandAndKeepsArgsAndEnabled()
    {
        var patch = "- id: mcp\n  config:\n    servers:\n      navishelper:\n        transport: stdio\n" +
            "        command: 'C:\\Old\\NavisHelper.McpServer.exe'\n        args: [--read-only]\n        enabled: false\n";

        var text = DeepSeekPatchConfig.SetServer(patch, ServerPath, out var changed);

        Assert.True(changed);
        Assert.Equal(ServerPath, DeepSeekPatchConfig.ReadCommand(text));
        Assert.Contains("        args: [--read-only]\n", text, StringComparison.Ordinal);
        Assert.Contains("        enabled: false\n", text, StringComparison.Ordinal);
        Assert.Equal(text, DeepSeekPatchConfig.SetServer(text, ServerPath, out var again));
        Assert.False(again);
    }

    // Pass-1 review: a block-scalar command is refused rather than half-rewritten.
    [Fact]
    public void DeepSeek_RefusesABlockScalarCommand()
    {
        var patch = "- id: mcp\n  config:\n    servers:\n      navishelper:\n        transport: stdio\n        command: >-\n          C:\\Old\\NavisHelper.McpServer.exe\n";

        Assert.Throws<InvalidDataException>(() => DeepSeekPatchConfig.SetServer(patch, ServerPath, out _));
    }

    // Pass-1 review: an existing remote entry (non-stdio transport or url) is refused, and doctor does not call it configured.
    [Theory]
    [InlineData("        transport: sse\n        url: http://localhost:9000/sse\n")]
    [InlineData("        url: http://localhost:9000/sse\n")]
    public void DeepSeek_RefusesAndDoesNotReportARemoteEntry(string remote)
    {
        var patch = "- id: mcp\n  config:\n    servers:\n      navishelper:\n" + remote + "        command: '" + ServerPath + "'\n";
        var path = Path.Combine(directory, "remote.yml");
        File.WriteAllText(path, patch);

        Assert.Throws<InvalidDataException>(() => DeepSeekPatchConfig.SetServer(patch, @"C:\New\NavisHelper.McpServer.exe", out _));
        Assert.NotEqual("configured", ClientConfigurationReader.Read("deepseek", path).Status);
    }

    // Pass-1 review: a quoted 'false' is a string, not the Boolean flag.
    [Fact]
    public void DeepSeek_DoctorTreatsAQuotedFlagAsMalformed()
    {
        var path = Path.Combine(directory, "quoted.yml");
        File.WriteAllText(path, "- id: mcp\n  config:\n    servers:\n      navishelper:\n        transport: stdio\n" +
            "        command: '" + ServerPath + "'\n        enabled: 'false'\n");

        Assert.Equal("malformed_config", ClientConfigurationReader.Read("deepseek", path).Status);
    }

    [Fact]
    public void DeepSeek_DoctorDoesNotCallADisabledEntryConfigured()
    {
        var path = Path.Combine(directory, "cordis.patch.yml");
        File.WriteAllText(path, "- id: mcp\n  config:\n    servers:\n      navishelper:\n        transport: stdio\n" +
            "        command: '" + ServerPath + "'\n        enabled: false\n");

        Assert.NotEqual("configured", ClientConfigurationReader.Read("deepseek", path).Status);
    }

    // F13: Qwen settings may carry comments; doctor reads them, configure and remove refuse instead of dropping them.
    [Fact]
    public void Qwen_CommentedSettingsAreReadAndNeverRewritten()
    {
        var root = Path.Combine(directory, ".qwen");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "settings.json");
        var text = "{\n  // my theme\n  \"theme\": \"dark\",\n  \"mcpServers\": {\n    \"navishelper\": { \"command\": \"" +
            ServerPath.Replace("\\", "\\\\") + "\" }\n  }\n}\n";
        File.WriteAllText(path, text);
        var adapter = new Configurator.GenericMcpServersJsonAdapter("qwen", "Qwen Code", path, root);

        Assert.Equal("configured", ClientConfigurationReader.Read("qwen", path).Status);
        Assert.Throws<InvalidDataException>(() => adapter.Configure(@"C:\New\NavisHelper.McpServer.exe", false, false));
        Assert.Throws<InvalidDataException>(() => adapter.Remove(false));
        Assert.Equal(text, File.ReadAllText(path));
    }

    // F12: an httpUrl registration is remote; it is neither overwritten as local nor reported as configured.
    [Fact]
    public void Qwen_HttpUrlIsTreatedAsARemoteTransport()
    {
        var root = Path.Combine(directory, ".qwen-http");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "settings.json");
        File.WriteAllText(path, "{\"mcpServers\":{\"navishelper\":{\"httpUrl\":\"http://localhost:9000/mcp\"}}}");
        var adapter = new Configurator.GenericMcpServersJsonAdapter("qwen", "Qwen Code", path, root);

        Assert.Throws<InvalidDataException>(() => adapter.Configure(ServerPath, false, false));
        Assert.NotEqual("configured", ClientConfigurationReader.Read("qwen", path).Status);
    }
}
