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
}
