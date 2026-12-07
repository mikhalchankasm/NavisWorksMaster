using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using NavisHelper.McpConfigurator;
using Xunit;
using Configurator = NavisHelper.McpConfigurator.Program;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #814 (follow-up of #805).
public sealed class OwnershipEdgeCasesAcceptanceTests : IDisposable
{
    private const string Exe = "NavisHelper.McpServer.exe";
    private readonly string root = Path.Combine(Path.GetTempPath(), "nh-814-" + Guid.NewGuid().ToString("N"));

    public OwnershipEdgeCasesAcceptanceTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        var link = Path.Combine(root, "store", "McpServer");
        if (Directory.Exists(link) && new DirectoryInfo(link).LinkTarget != null)
            Directory.Delete(link);
        Directory.Delete(root, true);
    }

    private (Configurator.GenericMcpServersJsonAdapter Adapter, string Path) Qwen(JsonObject server)
    {
        var clientRoot = Path.Combine(root, ".qwen-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(clientRoot);
        var path = Path.Combine(clientRoot, "settings.json");
        File.WriteAllText(path, new JsonObject { ["mcpServers"] = new JsonObject { ["navishelper"] = server } }.ToJsonString());
        return (new Configurator.GenericMcpServersJsonAdapter("qwen", "Qwen Code", path, clientRoot), path);
    }

    [Fact]
    public void RemoveOwnedBy_SkipsDotnetExecOptions()
    {
        var app = Path.Combine(root, "app");
        var dll = Path.Combine(app, "McpServer", "NavisHelper.McpServer.dll");
        var (adapter, _) = Qwen(new JsonObject
        {
            ["command"] = "dotnet",
            ["args"] = new JsonArray("exec", "--runtimeconfig", Path.Combine(app, "x.runtimeconfig.json"), "--depsfile",
                Path.Combine(app, "x.deps.json"), dll),
        });

        Assert.Equal("removed", adapter.Remove(false, app).Status);
    }

    [Fact]
    public void RemoveOwnedBy_UnderstandsExtendedLengthPaths()
    {
        var app = Path.Combine(root, "app");
        var (adapter, _) = Qwen(new JsonObject { ["command"] = @"\\?\" + Path.Combine(app, "McpServer", Exe) });

        Assert.Equal("removed", adapter.Remove(false, app).Status);
    }

    [Fact]
    public void DeepSeek_RefusesAMultiLineFlowArgumentList()
    {
        var patch = "- id: mcp\n  config:\n    servers:\n      navishelper:\n        transport: stdio\n        command: dotnet\n" +
            "        args: [\n          C:\\NH\\McpServer\\NavisHelper.McpServer.dll\n        ]\n";

        Assert.Throws<InvalidDataException>(() => DeepSeekPatchConfig.SetServer(patch, @"C:\New\" + Exe, out _));
    }

    [Fact]
    public void Install_CleansStagingFoldersLeftByAKilledInstall()
    {
        var store = Path.Combine(root, "store");
        new ServerVersionStore(store, _ => true).Install(Source("a", "A"));
        var leftover = Path.Combine(store, "versions", "2.30.0.0-deadbeef.staging-0123456789abcdef");
        Directory.CreateDirectory(leftover);
        File.WriteAllText(Path.Combine(leftover, "partial.dll"), "x");

        new ServerVersionStore(store, _ => true).Install(Source("b", "B"));

        Assert.False(Directory.Exists(leftover));
    }

    // A legacy folder whose file is locked must stay complete when the migration cannot proceed.
    [Fact]
    public void Install_LeavesALockedLegacyFolderComplete()
    {
        var store = Path.Combine(root, "store");
        var a = Source("a", "A");
        new ServerVersionStore(store, _ => true).Install(a);
        var link = Path.Combine(store, "McpServer");
        Directory.Delete(link);
        CopyTree(a, link);
        var before = Directory.GetFiles(link, "*", SearchOption.AllDirectories).Length;

        using (new FileStream(Path.Combine(link, Exe), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => new ServerVersionStore(store, _ => true).Install(Source("b", "B")));

        Assert.Equal(before, Directory.GetFiles(link, "*", SearchOption.AllDirectories).Length);
        Assert.Equal("exe A", File.ReadAllText(Path.Combine(link, Exe)));
    }

    private string Source(string name, string content)
    {
        var source = Path.Combine(root, "src-" + name);
        Directory.CreateDirectory(Path.Combine(source, "runtimes"));
        File.WriteAllText(Path.Combine(source, Exe), "exe " + content);
        File.WriteAllText(Path.Combine(source, "NavisHelper.McpServer.dll"), "dll " + content);
        File.WriteAllText(Path.Combine(source, "runtimes", "native.dll"), "native " + content);
        File.WriteAllText(Path.Combine(source, "NavisHelper.McpServer.deps.json"),
            "{\"targets\":{\".NETCoreApp,Version=v10.0\":{\"NavisHelper.McpServer/2.30.0.0\":{}}}}");
        return source;
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var directory in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(directory.Replace(from, to));
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, file.Replace(from, to));
    }
}
