using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NavisHelper.McpConfigurator;
using Xunit;
using Configurator = NavisHelper.McpConfigurator.Program;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #805 (post-2.30 audit F14, F15, T2; F16 is covered in scripts/tests).
public sealed class InstallLifecycleAuditAcceptanceTests : IDisposable
{
    private const string Exe = "NavisHelper.McpServer.exe";
    private readonly string root = Path.Combine(Path.GetTempPath(), "nh-install-audit-" + Guid.NewGuid().ToString("N"));

    public InstallLifecycleAuditAcceptanceTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        var link = Path.Combine(root, "store", "McpServer");
        if (Directory.Exists(link) && new DirectoryInfo(link).LinkTarget != null)
            Directory.Delete(link);
        Directory.Delete(root, true);
    }

    // F14: uninstall removes only the entry that points into the uninstalled application folder.
    [Fact]
    public void RemoveOwnedBy_KeepsAForeignBindingAndRemovesItsOwn()
    {
        var app = Path.Combine(root, "app");
        var clientRoot = Path.Combine(root, ".qwen");
        Directory.CreateDirectory(clientRoot);
        var path = Path.Combine(clientRoot, "settings.json");
        var adapter = new Configurator.GenericMcpServersJsonAdapter("qwen", "Qwen Code", path, clientRoot);

        var foreign = new JsonObject { ["mcpServers"] = new JsonObject { ["navishelper"] = new JsonObject { ["command"] = @"D:\Other\McpServer\" + Exe } } };
        File.WriteAllText(path, foreign.ToJsonString());
        var before = File.ReadAllText(path);
        Assert.NotEqual("removed", adapter.Remove(false, app).Status);
        Assert.Equal(before, File.ReadAllText(path));

        var own = new JsonObject { ["mcpServers"] = new JsonObject { ["navishelper"] = new JsonObject { ["command"] = Path.Combine(app, "McpServer", Exe) } } };
        File.WriteAllText(path, own.ToJsonString());
        Assert.Equal("removed", adapter.Remove(false, app).Status);
        Assert.Null(Configurator.ReadJsonObject(path)["mcpServers"]?["navishelper"]);
    }

    // Pass-1 review: dotnet exec launches and a drive-root owner folder are recognised.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RemoveOwnedBy_RecognisesDotnetExecAndDriveRoots(bool driveRoot)
    {
        var app = driveRoot ? Path.GetPathRoot(root)! : Path.Combine(root, "app");
        var clientRoot = Path.Combine(root, ".qwen-exec");
        Directory.CreateDirectory(clientRoot);
        var path = Path.Combine(clientRoot, "settings.json");
        var dll = Path.Combine(root, "app", "McpServer", "NavisHelper.McpServer.dll");
        File.WriteAllText(path, new JsonObject { ["mcpServers"] = new JsonObject { ["navishelper"] = new JsonObject
            { ["command"] = "dotnet", ["args"] = new JsonArray("exec", dll) } } }.ToJsonString());
        var adapter = new Configurator.GenericMcpServersJsonAdapter("qwen", "Qwen Code", path, clientRoot);

        Assert.Equal("removed", adapter.Remove(false, app).Status);
    }

    // Pass-1 review: a legacy folder is renamed aside before anything is deleted, so a locked file cannot leave it half-deleted.
    [Fact]
    public void Store_RenamesTheLegacyFolderAsideBeforeDeleting()
    {
        var store = File.ReadAllText(Path.Combine(RepoRoot(), "NavisHelper.McpConfigurator", "ServerVersionStore.cs"));
        var migration = store.Substring(store.IndexOf("reusedLegacy", StringComparison.Ordinal));
        migration = migration.Substring(0, migration.IndexOf("migrated = true", StringComparison.Ordinal));

        Assert.DoesNotContain("DeleteTree(Link)", migration, StringComparison.Ordinal);
        Assert.Contains("Directory.Move(Link", migration, StringComparison.Ordinal);
    }

    [Fact]
    public void Installer_UninstallRemovesOnlyItsOwnBindings()
    {
        var iss = File.ReadAllText(Path.Combine(RepoRoot(), "installer", "NavisHelper.iss"));
        var uninstall = iss.Substring(iss.IndexOf("[UninstallRun]", StringComparison.Ordinal));
        uninstall = uninstall.Substring(0, uninstall.IndexOf("#endif", StringComparison.Ordinal));

        Assert.Contains("--remove --clients all --owned-by \"\"{app}\"\"", uninstall, StringComparison.Ordinal);
    }

    // F15: a version directory left half-copied by a killed install is replaced on retry; the active one is never touched.
    [Fact]
    public void Install_RecoversAnInterruptedCopyOfAnInactiveVersion()
    {
        var a = Source("a", "A");
        var store = Store();
        var first = store.Install(a);
        store.Install(Source("b", "B"));
        store.Install(Source("c", "C"));
        File.Delete(Path.Combine(first.VersionDirectory, "runtimes", "native.dll"));

        var again = Store().Install(a);

        Assert.True(again.Activated);
        Assert.Equal("exe A", File.ReadAllText(Path.Combine(root, "store", "McpServer", Exe)));
        Assert.True(File.Exists(Path.Combine(again.VersionDirectory, "runtimes", "native.dll")));
    }

    // F15: a plain legacy McpServer folder identical to an existing verified version migrates instead of failing.
    [Fact]
    public void Install_MigratesALegacyFolderWhoseVersionAlreadyExists()
    {
        var a = Source("a", "A");
        Store().Install(a);
        var link = Path.Combine(root, "store", "McpServer");
        Directory.Delete(link);
        CopyTree(a, link);

        var next = Store().Install(Source("b", "B"));

        Assert.True(next.Activated);
        Assert.Equal("exe B", File.ReadAllText(Path.Combine(link, Exe)));
        Assert.NotNull(next.PreviousDirectory);
        Assert.Equal("exe A", File.ReadAllText(Path.Combine(next.PreviousDirectory!, Exe)));
    }

    // GitHub review of #813: a command whose value is a nested block is refused, not half-replaced.
    [Theory]
    [InlineData("        command:\n          - old.exe\n")]
    [InlineData("        command:\n          path: old.exe\n")]
    public void DeepSeek_RefusesABlockValuedCommand(string command)
    {
        var patch = "- id: mcp\n  config:\n    servers:\n      navishelper:\n        transport: stdio\n" + command;

        Assert.Throws<InvalidDataException>(() => DeepSeekPatchConfig.SetServer(patch, @"C:\New\" + Exe, out _));
    }

    // T2: the drift guard's client table lists exactly the configurator's file clients (Claude Code uses its CLI).
    [Fact]
    public void DriftGuard_ClientTableMatchesTheConfiguratorFileClients()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "check_installed_bundle_drift.py"));
        var table = script.Substring(script.IndexOf("CLIENT_CONFIG_LAYOUT = (", StringComparison.Ordinal));
        table = table.Substring(0, table.IndexOf("\n)", StringComparison.Ordinal));
        var listed = Regex.Matches(table, @"\(""([a-z-]+)"",").Select(match => match.Groups[1].Value).OrderBy(id => id, StringComparer.Ordinal);

        var build = typeof(Configurator).GetMethod("BuildAdapters", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var ids = ((System.Collections.IEnumerable)build.Invoke(null, null)!).Cast<object>()
            .Select(adapter => (string)adapter.GetType().GetInterfaces().Single(type => type.Name == "IMcpClientAdapter").GetProperty("Id")!.GetValue(adapter)!)
            .Where(id => id != "claude-code")
            .OrderBy(id => id, StringComparer.Ordinal);

        Assert.Equal(ids, listed);
    }

    private ServerVersionStore Store() => new(Path.Combine(root, "store"), _ => true);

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
        foreach (var directory in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(directory.Replace(from, to));
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, file.Replace(from, to));
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "NavisHelper.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
