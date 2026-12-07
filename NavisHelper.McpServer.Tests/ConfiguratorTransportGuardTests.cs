using System.Text.Json.Nodes;
using NavisHelper.McpConfigurator;
using Xunit;
using Configurator = NavisHelper.McpConfigurator.Program;

namespace NavisHelper.McpServer.Tests;

public sealed class ConfiguratorTransportGuardTests : IDisposable
{
    private const string Server = @"C:\NH\McpServer\NavisHelper.McpServer.exe";
    private readonly string directory = Path.Combine(Path.GetTempPath(), "nh-transport-" + Guid.NewGuid().ToString("N"));

    public ConfiguratorTransportGuardTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, true);

    [Theory]
    [InlineData("claude-desktop")]
    [InlineData("cursor")]
    [InlineData("kimi")]
    [InlineData("opencode")]
    [InlineData("zcode")]
    [InlineData("antigravity")]
    [InlineData("qwen")]
    [InlineData("codex")]
    [InlineData("deepseek")]
    public void ReaderAndOwnershipAgreeOnRemoteFieldsAndTransport(string client)
    {
        var localType = client == "opencode" ? "local" : "stdio";
        var path = Path.Combine(directory, "config");
        foreach (var (field, value) in new[]
        {
            ("url", "https://example.invalid/mcp"), ("httpUrl", "https://example.invalid/mcp"),
            ("serverUrl", "https://example.invalid/mcp"), ("sseUrl", "https://example.invalid/mcp"), ("type", "sse"),
            ("type", localType), ("type", localType.ToUpperInvariant())
        })
        {
            var local = field == "type" && value.Equals(localType, StringComparison.OrdinalIgnoreCase);
            var text = Document(client, field, value);
            File.WriteAllText(path, text);
            var bytes = File.ReadAllBytes(path);

            Assert.Equal(local ? "configured" : "unsupported_command", ClientConfigurationReader.Read(client, path).Status);
            Assert.Equal(local, RemovalOwnership.IsOwnedDocument(client, RemovalOwnership.ReadDocument(client, path), @"C:\NH"));
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
    }

    [Theory]
    [InlineData("{\"type\":false}")]
    [InlineData("{\"type\":{}}")]
    [InlineData("{\"type\":[]}")]
    [InlineData("{\"serverUrl\":{}}")]
    public void InvalidTransportValuesCannotEstablishALocalBinding(string json)
    {
        var server = JsonNode.Parse(json)!.AsObject();
        server["command"] = Server;
        var document = new JsonObject { ["mcpServers"] = new JsonObject { ["navishelper"] = server } };
        var path = Path.Combine(directory, "config.json");
        File.WriteAllText(path, document.ToJsonString());

        Assert.Throws<InvalidDataException>(() => Configurator.EnsureLocalTransport(server, "stdio"));
        Assert.Equal("unsupported_command", ClientConfigurationReader.Read("qwen", path).Status);
        Assert.False(RemovalOwnership.IsOwnedDocument("qwen", document, @"C:\NH"));
    }

    [Fact]
    public void OpenCode_PrefersStandardJsonThenJsoncThenLegacy()
    {
        var standard = Path.Combine(directory, ".config", "opencode", "opencode.json");
        var jsonc = Path.ChangeExtension(standard, ".jsonc");
        var legacy = Path.Combine(directory, "OpenCode", "opencode.json");
        Directory.CreateDirectory(Path.GetDirectoryName(standard)!);
        Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
        File.WriteAllText(legacy, "{}");
        File.WriteAllText(jsonc, "{}");
        Assert.Equal(jsonc, Configurator.ResolveOpenCodeConfigPath(directory, directory, ""));
        File.WriteAllText(standard, "{}");
        Assert.Equal(standard, Configurator.ResolveOpenCodeConfigPath(directory, directory, null));
    }

    [Fact]
    public void OpenCode_ResolvedJsoncCommentsAreReadableAndNeverRewritten()
    {
        var jsonc = Path.Combine(directory, ".config", "opencode", "opencode.jsonc");
        Directory.CreateDirectory(Path.GetDirectoryName(jsonc)!);
        File.WriteAllText(jsonc, "// keep comment\n" + Document("opencode", "type", "local"));
        var path = Configurator.ResolveOpenCodeConfigPath(directory, directory, null);
        var adapter = new Configurator.OpenCodeJsonAdapter(path, Path.GetDirectoryName(path)!);
        var bytes = File.ReadAllBytes(path);

        Assert.Equal("configured", ClientConfigurationReader.Read("opencode", path).Status);
        Assert.Throws<InvalidDataException>(() => adapter.Configure(Server, false, false));
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Throws<InvalidDataException>(() => adapter.Remove(false));
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    private static string Document(string client, string field, string value)
    {
        if (client == "codex")
            return "[mcp_servers.navishelper]\ncommand = '" + Server + "'\n" + field + " = '" + value + "'\n";
        if (client == "deepseek")
            return "- id: mcp\n  config:\n    servers:\n      navishelper:\n        command: '" + Server +
                "'\n        " + (field == "type" ? "transport" : field) + ": '" + value + "'\n";
        var server = new JsonObject
        {
            ["command"] = client == "opencode" ? new JsonArray(Server) : JsonValue.Create(Server), [field] = value
        };
        return (client switch
        {
            "opencode" => new JsonObject { ["mcp"] = new JsonObject { ["navishelper"] = server } },
            "zcode" => new JsonObject { ["mcp"] = new JsonObject { ["servers"] = new JsonObject { ["navishelper"] = server } } },
            _ => new JsonObject { ["mcpServers"] = new JsonObject { ["navishelper"] = server } }
        }).ToJsonString();
    }
}
