using NavisHelper.McpConfigurator;
using Xunit;
using Configurator = NavisHelper.McpConfigurator.Program;

namespace NavisHelper.McpServer.Tests;

public sealed class ConfiguratorFieldPreservationTests : IDisposable
{
    private const string ServerPath = @"C:\New\NavisHelper.McpServer.exe";
    private readonly string directory = Path.Combine(Path.GetTempPath(), "nh-fields-" + Guid.NewGuid().ToString("N"));

    public ConfiguratorFieldPreservationTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, true);

    [Theory]
    [InlineData("\n", false)]
    [InlineData("\r\n", true)]
    public void DeepSeek_PreservesEveryOtherLineAndAddsOnlyMissingTransport(string newline, bool hasTransport)
    {
        var transport = hasTransport ? "        transport: stdio # keep\n" : "";
        var patch = ("# header\n- id: mcp\n  config:\n    servers:\n      navishelper: # keep\n" + transport +
            "        args:\n          - --read-only\n        # keep fields\n        enabled: false # keep\n" +
            "        command: old.exe\n        env:\n          KEY: 'value'\n" +
            "      other:\n        command: other.exe\n# footer").Replace("\n", newline);
        var expected = patch.Replace("        command: old.exe", "        command: '" + ServerPath + "'");
        if (!hasTransport)
            expected = expected.Replace("      navishelper: # keep" + newline,
                "      navishelper: # keep" + newline + "        transport: stdio" + newline);

        var result = DeepSeekPatchConfig.SetServer(patch, ServerPath, out var changed);

        Assert.True(changed);
        Assert.Equal(expected, result);
        Assert.Equal(result, DeepSeekPatchConfig.SetServer(result, ServerPath, out var again));
        Assert.False(again);
        var path = Path.Combine(directory, "cordis.patch.yml");
        File.WriteAllText(path, result);
        Assert.Equal("disabled", ClientConfigurationReader.Read("deepseek", path).Status);
    }

    [Theory]
    [InlineData("        enabled: true", "configured")]
    [InlineData("        enabled: invalid", "malformed_config")]
    public void DeepSeek_AddsMissingCommandAndTransportAndReadsEnabled(string field, string status)
    {
        var patch = "- id: mcp\n  config:\n    servers:\n      navishelper:\n" + field;
        var result = DeepSeekPatchConfig.SetServer(patch, ServerPath, out _);
        Assert.Contains(field, result, StringComparison.Ordinal);
        Assert.Equal(ServerPath, DeepSeekPatchConfig.ReadCommand(result));
        Assert.Equal(result, DeepSeekPatchConfig.SetServer(result, ServerPath, out var changed));
        Assert.False(changed);
        var path = Path.Combine(directory, "cordis.patch.yml");
        File.WriteAllText(path, result);
        Assert.Equal(status, ClientConfigurationReader.Read("deepseek", path).Status);
    }

    [Theory]
    [InlineData("        transport: sse\n")]
    [InlineData("        transport: 'http' # keep\n")]
    [InlineData("        url:\n")]
    [InlineData("        transport: stdio\n        httpUrl: https://example.com/mcp\n")]
    public void DeepSeek_RefusesRemoteEntriesWithOrWithoutCommand(string remote)
    {
        var patch = "- id: mcp\n  config:\n    servers:\n      navishelper:\n" + remote;
        Assert.Throws<InvalidDataException>(() => DeepSeekPatchConfig.SetServer(patch, ServerPath, out _));
        patch += "        command: '" + ServerPath + "'\n";
        Assert.Throws<InvalidDataException>(() => DeepSeekPatchConfig.SetServer(patch, ServerPath, out _));
        var path = Path.Combine(directory, "remote.yml");
        File.WriteAllText(path, patch);
        var binding = ClientConfigurationReader.Read("deepseek", path);
        Assert.Equal("unsupported_command", binding.Status);
        Assert.Null(binding.ServerPath);
    }

    [Theory]
    [InlineData("'true'")]
    [InlineData("'false' # keep")]
    [InlineData("\"true\" # keep")]
    [InlineData("\"false\"")]
    public void DeepSeek_RejectsQuotedEnabledFlags(string flag)
    {
        var patch = "- id: mcp\n  config:\n    servers:\n      navishelper:\n        command: '" + ServerPath +
            "'\n        enabled: " + flag + "\n";
        Assert.Throws<InvalidDataException>(() => DeepSeekPatchConfig.ReadEnabled(patch));
        var path = Path.Combine(directory, "quoted.yml");
        File.WriteAllText(path, patch);
        Assert.Equal("malformed_config", ClientConfigurationReader.Read("deepseek", path).Status);
    }

    [Theory]
    [InlineData("# header\n  config:\n- id: mcp\n")]
    [InlineData("- id: other\n  - id: mcp\n")]
    [InlineData("- id: mcp\n- 'id': other\n")]
    [InlineData("- id: mcp\n- {id: other}\n")]
    [InlineData("- name: other\n  \"id\": mcp\n")]
    public void DeepSeek_RejectsAmbiguousRootsBeforeAnyEdit(string patch)
    {
        Assert.Throws<InvalidDataException>(() => DeepSeekPatchConfig.SetServer(patch, ServerPath, out _));
        Assert.Throws<InvalidDataException>(() => DeepSeekPatchConfig.RemoveServer(patch, out _));
    }

    [Theory]
    [InlineData("qwen", "// keep\n")]
    [InlineData("cursor", "/* keep */")]
    [InlineData("opencode", "/* keep */")]
    [InlineData("zcode", "// keep\n")]
    public void JsonAdapters_RefuseCommentsButDoctorReadsThem(string client, string comment)
    {
        var path = Path.Combine(directory, "config.json");
        Configurator.IMcpClientAdapter adapter = client switch
        {
            "opencode" => new Configurator.OpenCodeJsonAdapter(path, directory),
            "zcode" => new Configurator.ZCodeCliJsonAdapter(client, client, path, directory),
            _ => new Configurator.GenericMcpServersJsonAdapter(client, client, path, directory)
        };
        adapter.Configure(ServerPath, false, false);
        var text = File.ReadAllText(path).TrimEnd() + comment;
        File.WriteAllText(path, text);
        var bytes = File.ReadAllBytes(path);

        Assert.Equal("configured", ClientConfigurationReader.Read(client, path).Status);
        var configure = Assert.Throws<InvalidDataException>(() => adapter.Configure(ServerPath, false, false));
        Assert.Contains("contains comments; edit it by hand", configure.Message, StringComparison.Ordinal);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        var remove = Assert.Throws<InvalidDataException>(() => adapter.Remove(false));
        Assert.Contains("contains comments; edit it by hand", remove.Message, StringComparison.Ordinal);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void JsonAdapters_AllowTrailingCommasAndCommentMarkersInsideStrings()
    {
        var path = Path.Combine(directory, "settings.json");
        File.WriteAllText(path, "{\"theme\":\"https://example.com/*theme*/\",\"mcpServers\":{},}");
        var adapter = new Configurator.GenericMcpServersJsonAdapter("qwen", "Qwen", path, directory);
        adapter.Configure(ServerPath, false, false);
        var configured = File.ReadAllText(path);
        File.WriteAllText(path, configured.TrimEnd()[..^1] + ",}");
        Assert.Equal("configured", ClientConfigurationReader.Read("qwen", path).Status);
        Assert.Equal("removed", adapter.Remove(false).Status);
        Assert.Equal("https://example.com/*theme*/", (string)Configurator.ReadJsonObject(path)["theme"]!);
    }
}
