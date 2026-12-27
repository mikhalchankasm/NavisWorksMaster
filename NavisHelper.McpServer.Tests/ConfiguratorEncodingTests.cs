using System;
using System.IO;
using System.Text;
using NavisHelper.McpConfigurator;
using Xunit;
using Configurator = NavisHelper.McpConfigurator.Program;

namespace NavisHelper.McpServer.Tests;

// #1193: a Windows-1251 config came back with U+FFFD in place of its letters; CODEX_HOME was ignored.
public sealed class ConfiguratorEncodingTests : IDisposable
{
    private const string Json = "{\"path\":\"C:/Проект\"}";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "nh-i1193-" + Guid.NewGuid().ToString("N"));
    private readonly string _file;

    public ConfiguratorEncodingTests()
    {
        Directory.CreateDirectory(_root);
        _file = Path.Combine(_root, "config");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Theory]
    [InlineData("cursor")]
    [InlineData("deepseek")]
    [InlineData("codex")]
    public void AFileThatIsNotUtf8IsRefusedAndKept(string client)
    {
        // "Проект" in Windows-1251; the code page itself is not registered in the test host.
        byte[] bytes = [.. Encoding.ASCII.GetBytes("{\"path\":\"C:/"), 0xCF, 0xF0, 0xEE, 0xE5, 0xEA, 0xF2, .. Encoding.ASCII.GetBytes("\"}")];
        File.WriteAllBytes(_file, bytes);

        var error = Assert.Throws<InvalidDataException>(() => RemovalOwnership.ReadDocument(client, _file));

        Assert.Contains("UTF-8", error.Message, StringComparison.Ordinal);
        Assert.Contains(_file, error.Message, StringComparison.Ordinal);
        Assert.Equal(bytes, File.ReadAllBytes(_file));
    }

    [Fact]
    public void Utf8WithAndWithoutAMarkAndMarkedUtf16AreRead()
    {
        foreach (var encoding in new Encoding[] { new UTF8Encoding(false), new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            File.WriteAllText(_file, Json, encoding);
            Assert.Equal("C:/Проект", (string?)Configurator.ReadJsonObject(_file)["path"]);
            Assert.Equal(Json, Configurator.ReadClientText(_file));
        }
        // A UTF-16 file with half a surrogate pair is refused too, not repaired.
        File.WriteAllBytes(_file, [0xFF, 0xFE, 0x00, 0xD8, 0x41, 0x00]);
        Assert.Throws<InvalidDataException>(() => Configurator.ReadClientText(_file));
    }

    [Fact]
    public void CodexHomeSelectsTheFolderOnlyWhenItIsAFullPath()
    {
        var standard = Path.Combine(_root, ".codex");
        Assert.Equal(Path.Combine(_root, "own"), Configurator.ResolveCodexHome(_root, " " + Path.Combine(_root, "own") + " "));
        foreach (var value in new[] { null, "", "  ", "own", "C:own" })
            Assert.Equal(standard, Configurator.ResolveCodexHome(_root, value));
    }

    // #1208: an older version wrote to ~/.codex although CODEX_HOME pointed elsewhere.
    [Fact]
    public void RemovalAlsoCleansTheCodexConfigOfOlderVersions()
    {
        var install = Path.Combine(_root, "NavisHelper");
        var own = Directory.CreateDirectory(Path.Combine(_root, "own")).FullName;
        var old = Directory.CreateDirectory(Path.Combine(_root, ".codex")).FullName;
        const string rest = "model = \"keep\"\n";
        foreach (var folder in new[] { own, old })
            File.WriteAllText(Path.Combine(folder, "config.toml"),
                CodexTomlConfig.Configure(rest, Path.Combine(install, "McpServer", "NavisHelper.McpServer.exe")));
        Configurator.IMcpClientAdapter[] selected = [new Configurator.CodexTomlAdapter(Path.Combine(own, "config.toml"), own)];

        var adapters = Configurator.WithOldCodexConfig(selected, _root);

        Assert.Equal(2, adapters.Count);
        Assert.All(adapters, adapter => Assert.Equal("skipped", adapter.Remove(false, Path.Combine(_root, "Another")).Status));
        Assert.All(adapters, adapter => Assert.Equal("removed", adapter.Remove(false, install).Status));
        foreach (var folder in new[] { own, old })
        {
            var text = File.ReadAllText(Path.Combine(folder, "config.toml"));
            Assert.Contains(rest.Trim(), text, StringComparison.Ordinal);
            Assert.DoesNotContain("navishelper", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void RemovalAddsNoSecondCodexConfigWhenThereIsNone()
    {
        var folder = Path.Combine(_root, ".codex");
        var own = Path.Combine(_root, "own");
        Configurator.IMcpClientAdapter[] codexElsewhere = [new Configurator.CodexTomlAdapter(Path.Combine(own, "config.toml"), own)];
        Assert.Single(Configurator.WithOldCodexConfig(codexElsewhere, _root));

        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "config.toml"), "");
        Configurator.IMcpClientAdapter[] standard = [new Configurator.CodexTomlAdapter(Path.Combine(folder, "config.toml"), folder)];
        Assert.Single(Configurator.WithOldCodexConfig(standard, _root));
        Assert.Empty(Configurator.WithOldCodexConfig([], _root));
    }
}
