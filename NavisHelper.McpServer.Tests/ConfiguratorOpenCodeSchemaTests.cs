using System.Text.Json.Nodes;
using NavisHelper.McpConfigurator;
using Xunit;
using Configurator = NavisHelper.McpConfigurator.Program;

namespace NavisHelper.McpServer.Tests;

public sealed class ConfiguratorOpenCodeSchemaTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "nh-opencode-" + Guid.NewGuid().ToString("N"));
    public ConfiguratorOpenCodeSchemaTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, true);

    private static JsonObject Entry(string command) => new()
    {
        ["type"] = "local", ["command"] = new JsonArray(command)
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OwnedRemovalNeverUsesAShadowToAuthorizeDeletingForeignEntry(bool nativeOwned)
    {
        var root = Path.Combine(directory, "owned");
        var owned = Path.Combine(root, "NavisHelper.McpServer.exe");
        var foreign = Path.Combine(directory, "foreign", "NavisHelper.McpServer.exe");
        var legacy = Entry(nativeOwned ? foreign : owned);
        var native = Entry(nativeOwned ? owned : foreign);
        var path = Path.Combine(directory, "opencode.json");
        var document = new JsonObject
        {
            ["mcp"] = new JsonObject
            {
                ["navishelper"] = legacy,
                ["servers"] = new JsonObject { ["navishelper"] = native }
            }
        };
        var original = document.ToJsonString();
        File.WriteAllText(path, original);
        var adapter = new Configurator.OpenCodeJsonAdapter(path, directory);

        Assert.Equal("removed", adapter.Remove(false, root).Status);
        var saved = Configurator.ReadJsonObject(path)["mcp"]!;
        Assert.True(JsonNode.DeepEquals(nativeOwned ? legacy : null, saved["navishelper"]));
        Assert.True(JsonNode.DeepEquals(nativeOwned ? null : native, saved["servers"]!["navishelper"]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NativeNeighborAndLiteralServersEntryDoNotHideLegacyBinding(bool literalServer)
    {
        var path = Path.Combine(directory, "opencode.json");
        var command = Path.Combine(directory, "NavisHelper.McpServer.exe");
        var neighbor = literalServer ? Entry("other.exe") : new JsonObject { ["other"] = Entry("other.exe") };
        var document = new JsonObject
        {
            ["mcp"] = new JsonObject { ["servers"] = neighbor, ["navishelper"] = Entry("old.exe") }
        };
        File.WriteAllText(path, document.ToJsonString());
        var adapter = new Configurator.OpenCodeJsonAdapter(path, directory);

        Assert.Equal("configured", adapter.Configure(command, false, false).Status);
        Assert.Equal(new ClientBinding("configured", command), ClientConfigurationReader.Read("opencode", path));
        Assert.True(JsonNode.DeepEquals(neighbor, Configurator.ReadJsonObject(path)["mcp"]!["servers"]));
    }

    [Fact]
    public void InvalidNativeFlagDoesNotProduceFalseSuccessOrChangeTheFile()
    {
        var path = Path.Combine(directory, "opencode.json");
        var legacy = Path.Combine(directory, "legacy", "NavisHelper.McpServer.exe");
        var native = Entry("bad");
        native["disabled"] = "false";
        var root = new JsonObject
        {
            ["mcp"] = new JsonObject { ["navishelper"] = Entry(legacy), ["servers"] = new JsonObject { ["navishelper"] = native } }
        };
        var original = root.ToJsonString();
        File.WriteAllText(path, original);
        var adapter = new Configurator.OpenCodeJsonAdapter(path, directory);

        Assert.Equal(new ClientBinding("configured", legacy), ClientConfigurationReader.Read("opencode", path));
        Assert.Throws<InvalidDataException>(() => adapter.Configure("update", false, false));
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void TypelessLegacyServersEntryIsPreservedAsABinding()
    {
        var path = Path.Combine(directory, "opencode.json");
        var root = new JsonObject { ["mcp"] = new JsonObject
        {
            ["servers"] = new JsonObject { ["command"] = new JsonArray("other.exe"), ["enabled"] = false }
        } };
        File.WriteAllText(path, root.ToJsonString());
        var adapter = new Configurator.OpenCodeJsonAdapter(path, directory);

        Assert.Equal("configured", adapter.Configure("update", false, false).Status);
        var bindings = Configurator.ReadJsonObject(path)["mcp"]!;
        Assert.True(JsonNode.DeepEquals(root["mcp"]!["servers"], bindings["servers"]));
        Assert.Equal("update", (string?)bindings["navishelper"]!["command"]![0]);
    }

    [Fact]
    public void CommentedNativeConfigIsReadableButMutationsPreserveItsBytes()
    {
        var command = Path.Combine(directory, "NavisHelper.McpServer.exe");
        var path = Path.Combine(directory, "custom.jsonc");
        var native = Entry(command);
        native["disabled"] = true;
        var root = new JsonObject
        {
            ["mcp"] = new JsonObject { ["servers"] = new JsonObject { ["navishelper"] = native } }
        };
        File.WriteAllText(path, "// user comment\n" + root.ToJsonString());
        var original = File.ReadAllBytes(path);
        var adapter = new Configurator.OpenCodeJsonAdapter(path, directory);

        Assert.Equal("disabled", ClientConfigurationReader.Read("opencode", path).Status);
        Assert.Throws<InvalidDataException>(() => adapter.Configure(command, false, false));
        Assert.Throws<InvalidDataException>(() => adapter.Remove(false));
        Assert.Equal(original, File.ReadAllBytes(path));
    }
}
