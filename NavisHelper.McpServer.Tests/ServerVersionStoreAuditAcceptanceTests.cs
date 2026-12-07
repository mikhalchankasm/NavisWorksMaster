using System;
using System.IO;
using System.Linq;
using System.Reflection;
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

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Install_RetainsRollbackAfterRepeatedLegacyMigrationInterruption(bool duplicate, bool interruptRecovery)
    {
        var legacy = Source("legacy", "2.9.0.0", "L");
        var candidate = Source("new", "2.10.0.0", "N");
        var oldSlot = Path.Combine(_root, "versions", "2.9.0.0-" + TreeSha8(legacy));
        CopyDirectory(legacy, Link);
        if (duplicate)
            CopyDirectory(legacy, oldSlot);

        InstallAndRestorePreActivationSnapshot(candidate);
        if (interruptRecovery)
            InstallAndRestorePreActivationSnapshot(candidate);

        var store = new ServerVersionStore(_root, _ => true, TimeSpan.FromSeconds(5));
        var result = store.Install(candidate);

        Assert.True(result.Activated);
        Assert.Equal(oldSlot, result.PreviousDirectory?.TrimEnd('\\'));
        Assert.True(store.Rollback());
        Assert.Equal("exe L", File.ReadAllText(Path.Combine(Link, Exe)));
    }

    private void InstallAndRestorePreActivationSnapshot(string candidate)
    {
        var store = new ServerVersionStore(_root, _ => true, TimeSpan.FromSeconds(5));
        // The hook runs after the legacy tree is recoverable and before the activation
        // journal, both on fresh migration and on recovery. Capture bytes under the lock.
        var hook = typeof(ServerVersionStore).GetProperty("LegacyMigrationCheckpoint", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(hook);
        var snapshot = Path.Combine(_temp, "before-activation-" + Guid.NewGuid().ToString("N"));
        Action capture = () =>
        {
            Assert.False(Directory.Exists(Link));
            Directory.CreateDirectory(snapshot);
            foreach (var directory in Directory.EnumerateDirectories(_root))
                CopyDirectory(directory, Path.Combine(snapshot, Path.GetFileName(directory)));
            foreach (var file in Directory.EnumerateFiles(_root).Where(path => Path.GetFileName(path) != "versions.lock"))
                File.Copy(file, Path.Combine(snapshot, Path.GetFileName(file)));
        };
        hook!.SetValue(store, capture);
        Assert.True(store.Install(candidate).Activated);
        Assert.True(Directory.Exists(snapshot), "The migration checkpoint was never reached.");

        // Recreate exactly the pre-activation disk state at the same fixture root.
        Directory.Delete(Link);
        Directory.Delete(_root, recursive: true);
        CopyDirectory(snapshot, _root);
    }

    [Fact]
    public void Install_RecoversUsableBackupWhenPendingCanonicalTreeIsDamaged()
    {
        var legacy = Source("legacy", "2.9.0.0", "L");
        var versions = Path.Combine(_root, "versions");
        var previous = Path.Combine(versions, "2.9.0.0-" + TreeSha8(legacy));
        CopyDirectory(legacy, previous);
        File.WriteAllText(Path.Combine(previous, Exe), "damaged");
        Directory.CreateDirectory(Path.Combine(_root, "McpServer.legacy-000"));
        CopyDirectory(legacy, Path.Combine(_root, "McpServer.legacy-" + Guid.NewGuid().ToString("N")));
        File.WriteAllText(Path.Combine(versions, "legacy-migration.json"), System.Text.Json.JsonSerializer.Serialize(previous));

        var store = new ServerVersionStore(_root, _ => true);
        Assert.True(store.Install(Source("new", "2.10.0.0", "N")).Activated);
        Assert.True(store.Rollback());
        Assert.Equal("exe L", File.ReadAllText(Path.Combine(Link, Exe)));
    }

    [Fact]
    public void Install_LockedMarkerFromCommittedActivationDoesNotBlockTheNextInstall()
    {
        var store = new ServerVersionStore(_root, _ => true);
        var old = store.Install(Source("old", "2.9.0.0", "L"));
        var marker = Path.Combine(_root, "versions", "legacy-migration.json");
        File.WriteAllText(marker, System.Text.Json.JsonSerializer.Serialize(old.VersionDirectory));

        using (File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.True(store.Install(Source("new", "2.10.0.0", "N")).Activated);
        Assert.Equal("exe N", File.ReadAllText(Path.Combine(Link, Exe)));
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
