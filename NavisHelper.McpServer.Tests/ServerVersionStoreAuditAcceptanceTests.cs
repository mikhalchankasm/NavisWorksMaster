using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NavisHelper.McpConfigurator;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #827 part B (post-2.31 audit Z07-02, Z07-06).
public sealed class ServerVersionStoreAuditAcceptanceTests : IDisposable
{
    private const string Exe = "NavisHelper.McpServer.exe";
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "NavisHelper-VersionStoreAudit-" + Guid.NewGuid().ToString("N"));
    private readonly string _root;

    public ServerVersionStoreAuditAcceptanceTests()
    {
        _root = Path.Combine(_temp, "NavisHelper");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        foreach (var link in Directory.EnumerateDirectories(_temp, "*", SearchOption.AllDirectories)
                     .Where(path => new DirectoryInfo(path).LinkTarget != null).ToList())
            Directory.Delete(link);
        try { Directory.Delete(_temp, recursive: true); } catch (IOException) { }
    }

    private string Link => Path.Combine(_root, "McpServer");

    private string Source(string name, string version, string content)
    {
        var directory = Path.Combine(_temp, "src-" + name);
        Directory.CreateDirectory(Path.Combine(directory, "runtimes"));
        File.WriteAllText(Path.Combine(directory, Exe), "exe " + content);
        File.WriteAllText(Path.Combine(directory, "NavisHelper.McpServer.dll"), "dll " + content);
        File.WriteAllText(Path.Combine(directory, "runtimes", "native.dll"), "native " + content);
        File.WriteAllText(Path.Combine(directory, "NavisHelper.McpServer.deps.json"),
            "{\"targets\":{\".NETCoreApp,Version=v9.0\":{\"NavisHelper.McpServer/" + version + "\":{}}}}");
        return directory;
    }

    private static string TreeSha8(string directory)
    {
        var manifest = new System.Text.StringBuilder();
        foreach (var relative in Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
                     .Select(file => Path.GetRelativePath(directory, file).Replace('\\', '/'))
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            var bytes = File.ReadAllBytes(Path.Combine(directory, relative));
            manifest.Append(relative).Append('\0').Append(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()).Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(manifest.ToString())))[..8].ToLowerInvariant();
    }

    private static void CopyDirectory(string source, string destination)
    {
        foreach (var directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(directory.Replace(source, destination));
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, file.Replace(source, destination));
    }

    // Z07-02: a second installer waits for the store lock and gives up cleanly instead of racing the first.
    [Fact]
    public void Install_WaitsForTheStoreLockAndRefusesWhenItStaysHeld()
    {
        var source = Source("a", "2.10.0.0", "A");
        using (File.Open(Path.Combine(_root, "versions.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var busy = new ServerVersionStore(_root, _ => true, TimeSpan.FromMilliseconds(400));
            var waited = System.Diagnostics.Stopwatch.StartNew();
            var error = Assert.Throws<IOException>(() => busy.Install(source));
            Assert.True(waited.ElapsedMilliseconds >= 300, "the installer must wait for the lock before giving up");
            Assert.Contains("another", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(Link));
        }

        Assert.True(new ServerVersionStore(_root, _ => true, TimeSpan.FromMilliseconds(200)).Install(source).Activated);
    }

    [Fact]
    public void RollbackAndPrune_AlsoTakeTheStoreLock()
    {
        var store = new ServerVersionStore(_root, _ => true, TimeSpan.FromMilliseconds(200));
        store.Install(Source("a", "2.10.0.0", "A"));
        using (File.Open(Path.Combine(_root, "versions.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => store.Rollback());
            Assert.Throws<IOException>(() => store.Prune(_ => false));
        }
    }

    // Z07-06: a hard kill after the reused-legacy rename leaves McpServer missing and a McpServer.legacy-* backup;
    // the next install adopts that legacy tree as the rollback version and removes the backup.
    [Fact]
    public void Install_AdoptsALegacyBackupLeftByAnInterruptedMigration()
    {
        var legacy = Source("legacy", "2.9.0.0", "L");
        var store = new ServerVersionStore(_root, _ => true, TimeSpan.FromSeconds(5));
        CopyDirectory(legacy, Link);
        store.Install(Source("b", "2.10.0.0", "B"));
        // Simulate the crash window of a later migration: the junction is gone and the legacy tree sits in a backup.
        Directory.Delete(Link);
        File.Delete(Path.Combine(_root, "versions", "state.json"));
        var backup = Path.Combine(_root, "McpServer.legacy-" + Guid.NewGuid().ToString("N"));
        CopyDirectory(legacy, backup);

        var result = store.Install(Source("c", "2.11.0.0", "C"));

        Assert.True(result.Activated);
        Assert.Equal(Path.Combine(_root, "versions", "2.9.0.0-" + TreeSha8(legacy)), result.PreviousDirectory?.TrimEnd('\\'));
        Assert.False(Directory.Exists(backup));
    }

    [Fact]
    public void Install_KeepsTheLegacyBackupWhenTheSourceIsRefused()
    {
        var store = new ServerVersionStore(_root, _ => true, TimeSpan.FromSeconds(5));
        var backup = Path.Combine(_root, "McpServer.legacy-" + Guid.NewGuid().ToString("N"));
        CopyDirectory(Source("legacy", "2.9.0.0", "L"), backup);

        Assert.Throws<FileNotFoundException>(() => store.Install(Path.Combine(_temp, "missing")));

        Assert.True(Directory.Exists(backup));
    }

    [Fact]
    public void Install_KeepsTheLegacyBackupWhenTheNewServerIsUnhealthy()
    {
        var store = new ServerVersionStore(_root, _ => false, TimeSpan.FromSeconds(5));
        var backup = Path.Combine(_root, "McpServer.legacy-" + Guid.NewGuid().ToString("N"));
        CopyDirectory(Source("legacy", "2.9.0.0", "L"), backup);

        Assert.False(store.Install(Source("sick", "2.10.0.0", "X")).Activated);

        Assert.True(Directory.Exists(backup));
    }

    [Fact]
    public void Install_DoesNotRollBackToTheVersionItActivates()
    {
        var legacy = Source("same", "2.10.0.0", "S");
        var store = new ServerVersionStore(_root, _ => true, TimeSpan.FromSeconds(5));
        var backup = Path.Combine(_root, "McpServer.legacy-" + Guid.NewGuid().ToString("N"));
        CopyDirectory(legacy, backup);

        var result = store.Install(legacy);

        Assert.True(result.Activated);
        Assert.NotEqual(result.VersionDirectory.TrimEnd('\\'), result.PreviousDirectory?.TrimEnd('\\'));
    }

    [Fact]
    public void Install_RemovesALeftoverLegacyBackupOnceActivationIsCommitted()
    {
        var store = new ServerVersionStore(_root, _ => true, TimeSpan.FromSeconds(5));
        store.Install(Source("a", "2.10.0.0", "A"));
        var backup = Path.Combine(_root, "McpServer.legacy-" + Guid.NewGuid().ToString("N"));
        CopyDirectory(Source("old", "2.9.0.0", "O"), backup);

        store.Install(Source("b", "2.11.0.0", "B"));

        Assert.False(Directory.Exists(backup));
    }
}
