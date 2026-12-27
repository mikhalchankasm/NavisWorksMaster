using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using NavisHelper.McpConfigurator;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Owner decision 2026-10-12: every server version lives in
// <root>\versions\<version>-<sha8>, and <root>\McpServer is a directory junction
// to the current one, so clients keep one stable path. An install copies the new
// version, health-checks it, then swaps the junction; the previous version stays
// for rollback. Swapping or deleting the junction must never touch the files of
// the version it pointed to.
public sealed class ServerVersionStoreTests : IDisposable
{
    private const string Exe = "NavisHelper.McpServer.exe";
    private const string Dll = "NavisHelper.McpServer.dll";
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "NavisHelper-VersionStore-" + Guid.NewGuid().ToString("N"));
    private readonly string _root;

    public ServerVersionStoreTests()
    {
        _root = Path.Combine(_temp, "NavisHelper");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        // Remove junctions first so a recursive delete can never follow one.
        foreach (var link in Directory.EnumerateDirectories(_temp, "*", SearchOption.AllDirectories)
                     .Where(path => new DirectoryInfo(path).LinkTarget != null).ToList())
            Directory.Delete(link);
        try { Directory.Delete(_temp, recursive: true); } catch (IOException) { }
    }

    private string Source(string name, string version, string content)
    {
        var directory = Path.Combine(_temp, "src-" + name);
        Directory.CreateDirectory(Path.Combine(directory, "runtimes"));
        File.WriteAllText(Path.Combine(directory, Exe), "exe " + content);
        File.WriteAllText(Path.Combine(directory, Dll), "dll " + content);
        File.WriteAllText(Path.Combine(directory, "runtimes", "native.dll"), "native " + content);
        File.WriteAllText(Path.Combine(directory, "NavisHelper.McpServer.deps.json"),
            "{\"targets\":{\".NETCoreApp,Version=v9.0\":{\"NavisHelper.McpServer/" + version + "\":{}}}}");
        return directory;
    }

    // Issue #249: a version is named after the whole server tree. The tree hash is
    // SHA-256 over one UTF-8 line per file, ordered by ordinal relative path with '/'
    // separators: "<relative path>\0<lowercase hex SHA-256 of the file>\n".
    // scripts/check_installed_bundle_drift.py computes the same value.
    private static string TreeSha8(string directory)
    {
        var manifest = new System.Text.StringBuilder();
        foreach (var relative in Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
                     .Select(file => Path.GetRelativePath(directory, file).Replace('\\', '/'))
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            var bytes = File.ReadAllBytes(Path.Combine(directory, relative));
            manifest.Append(relative).Append('\0')
                .Append(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()).Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(manifest.ToString())))[..8]
            .ToLowerInvariant();
    }

    private string Link => Path.Combine(_root, "McpServer");

    private string Target => new DirectoryInfo(Link).LinkTarget is { } target
        ? Path.GetFullPath(target).TrimEnd('\\')
        : throw new InvalidOperationException("McpServer is not a junction");

    private ServerVersionStore Store(bool healthy = true) => new(_root, _ => healthy);

    [Fact]
    public void InstallIntoEmptyRootCreatesVersionDirectoryAndJunction()
    {
        var source = Source("a", "2.10.0.0", "A");
        var result = Store().Install(source);

        var expected = Path.Combine(_root, "versions", "2.10.0.0-" + TreeSha8(source));
        Assert.True(result.Activated);
        Assert.Equal(expected, result.VersionDirectory.TrimEnd('\\'));
        Assert.Equal(expected, Target);
        Assert.Equal("exe A", File.ReadAllText(Path.Combine(Link, Exe)));
        Assert.Equal("native A", File.ReadAllText(Path.Combine(expected, "runtimes", "native.dll")));
        Assert.Null(result.PreviousDirectory);
    }

    [Fact]
    public void LegacyRealDirectoryIsMovedIntoVersionsBeforeActivation()
    {
        var legacy = Source("legacy", "2.9.0.0", "L");
        CopyDirectory(legacy, Link);
        var result = Store().Install(Source("b", "2.10.0.0", "B"));

        var moved = Path.Combine(_root, "versions", "2.9.0.0-" + TreeSha8(legacy));
        Assert.True(result.Activated);
        Assert.Equal(moved, result.PreviousDirectory?.TrimEnd('\\'));
        Assert.Equal("exe L", File.ReadAllText(Path.Combine(moved, Exe)));
        Assert.Equal("exe B", File.ReadAllText(Path.Combine(Link, Exe)));
    }

    [Fact]
    public void FailedHealthCheckChangesNothing()
    {
        Store().Install(Source("a", "2.10.0.0", "A"));
        var before = Target;
        var result = Store(healthy: false).Install(Source("b", "2.11.0.0", "B"));

        Assert.False(result.Activated);
        Assert.Equal(before, Target);
        Assert.Equal("exe A", File.ReadAllText(Path.Combine(Link, Exe)));
        Assert.Single(Directory.GetDirectories(Path.Combine(_root, "versions")));
    }

    [Fact]
    public void ReinstallingIdenticalCodeReusesItsDirectory()
    {
        var source = Source("a", "2.10.0.0", "A");
        var first = Store().Install(source);
        var second = Store().Install(source);

        Assert.True(second.Activated);
        Assert.Equal(first.VersionDirectory, second.VersionDirectory);
        Assert.Single(Directory.GetDirectories(Path.Combine(_root, "versions")));
    }

    [Fact]
    public void TreeHashMatchesTheFixedVectorSharedWithTheDriftScript()
    {
        // The same tree and value are asserted by check_installed_bundle_drift.py --selftest.
        Assert.Equal("cfaffae2", TreeSha8(Source("a", "2.10.0.0", "A")));
        var result = Store().Install(Source("a", "2.10.0.0", "A"));
        Assert.Equal(Path.Combine(_root, "versions", "2.10.0.0-cfaffae2"), result.VersionDirectory.TrimEnd('\\'));
    }

    [Theory]
    [InlineData("NavisHelper.McpServer.deps.json")]
    [InlineData("runtimes\\native.dll")]
    [InlineData("NavisHelper.McpServer.runtimeconfig.json")]
    public void ChangingAnyFileButTheServerDllCreatesASecondVersionAndSwitchesToIt(string changed)
    {
        var source = Source("a", "2.10.0.0", "A");
        var first = Store().Install(source);
        var path = Path.Combine(source, changed);
        File.AppendAllText(path, File.Exists(path) ? " " : "{}");
        var second = Store().Install(source);

        Assert.True(second.Activated);
        Assert.NotEqual(first.VersionDirectory.TrimEnd('\\'), second.VersionDirectory.TrimEnd('\\'));
        Assert.Equal(Path.Combine(_root, "versions", "2.10.0.0-" + TreeSha8(source)), second.VersionDirectory.TrimEnd('\\'));
        Assert.Equal(second.VersionDirectory.TrimEnd('\\'), Target);
        Assert.Equal(first.VersionDirectory, second.PreviousDirectory);
        Assert.Equal(2, Directory.GetDirectories(Path.Combine(_root, "versions")).Length);
    }

    [Fact]
    public void ReinstallingADamagedActiveVersionPutsAnIntactCopyInItsPlace()
    {
        var source = Source("a", "2.10.0.0", "A");
        var older = Store().Install(Source("old", "2.9.0.0", "O"));
        var first = Store().Install(source);
        File.WriteAllText(Path.Combine(first.VersionDirectory, "runtimes", "native.dll"), "tampered");

        var result = Store().Install(source);

        Assert.True(result.Activated);
        Assert.Equal(first.VersionDirectory, Target);
        Assert.Equal("native A", File.ReadAllText(Path.Combine(Link, "runtimes", "native.dll")));
        Assert.Equal(older.VersionDirectory, result.PreviousDirectory);
        Assert.Equal(2, Directory.GetDirectories(Path.Combine(_root, "versions")).Length);
    }

    [Fact]
    public void ADamagedVersionInUseIsLeftAloneWithAWayOut()
    {
        var source = Source("a", "2.10.0.0", "A");
        var first = Store().Install(source);
        File.WriteAllText(Path.Combine(first.VersionDirectory, "runtimes", "native.dll"), "tampered");

        using (File.Open(Path.Combine(first.VersionDirectory, Dll), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = Assert.Throws<IOException>(() => Store().Install(source));
            Assert.Contains("Close MCP clients", error.Message, StringComparison.Ordinal);
            Assert.Equal(first.VersionDirectory, Target);
            Assert.Equal("tampered", File.ReadAllText(Path.Combine(Link, "runtimes", "native.dll")));
            Assert.Single(Directory.GetDirectories(Path.Combine(_root, "versions")));
        }

        Assert.True(Store().Install(source).Activated);
        Assert.Equal("native A", File.ReadAllText(Path.Combine(Link, "runtimes", "native.dll")));
    }

    [Fact]
    public void AReplacementForADamagedVersionIsCheckedBeforeItTakesItsPlace()
    {
        var source = Source("a", "2.10.0.0", "A");
        var first = Store().Install(source);
        File.WriteAllText(Path.Combine(first.VersionDirectory, "runtimes", "native.dll"), "tampered");

        Assert.False(Store(healthy: false).Install(source).Activated);

        Assert.Equal(first.VersionDirectory, Target);
        Assert.Equal("tampered", File.ReadAllText(Path.Combine(Link, "runtimes", "native.dll")));
        Assert.Single(Directory.GetDirectories(Path.Combine(_root, "versions")));
    }

    [Fact]
    public void ADamagedPreviousVersionIsRepairedToo()
    {
        var source = Source("a", "2.10.0.0", "A");
        var first = Store().Install(source);
        var second = Store().Install(Source("b", "2.11.0.0", "B"));
        File.Delete(Path.Combine(first.VersionDirectory, Dll));

        var result = Store().Install(source);

        Assert.True(result.Activated);
        Assert.Equal(first.VersionDirectory, Target);
        Assert.Equal(second.VersionDirectory, result.PreviousDirectory);
        Assert.Equal("dll A", File.ReadAllText(Path.Combine(Link, Dll)));
    }

    [Fact]
    public void ARepairInterruptedBetweenItsTwoMovesIsFinishedByTheNextInstallation()
    {
        var source = Source("a", "2.10.0.0", "A");
        var first = Store().Install(source);
        Directory.Move(first.VersionDirectory, first.VersionDirectory + ".staging-damaged-1");

        Assert.False(Store(healthy: false).Install(source).Activated);
        Assert.False(Directory.Exists(first.VersionDirectory));
        Assert.True(Store().Install(source).Activated);

        Assert.Equal("exe A", File.ReadAllText(Path.Combine(Link, Exe)));
        Assert.Single(Directory.GetDirectories(Path.Combine(_root, "versions")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\0\0\0\0")]
    public void AnUnreadableStateDoesNotBlockInstallation(string content)
    {
        var first = Store().Install(Source("a", "2.10.0.0", "A"));
        File.WriteAllText(Path.Combine(_root, "versions", "state.json"), content);

        var result = Store().Install(Source("b", "2.11.0.0", "B"));

        Assert.True(result.Activated);
        Assert.Equal(first.VersionDirectory, result.PreviousDirectory);
        Assert.True(Store().Rollback());
        Assert.Equal(first.VersionDirectory, Target);
    }

    [Fact]
    public void SwitchKeepsPreviousVersionIntactAndRollbackReturnsToIt()
    {
        var first = Store().Install(Source("a", "2.10.0.0", "A"));
        var second = Store().Install(Source("b", "2.10.0.0", "B"));

        Assert.Equal(first.VersionDirectory, second.PreviousDirectory);
        Assert.Equal("exe A", File.ReadAllText(Path.Combine(first.VersionDirectory, Exe)));
        Assert.Equal("exe B", File.ReadAllText(Path.Combine(Link, Exe)));

        Assert.True(Store().Rollback());
        Assert.Equal(first.VersionDirectory.TrimEnd('\\'), Target);
        Assert.Equal("exe B", File.ReadAllText(Path.Combine(second.VersionDirectory, Exe)));
    }

    [Fact]
    public void PruneKeepsCurrentPreviousAndInUseVersions()
    {
        var a = Store().Install(Source("a", "2.8.0.0", "A")).VersionDirectory;
        var b = Store().Install(Source("b", "2.9.0.0", "B")).VersionDirectory;
        var c = Store().Install(Source("c", "2.10.0.0", "C")).VersionDirectory;
        var d = Store().Install(Source("d", "2.11.0.0", "D")).VersionDirectory;

        var removed = Store().Prune(directory => string.Equals(directory.TrimEnd('\\'), a.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

        Assert.Equal(new[] { b.TrimEnd('\\') }, removed.Select(path => path.TrimEnd('\\')));
        Assert.True(Directory.Exists(a));
        Assert.False(Directory.Exists(b));
        Assert.True(Directory.Exists(c));
        Assert.True(Directory.Exists(d));
        Assert.Equal(d.TrimEnd('\\'), Target);
    }

    [Fact]
    public void SourceWithoutServerIsRefused()
    {
        var source = Source("bad", "2.10.0.0", "X");
        File.Delete(Path.Combine(source, Exe));
        Assert.Throws<FileNotFoundException>(() => Store().Install(source));
        Assert.False(Directory.Exists(Link));
    }

    [Fact]
    public async Task HealthCheckAcceptsTheRealServerAndRejectsAFakeOne()
    {
        var serverDll = typeof(NavisHelper.McpServer.Resources.McpToolCatalogResources).Assembly.Location;
        Assert.True(await McpServerHealthCheck.RunAsync(serverDll, TimeSpan.FromSeconds(30)));

        var fake = Source("fake", "2.10.0.0", "F");
        Assert.False(await McpServerHealthCheck.RunAsync(Path.Combine(fake, Exe), TimeSpan.FromSeconds(10)));
    }

    // Issue #250: Activate writes state.json.next, creates McpServer.next, deletes the
    // old junction, renames McpServer.next, then moves the state file. A process killed
    // between those steps must not block the next --install-server, --rollback-server or
    // --prune-servers. Deleting the old junction is the commit point: before it the switch
    // rolls back, after it the switch is finished. Each test starts with A active,
    // B installed as its rollback slot, and an interrupted switch from A to B.
    private enum Interruption { StateWritten, PendingLinkCreated, OldLinkDeleted, Renamed }

    private (string A, string B) InterruptedSwitch(Interruption point, bool legacyA = false)
    {
        var a = Store().Install(Source("a", "2.10.0.0", "A")).VersionDirectory;
        var b = Store().Install(Source("b", "2.11.0.0", "B")).VersionDirectory;
        Assert.True(Store().Rollback());
        AssertState(a, b);
        if (legacyA)
        {
            // Issue #257: A was installed before #253, so it is stored under the #244 name.
            var renamed = Path.Combine(_root, "versions", "2.10.0.0-" + DllSha8(a));
            Directory.Delete(Link, recursive: false);
            Directory.Move(a, renamed);
            Junction(Link, renamed);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(new { Current = renamed, Previous = b }));
            a = renamed;
            AssertState(a, b);
        }

        var pending = Link + ".next";
        File.WriteAllText(StatePath + ".next", JsonSerializer.Serialize(new { Current = b, Previous = a }));
        if (point == Interruption.StateWritten) return (a, b);
        Junction(pending, b);
        if (point == Interruption.PendingLinkCreated) return (a, b);
        Directory.Delete(Link, recursive: false);
        if (point == Interruption.OldLinkDeleted) return (a, b);
        Directory.Move(pending, Link);
        return (a, b);
    }

    private string StatePath => Path.Combine(_root, "versions", "state.json");

    private ServerVersionStore Recording(List<string> healthChecked) =>
        new(_root, exe => { healthChecked.Add(Path.GetDirectoryName(exe)!); return true; });

    private static bool SamePath(string? a, string? b) => a != null && b != null &&
        string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private void AssertState(string current, string? previous)
    {
        using var state = JsonDocument.Parse(File.ReadAllText(StatePath));
        Assert.True(SamePath(current, state.RootElement.GetProperty("Current").GetString()), "state.json Current");
        var stored = state.RootElement.GetProperty("Previous");
        if (previous == null) Assert.Equal(JsonValueKind.Null, stored.ValueKind);
        else Assert.True(SamePath(previous, stored.GetString()), "state.json Previous");
    }

    // Exactly one McpServer junction, no leftovers, state.json agrees with the junction,
    // the target was health-checked by this command, and no version directory was lost.
    private void AssertRecovered(string current, string? previous, List<string> healthChecked, params string[] versions)
    {
        Assert.True(SamePath(current, Target), "McpServer target");
        Assert.False(Directory.Exists(Link + ".next") || new DirectoryInfo(Link + ".next").LinkTarget != null, "McpServer.next left");
        Assert.False(File.Exists(StatePath + ".next"), "state.json.next left");
        Assert.Single(Directory.GetDirectories(_root, "McpServer*"));
        AssertState(current, previous);
        Assert.Contains(healthChecked, path => SamePath(path, current));
        foreach (var version in versions)
            Assert.True(File.Exists(Path.Combine(version, Exe)), "version lost: " + version);
    }

    [Fact]
    public void InstallRecoversSwitchInterruptedAfterWritingPendingState()
    {
        var (a, b) = InterruptedSwitch(Interruption.StateWritten);
        var checkedPaths = new List<string>();

        var result = Recording(checkedPaths).Install(Source("c", "2.12.0.0", "C"));

        Assert.True(result.Activated);
        Assert.True(SamePath(a, result.PreviousDirectory), "rolled back to A before installing C");
        AssertRecovered(result.VersionDirectory, a, checkedPaths, a, b, result.VersionDirectory);
    }

    [Fact]
    public void RollbackRecoversSwitchInterruptedAfterCreatingPendingJunction()
    {
        var (a, b) = InterruptedSwitch(Interruption.PendingLinkCreated);
        var checkedPaths = new List<string>();

        Assert.True(Recording(checkedPaths).Rollback());

        // Rolled back to A with B as its rollback slot, then the rollback switched to B.
        AssertRecovered(b, a, checkedPaths, a, b);
    }

    [Fact]
    public void PruneRecoversSwitchInterruptedAfterDeletingOldJunction()
    {
        var (a, b) = InterruptedSwitch(Interruption.OldLinkDeleted);
        var checkedPaths = new List<string>();

        var removed = Recording(checkedPaths).Prune(_ => true);

        Assert.Empty(removed);
        AssertRecovered(b, a, checkedPaths, a, b);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecoveryReturnsToCommittedVersionWhenTheSwitchTargetFailsItsHealthCheck(bool renamed)
    {
        var (a, b) = InterruptedSwitch(renamed ? Interruption.Renamed : Interruption.OldLinkDeleted);
        var checkedPaths = new List<string>();
        var store = new ServerVersionStore(_root, exe =>
        {
            var directory = Path.GetDirectoryName(exe)!;
            checkedPaths.Add(directory);
            return !SamePath(directory, b);
        });

        Assert.Empty(store.Prune(_ => true));

        AssertRecovered(a, b, checkedPaths, a, b);
    }

    [Fact]
    public void RecoveryDoesNotFinishASwitchToATreeThatNoLongerMatchesItsName()
    {
        var (a, b) = InterruptedSwitch(Interruption.OldLinkDeleted);
        // Outside the main dll, so only the whole-tree version name catches it.
        File.AppendAllText(Path.Combine(b, "runtimes", "native.dll"), " changed");
        var checkedPaths = new List<string>();

        Assert.Empty(Recording(checkedPaths).Prune(_ => true));

        AssertRecovered(a, b, checkedPaths, a, b);
    }

    [Fact]
    public void RecoveryDiscardsPendingStateTornWhileBeingWritten()
    {
        var (a, b) = InterruptedSwitch(Interruption.StateWritten);
        File.WriteAllText(StatePath + ".next", "{\"Current\":\"" + b[..5]);
        var checkedPaths = new List<string>();

        Assert.Empty(Recording(checkedPaths).Prune(_ => true));

        AssertRecovered(a, b, checkedPaths, a, b);
    }

    [Fact]
    public void FirstInstallRecoversPendingStateTornWhileBeingWritten()
    {
        Directory.CreateDirectory(Path.Combine(_root, "versions"));
        File.WriteAllText(StatePath + ".next", "{\"Current\":");
        var checkedPaths = new List<string>();

        var result = Recording(checkedPaths).Install(Source("c", "2.12.0.0", "C"));

        Assert.True(result.Activated);
        AssertRecovered(result.VersionDirectory, null, checkedPaths, result.VersionDirectory);
    }

    [Fact]
    public void FirstInstallRollsBackAnUnhealthySwitchTargetAndInstallsTheNewSource()
    {
        var b = Store().Install(Source("b", "2.11.0.0", "B")).VersionDirectory;
        Directory.Delete(Link, recursive: false);
        File.Move(StatePath, StatePath + ".next");
        Junction(Link + ".next", b);
        var checkedPaths = new List<string>();
        var store = new ServerVersionStore(_root, exe =>
        {
            var directory = Path.GetDirectoryName(exe)!;
            checkedPaths.Add(directory);
            return !SamePath(directory, b);
        });

        var result = store.Install(Source("c", "2.12.0.0", "C"));

        Assert.True(result.Activated);
        AssertRecovered(result.VersionDirectory, null, checkedPaths, b, result.VersionDirectory);
    }

    [Fact]
    public void InstallRecoversSwitchInterruptedAfterRenamingPendingJunction()
    {
        var (a, b) = InterruptedSwitch(Interruption.Renamed);
        var checkedPaths = new List<string>();

        var result = Recording(checkedPaths).Install(Source("c", "2.12.0.0", "C"));

        Assert.True(result.Activated);
        Assert.True(SamePath(b, result.PreviousDirectory), "finished the switch to B before installing C");
        AssertRecovered(result.VersionDirectory, b, checkedPaths, a, b, result.VersionDirectory);
    }

    // Issue #244 named a version "<version>-<first 8 hex of SHA-256 of NavisHelper.McpServer.dll>".
    private static string DllSha8(string directory) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(directory, Dll))))[..8].ToLowerInvariant();

    private ServerVersionStore FailingFor(string unhealthy, List<string> healthChecked) => new(_root, exe =>
    {
        var directory = Path.GetDirectoryName(exe)!;
        healthChecked.Add(directory);
        return !SamePath(directory, unhealthy);
    });

    // Issue #257, acceptance 1: the step-3 rollback may return to a version stored under the legacy name.
    [Fact]
    public void Step3RecoveryRollsBackToAHealthyLegacyNamedVersion()
    {
        var (a, b) = InterruptedSwitch(Interruption.OldLinkDeleted, legacyA: true);
        var checkedPaths = new List<string>();

        Assert.Empty(FailingFor(b, checkedPaths).Prune(_ => true));

        AssertRecovered(a, b, checkedPaths, a, b);
    }

    // Issue #257, acceptance 2: steps 2 and 4 keep or fall back to the committed legacy-named version.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Step2Or4RecoveryKeepsAHealthyLegacyNamedCommittedVersion(bool renamed)
    {
        var (a, b) = InterruptedSwitch(renamed ? Interruption.Renamed : Interruption.PendingLinkCreated, legacyA: true);
        var checkedPaths = new List<string>();

        Assert.Empty(FailingFor(b, checkedPaths).Prune(_ => true));

        AssertRecovered(a, b, checkedPaths, a, b);
    }

    // Issue #257, acceptance 3: a legacy name vouches for the main dll, so an altered dll is rejected.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecoveryRejectsALegacyNamedVersionWhoseServerDllChanged(bool renamed)
    {
        var (a, b) = InterruptedSwitch(renamed ? Interruption.Renamed : Interruption.OldLinkDeleted, legacyA: true);
        File.AppendAllText(Path.Combine(a, Dll), " changed");
        var checkedPaths = new List<string>();

        Assert.ThrowsAny<IOException>(() => FailingFor(b, checkedPaths).Prune(_ => true));
        Assert.DoesNotContain(checkedPaths, path => SamePath(path, a));
    }

    // Issue #257, acceptance 4: a tree-hash name still vouches for every file, not only the main dll.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecoveryRejectsATreeHashNamedFallbackWhoseOtherFileChanged(bool renamed)
    {
        var (a, b) = InterruptedSwitch(renamed ? Interruption.Renamed : Interruption.OldLinkDeleted);
        File.AppendAllText(Path.Combine(a, "runtimes", "native.dll"), " changed");
        var checkedPaths = new List<string>();

        Assert.ThrowsAny<IOException>(() => FailingFor(b, checkedPaths).Prune(_ => true));
        Assert.DoesNotContain(checkedPaths, path => SamePath(path, a));
    }

    // Issue #257, acceptance 5: Install neither reuses nor creates a legacy-named directory.
    [Fact]
    public void InstallNeverReusesOrCreatesALegacyNamedDirectory()
    {
        var source = Source("a", "2.10.0.0", "A");
        var legacy = Path.Combine(_root, "versions", "2.10.0.0-" + DllSha8(source));
        CopyDirectory(source, legacy);
        File.WriteAllText(Path.Combine(legacy, "runtimes", "native.dll"), "stale");

        var result = Store().Install(source);

        var expected = Path.Combine(_root, "versions", "2.10.0.0-" + TreeSha8(source));
        Assert.True(result.Activated);
        Assert.Equal(expected, result.VersionDirectory.TrimEnd('\\'));
        Assert.Equal(expected, Target);
        Assert.Equal("stale", File.ReadAllText(Path.Combine(legacy, "runtimes", "native.dll")));
        Assert.Equal(new[] { expected, legacy }.Order(StringComparer.OrdinalIgnoreCase),
            Directory.GetDirectories(Path.Combine(_root, "versions")).Order(StringComparer.OrdinalIgnoreCase));
    }

    private static void Junction(string link, string target)
    {
        var start = new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
        };
        using var process = Process.Start(start)!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private static void CopyDirectory(string source, string destination)
    {
        foreach (var directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(directory.Replace(source, destination));
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, file.Replace(source, destination));
    }
}
