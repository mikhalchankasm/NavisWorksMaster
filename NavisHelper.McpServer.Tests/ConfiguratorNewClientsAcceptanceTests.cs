using System;
using System.IO;
using System.Linq;
using NavisHelper.McpConfigurator;
using Xunit;
using Configurator = NavisHelper.McpConfigurator.Program;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #784: Antigravity, DeepSeek Harness and Qwen CLI clients.
public sealed class ConfiguratorNewClientsAcceptanceTests
{
    private const string ServerPath = @"C:\Users\Me\AppData\Local\NavisHelper\McpServer\NavisHelper.McpServer.exe";

    private const string DefaultPatch =
        "# Your patch layer for this dsh profile, applied after every bundle layer:\n" +
        "# a top-level YAML array of loader patch entries.\n" +
        "- id: ui-chat\n" +
        "  name: \"@deepseek-ai/dsh-client-ui-chat\"\n" +
        "  config:\n" +
        "    transcriptView: compact\n" +
        "- id: ui-theme\n" +
        "  name: \"@deepseek-ai/dsh-client-ui-theme\"\n" +
        "  config:\n" +
        "    when: !!js 'ctx.dark'\n";

    [Theory]
    [InlineData("antigravity", ".gemini", "config", "mcp_config.json")]
    [InlineData("qwen", ".qwen", null, "settings.json")]
    [InlineData("deepseek", ".dsh", @"profiles\desktop", "cordis.patch.yml")]
    public void NewClientsResolveToTheirVerifiedConfigFiles(string client, string root, string middle, string file)
    {
        var target = Configurator.ResolveDoctorTarget(client);

        Assert.NotNull(target);
        Assert.Equal(client, target.Value.Id);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var expected = middle == null ? Path.Combine(home, root, file) : Path.Combine(home, root, middle, file);
        Assert.Equal(expected, target.Value.ConfigPath, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void DeepSeek_AddsAnMcpEntryAndKeepsEverythingElseByteForByte()
    {
        var text = DeepSeekPatchConfig.SetServer(DefaultPatch, ServerPath, out var changed);

        Assert.True(changed);
        Assert.StartsWith(DefaultPatch, text, StringComparison.Ordinal);
        Assert.Equal(ServerPath, DeepSeekPatchConfig.ReadCommand(text));
        Assert.Contains("transport: stdio", text, StringComparison.Ordinal);
        Assert.Contains("- id: mcp", text, StringComparison.Ordinal);
    }

    [Fact]
    public void DeepSeek_IsIdempotentAndReplacesAnOldPath()
    {
        var once = DeepSeekPatchConfig.SetServer(DefaultPatch, @"C:\Old\NavisHelper.McpServer.exe", out _);
        var replaced = DeepSeekPatchConfig.SetServer(once, ServerPath, out var replacedChanged);
        var again = DeepSeekPatchConfig.SetServer(replaced, ServerPath, out var againChanged);

        Assert.True(replacedChanged);
        Assert.False(againChanged);
        Assert.Equal(replaced, again);
        Assert.Equal(ServerPath, DeepSeekPatchConfig.ReadCommand(again));
        Assert.Single(again.Split('\n'), line => line.Trim() == "navishelper:");
    }

    [Fact]
    public void DeepSeek_KeepsOtherServersInAnExistingMcpEntry()
    {
        var patch = DefaultPatch +
            "- id: mcp\n" +
            "  config:\n" +
            "    servers:\n" +
            "      github:\n" +
            "        transport: stdio\n" +
            "        command: npx\n" +
            "        args: ['-y', '@modelcontextprotocol/server-github']\n";

        var text = DeepSeekPatchConfig.SetServer(patch, ServerPath, out var changed);
        var removed = DeepSeekPatchConfig.RemoveServer(text, out var removedChanged);

        Assert.True(changed);
        Assert.Contains("      github:\n", text, StringComparison.Ordinal);
        Assert.Contains("@modelcontextprotocol/server-github", text, StringComparison.Ordinal);
        Assert.Equal(ServerPath, DeepSeekPatchConfig.ReadCommand(text));
        Assert.True(removedChanged);
        Assert.Equal(patch, removed);
    }

    [Fact]
    public void DeepSeek_RemovingTheOnlyServerRestoresTheOriginalFile()
    {
        var text = DeepSeekPatchConfig.SetServer(DefaultPatch, ServerPath, out _);

        var removed = DeepSeekPatchConfig.RemoveServer(text, out var changed);

        Assert.True(changed);
        Assert.Equal(DefaultPatch, removed);
        Assert.Null(DeepSeekPatchConfig.ReadCommand(removed));
        DeepSeekPatchConfig.RemoveServer(removed, out var secondChanged);
        Assert.False(secondChanged);
    }

    [Fact]
    public void DeepSeek_QuotesPathsWithApostrophes()
    {
        const string odd = @"C:\Users\O'Neil\NavisHelper.McpServer.exe";

        var text = DeepSeekPatchConfig.SetServer(DefaultPatch, odd, out _);

        Assert.Contains("'C:\\Users\\O''Neil\\NavisHelper.McpServer.exe'", text, StringComparison.Ordinal);
        Assert.Equal(odd, DeepSeekPatchConfig.ReadCommand(text));
    }

    [Fact]
    public void DeepSeek_RefusesAFlowStyleMcpEntry()
    {
        var patch = DefaultPatch + "- id: mcp\n  config: {servers: {github: {transport: stdio, command: npx}}}\n";

        Assert.Throws<InvalidDataException>(() => DeepSeekPatchConfig.SetServer(patch, ServerPath, out _));
    }

    [Fact]
    public void DeepSeek_WorksOnAnEmptyFileAndCrlfText()
    {
        var empty = DeepSeekPatchConfig.SetServer(string.Empty, ServerPath, out var emptyChanged);
        var crlf = DeepSeekPatchConfig.SetServer(DefaultPatch.Replace("\n", "\r\n"), ServerPath, out _);

        Assert.True(emptyChanged);
        Assert.Equal(ServerPath, DeepSeekPatchConfig.ReadCommand(empty));
        Assert.Equal(ServerPath, DeepSeekPatchConfig.ReadCommand(crlf));
        Assert.DoesNotContain("\r\r", crlf, StringComparison.Ordinal);
        Assert.Equal(DefaultPatch.Replace("\n", "\r\n"), DeepSeekPatchConfig.RemoveServer(crlf, out _));
    }

    // Pre-PR review of #784: anything outside the block-style subset the editor understands is refused, never rewritten.
    [Theory]
    [InlineData("[]\n")]
    [InlineData("- config:\n    servers:\n      github:\n        command: npx\n  id: mcp\n")]
    [InlineData("- id: mcp\n  config:\n    servers:\n      github:\n        command: npx\n        args:\n          - |\n            line one\n            # keep this\n")]
    public void DeepSeek_RefusesLayoutsItCannotEditSafely(string patch)
    {
        Assert.Throws<InvalidDataException>(() => DeepSeekPatchConfig.SetServer(patch, ServerPath, out _));
    }

    [Fact]
    public void DeepSeek_ReadsValuesWithInlineComments()
    {
        var patch = "- id: mcp # desktop\n  config:\n    servers:\n      navishelper:\n        transport: stdio\n" +
            "        command: 'C:\\Tools\\NavisHelper.McpServer.exe' # pinned\n";

        Assert.Equal(@"C:\Tools\NavisHelper.McpServer.exe", DeepSeekPatchConfig.ReadCommand(patch));
        var text = DeepSeekPatchConfig.SetServer(patch, ServerPath, out _);
        Assert.Single(text.Split('\n'), line => line.StartsWith("- id: mcp", StringComparison.Ordinal));
        Assert.Equal(ServerPath, DeepSeekPatchConfig.ReadCommand(text));
    }

    [Fact]
    public void DeepSeek_RemoveKeepsAnMcpEntryTheUserNamed()
    {
        var patch = DefaultPatch + "- id: mcp\n  name: \"@deepseek-ai/dsh-mcp\"\n";

        var text = DeepSeekPatchConfig.SetServer(patch, ServerPath, out _);
        var removed = DeepSeekPatchConfig.RemoveServer(text, out var changed);

        Assert.True(changed);
        Assert.Equal(patch, removed);
    }

    [Fact]
    public void Installer_ConfiguresTheNewClientsFromOneList()
    {
        var lines = File.ReadAllLines(Path.Combine(Root(), "installer", "NavisHelper.iss"));
        var defines = lines.Where(line => line.StartsWith("#define AutoConfigureClients ", StringComparison.Ordinal)).ToList();
        var lists = lines.Where(line => line.Contains("--configure --clients", StringComparison.Ordinal)).ToList();

        Assert.Single(defines);
        var ids = defines[0].Split('"')[1].Split(',');
        Assert.Equal(new[] { "claude-code", "codex", "cursor", "opencode", "kimi", "zcode", "antigravity", "deepseek", "qwen" }, ids);
        Assert.Equal(2, lists.Count);
        Assert.All(lists, line => Assert.Contains("--configure --clients {#AutoConfigureClients} ", line, StringComparison.Ordinal));
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "NavisHelper.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
