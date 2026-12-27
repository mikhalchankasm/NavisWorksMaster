using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NavisHelper.McpConfigurator;

internal sealed record ServerActivation(bool Activated, string VersionDirectory, string? PreviousDirectory);

internal sealed class ServerVersionStore
{
    private const string Server = "NavisHelper.McpServer";
    private readonly string _root;
    private readonly string _versions;
    private readonly Func<string, bool> _healthCheck;
    private readonly TimeSpan _lockWait;
    private string Link => Path.Combine(_root, "McpServer");
    private string StatePath => Path.Combine(_versions, "state.json");
    private string LegacyIntentPath => Path.Combine(_versions, "legacy-migration.json");
    internal Action? LegacyMigrationCheckpoint { get; set; }
    private sealed record State(string? Current, string? Previous);

    public ServerVersionStore(string installRoot, Func<string, bool> healthCheck)
        : this(installRoot, healthCheck, TimeSpan.FromMinutes(2))
    {
    }

    internal ServerVersionStore(string installRoot, Func<string, bool> healthCheck, TimeSpan lockWait)
    {
        _root = Path.GetFullPath(installRoot);
        _versions = Path.Combine(_root, "versions");
        _healthCheck = healthCheck;
        _lockWait = lockWait;
    }

    public ServerActivation Install(string sourceDirectory)
    {
        using var storeLock = AcquireStoreLock();
        CleanupStagingDirectories();
        RecoverActivation();
        var source = Path.GetFullPath(sourceDirectory);
        if (!File.Exists(Path.Combine(source, Server + ".exe")))
            throw new FileNotFoundException("MCP server executable was not found.", Path.Combine(source, Server + ".exe"));
        var destination = Path.Combine(_versions, VersionName(source));
        if (destination.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The source tree cannot contain the version store.");
        EnsurePlainDirectory(_root);
        EnsurePlainDirectory(_versions);
        var hadVersions = Directory.Exists(_versions);
        State state;
        // An unreadable state only loses the rollback slot; the junction still names the current version.
        try { state = ReadState(); }
        catch (JsonException) { state = new(CurrentTarget(), null); }
        var copy = !Directory.Exists(destination);
        if (!copy)
        {
            try { VerifyVersion(destination); }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                ValidateVersionPath(destination);
                copy = true;
            }
        }
        // A damaged or missing version that is already in use as current or previous; a failed installation
        // must not delete it.
        var repair = copy &&
            (Same(destination, CurrentTarget()) || Same(destination, state.Current) || Same(destination, state.Previous));
        var created = copy && !repair;
        var migrated = false;
        var reusedLegacy = false;
        string? legacy = null;
        string? legacyBackup = null;
        try
        {
            Directory.CreateDirectory(_versions);
            if (copy)
            {
                var staging = destination + ".staging-" + Guid.NewGuid().ToString("N");
                try
                {
                    CopyTree(source, staging);
                    if (!string.Equals(VersionName(staging), Path.GetFileName(destination), StringComparison.Ordinal))
                        throw new IOException("The MCP server source changed during copying; retry installation.");
                    if (repair)
                    {
                        // Clients see the repaired folder at once, so its replacement is checked before the swap.
                        if (!_healthCheck(Path.Combine(staging, Server + ".exe")))
                            return new(false, destination, CurrentTarget() ?? state.Current);
                        ReplaceDamaged(staging, destination);
                    }
                    else
                    {
                        if (Directory.Exists(destination)) DeleteVersion(destination);
                        Directory.Move(staging, destination);
                    }
                }
                finally
                {
                    if (Directory.Exists(staging)) DeleteVersion(staging);
                }
            }
            else
                EnsurePlainDirectory(destination);
            var previous = CurrentTarget() ?? state.Current;
            if (!repair && !_healthCheck(Path.Combine(destination, Server + ".exe")))
            {
                if (created) DeleteVersion(destination);
                RemoveEmptyVersions(hadVersions);
                return new(false, destination, previous);
            }

            // Only once the new server is healthy: a refused or unhealthy install leaves the backup for the next one.
            var recoveredLegacy = RecoverLegacyBackup();
            previous = recoveredLegacy ?? previous;

            if (Directory.Exists(Link) && new DirectoryInfo(Link).LinkTarget == null)
            {
                legacy = Path.Combine(_versions, VersionName(Link));
                reusedLegacy = Directory.Exists(legacy);
                if (reusedLegacy)
                {
                    VerifyVersion(legacy);
                    legacyBackup = Link + ".legacy-" + Guid.NewGuid().ToString("N");
                }
                WriteLegacyIntent(legacy);
                try
                {
                    Directory.Move(Link, legacyBackup ?? legacy);
                }
                catch (IOException ex)
                {
                    throw new IOException("Close MCP clients before migrating the legacy MCP server directory.", ex);
                }
                migrated = true;
                previous = legacy;
                LegacyMigrationCheckpoint?.Invoke();
            }

            // Reinstalling the active version must preserve the rollback slot.
            var rollback = recoveredLegacy != null && !Same(recoveredLegacy, destination) ? recoveredLegacy
                : Same(previous, destination) ? state.Previous : previous;
            var next = new State(destination, rollback);
            Activate(next);
            // Activation is committed; cleanup failure must not undo a successful switch.
            TryRemoveLegacyIntent();
            if (legacyBackup != null)
            {
                // Activation is committed; a locked backup may remain for later cleanup.
                try { DeleteTree(legacyBackup); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return new(true, destination, next.Previous);
        }
        catch
        {
            if (migrated && legacy != null)
            {
                DeleteJunction(Link);
                Directory.Move(legacyBackup ?? legacy, Link);
                TryRemoveLegacyIntent();
            }
            if (created && Directory.Exists(destination) && !Same(CurrentTarget(), destination))
                DeleteVersion(destination);
            RemoveEmptyVersions(hadVersions);
            throw;
        }
    }

    // The junction keeps its target, so only the content changes. Windows refuses to rename a folder whose
    // files a running server holds open; then nothing has changed yet. An interruption between the two moves
    // leaves the version missing, and the next installation copies it again and removes the damaged copy.
    private void ReplaceDamaged(string staging, string destination)
    {
        if (!Directory.Exists(destination))
        {
            Directory.Move(staging, destination);
            return;
        }
        var damaged = destination + ".staging-damaged-" + Guid.NewGuid().ToString("N");
        try { Directory.Move(destination, damaged); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException("The installed MCP server files are damaged and could not be replaced. " +
                "Close MCP clients and run the installation again. " + ex.Message, ex);
        }
        try { Directory.Move(staging, destination); }
        catch
        {
            Directory.Move(damaged, destination);
            throw;
        }
        try { DeleteVersion(damaged); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private FileStream AcquireStoreLock()
    {
        EnsurePlainDirectory(_root);
        Directory.CreateDirectory(_root);
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(Path.Combine(_root, "versions.lock"), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when (IsLockContention(ex))
            {
                var remaining = _lockWait - elapsed.Elapsed;
                if (remaining <= TimeSpan.Zero)
                    throw new IOException("Another NavisHelper installation is running; could not acquire the version store lock.", ex);
                Thread.Sleep(remaining < TimeSpan.FromMilliseconds(50) ? remaining : TimeSpan.FromMilliseconds(50));
            }
        }
    }

    // Only another holder is worth waiting for; a full disk or a denied path fails at once with its own message.
    private static bool IsLockContention(IOException ex)
    {
        var code = ex.HResult & 0xFFFF;
        return code == 32 || code == 33;
    }

    private string? RecoverLegacyBackup()
    {
        EnsurePlainDirectory(_root);
        EnsurePlainDirectory(_versions);
        var committed = new DirectoryInfo(Link).LinkTarget != null;
        if (!committed && Directory.Exists(Link)) return null;
        if (committed) TryRemoveLegacyIntent();
        var intent = committed ? null : ReadLegacyIntent();
        if (intent != null && TryVerifyLegacyVersion(intent))
        {
            LegacyMigrationCheckpoint?.Invoke();
            return intent;
        }
        foreach (var backup in Directory.GetDirectories(_root, "McpServer.legacy-*").Order(StringComparer.OrdinalIgnoreCase))
        {
            if (committed)
            {
                try
                {
                    EnsurePlainDirectory(backup);
                    DeleteTree(backup);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                continue;
            }

            string previous;
            try
            {
                EnsurePlainDirectory(backup);
                previous = Path.Combine(_versions, VersionName(backup));
            }
            catch (Exception ex) when (intent != null && (ex is IOException or InvalidDataException or JsonException))
            {
                continue;
            }
            if (intent != null && !Same(previous, intent)) continue;
            Directory.CreateDirectory(_versions);
            WriteLegacyIntent(previous);
            if (Directory.Exists(previous))
            {
                try { VerifyVersion(previous); }
                catch (Exception ex) when (ex is IOException or InvalidDataException)
                {
                    DeleteVersion(previous);
                    Directory.Move(backup, previous);
                    LegacyMigrationCheckpoint?.Invoke();
                    return previous;
                }
                // The verified version is already in place; a locked backup is removed after a later commit.
                try { DeleteTree(backup); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            else
                Directory.Move(backup, previous);
            LegacyMigrationCheckpoint?.Invoke();
            return previous;
        }
        if (intent != null) throw new IOException("The pending legacy MCP server tree is missing or invalid.");
        return null;
    }

    private void TryRemoveLegacyIntent()
    {
        try { File.Delete(LegacyIntentPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private bool TryVerifyLegacyVersion(string path)
    {
        if (!Directory.Exists(path)) return false;
        try { VerifyVersion(path); }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { return false; }
        return true;
    }

    private string? ReadLegacyIntent()
    {
        if (new FileInfo(LegacyIntentPath).LinkTarget != null)
            throw new IOException("The legacy MCP migration intent must be a plain file.");
        if (!File.Exists(LegacyIntentPath)) return null;
        var path = JsonSerializer.Deserialize<string>(File.ReadAllText(LegacyIntentPath))
            ?? throw new InvalidDataException("Invalid legacy MCP migration intent.");
        ValidateVersionPath(path);
        return path;
    }

    private void WriteLegacyIntent(string path)
    {
        ValidateVersionPath(path);
        var pending = LegacyIntentPath + ".next";
        if (new FileInfo(pending).LinkTarget != null)
            throw new IOException("The pending legacy MCP migration intent must be a plain file.");
        WriteToDisk(pending, path);
        File.Move(pending, LegacyIntentPath, overwrite: true);
    }

    // Flushed before the rename that puts it in effect, so a power loss cannot leave an empty file there.
    private static void WriteToDisk<T>(string path, T value)
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, value);
        file.Flush(flushToDisk: true);
    }

    private void CleanupStagingDirectories()
    {
        try
        {
            EnsurePlainDirectory(_root);
            EnsurePlainDirectory(_versions);
            if (!Directory.Exists(_versions)) return;
            foreach (var staging in Directory.GetDirectories(_versions, "*.staging-*"))
            {
                try { DeleteVersion(staging); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public bool Rollback()
    {
        using var storeLock = AcquireStoreLock();
        RecoverActivation();
        var state = ReadState();
        if (state.Previous == null || !Directory.Exists(state.Previous))
            return false;
        EnsurePlainDirectory(state.Previous);
        if (!_healthCheck(Path.Combine(state.Previous, Server + ".exe")))
            return false;
        Activate(new(state.Previous, CurrentTarget() ?? state.Current));
        return true;
    }

    public IReadOnlyList<string> Prune(Func<string, bool> inUse)
    {
        using var storeLock = AcquireStoreLock();
        RecoverActivation();
        if (!Directory.Exists(_versions)) return Array.Empty<string>();
        var state = ReadState();
        var current = CurrentTarget();
        var legacy = current == null && !Directory.Exists(Link) ? ReadLegacyIntent() : null;
        var deleted = new List<string>();
        foreach (var directory in Directory.GetDirectories(_versions).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            if (Same(directory, current) || Same(directory, state.Current) ||
                Same(directory, state.Previous) || Same(directory, legacy) || inUse(directory)) continue;
            DeleteVersion(directory);
            deleted.Add(directory);
        }
        return deleted;
    }

    private static string VersionName(string directory)
    {
        var hash = TreeHash(directory);
        using var deps = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, Server + ".deps.json")));
        var versions = deps.RootElement.GetProperty("targets").EnumerateObject()
            .SelectMany(target => target.Value.EnumerateObject())
            .Where(entry => entry.Name.StartsWith(Server + "/", StringComparison.Ordinal))
            .Select(entry => entry.Name[(Server.Length + 1)..]).Distinct().ToArray();
        if (versions.Length != 1 || !Version.TryParse(versions[0], out _))
            throw new InvalidDataException("The MCP server dependency manifest must identify one version.");
        return versions[0] + "-" + hash[..8];
    }

    private static string TreeHash(string directory)
    {
        var files = new List<string>();
        CollectFiles(directory);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var relative in files.OrderBy(path => path, StringComparer.Ordinal))
        {
            using var file = File.OpenRead(Path.Combine(directory, relative));
            var fileHash = Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
            digest.AppendData(Encoding.UTF8.GetBytes(relative + "\0" + fileHash + "\n"));
        }
        return Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();

        void CollectFiles(string folder)
        {
            EnsurePlainDirectory(folder);
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Reparse points are not supported in an MCP server tree.");
                if ((attributes & FileAttributes.Directory) != 0) CollectFiles(entry);
                else files.Add(Path.GetRelativePath(directory, entry).Replace(Path.DirectorySeparatorChar, '/'));
            }
        }
    }

    private State ReadState()
    {
        EnsurePlainDirectory(_versions);
        if (!File.Exists(StatePath)) return new(null, null);
        var state = JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath))
            ?? throw new InvalidDataException("Invalid MCP version state.");
        foreach (var path in new[] { state.Current, state.Previous })
            if (path != null) ValidateVersionPath(path);
        return state;
    }

    private string? CurrentTarget()
    {
        var target = new DirectoryInfo(Link).LinkTarget;
        if (target == null) return null;
        var resolved = Path.GetFullPath(target, _root);
        ValidateVersionPath(resolved);
        return resolved;
    }

    private void RecoverActivation()
    {
        var pending = Link + ".next";
        var pendingState = StatePath + ".next";
        var pendingTarget = new DirectoryInfo(pending).LinkTarget;
        var hasPending = Directory.Exists(pending) || File.Exists(pending) || pendingTarget != null;
        var hasPendingState = File.Exists(pendingState) || Directory.Exists(pendingState) ||
            new FileInfo(pendingState).LinkTarget != null;
        if (!hasPending && !hasPendingState) return;

        EnsurePlainDirectory(_root);
        EnsurePlainDirectory(_versions);
        var current = CurrentTarget();
        if ((hasPending && pendingTarget == null) ||
            ((Directory.Exists(Link) || File.Exists(Link)) && current == null) ||
            new FileInfo(pendingState).LinkTarget != null)
            throw new IOException("MCP activation recovery requires junctions and a plain state.json.next.");
        if (pendingTarget != null)
        {
            pendingTarget = Path.GetFullPath(pendingTarget, _root);
            ValidateVersionPath(pendingTarget);
        }
        State? state = null;
        if (hasPendingState)
        {
            try
            {
                state = JsonSerializer.Deserialize<State>(File.ReadAllText(pendingState))
                    ?? throw new InvalidDataException("Invalid MCP version state.");
                foreach (var path in new[] { state.Current, state.Previous })
                    if (path != null) ValidateVersionPath(path);
            }
            catch (JsonException) when (!hasPending)
            {
                // Torn while writing state.json.next (step 1): no junction was touched; discard it.
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException or
                NotSupportedException or UnauthorizedAccessException)
            {
                throw new IOException("Cannot read pending MCP version state.", ex);
            }
        }

        if (current == null && pendingTarget == null && state == null)
        {
            // A first activation torn at step 1 switched nothing.
            File.Delete(pendingState);
            return;
        }

        if (current != null)
        {
            // Steps 1, 2 or 4: keep McpServer; commit the pending state only if McpServer already points at it.
            var commit = state != null && Same(state.Current, current);
            var healthy = Healthy(current);
            if (!healthy && commit && CommittedFallback(current) is { } fallback)
            {
                DeleteJunction(Link);
                CreateJunction(Link, fallback);
                commit = false;
                healthy = true;
            }
            DeleteJunction(pending);
            if (hasPendingState)
            {
                if (commit) File.Move(pendingState, StatePath, overwrite: true);
                else File.Delete(pendingState);
            }
            if (!healthy) throw new IOException("Recovered MCP server failed its health check.");
            return;
        }

        // Step 3: the old junction is gone; finish the switch unless its target fails its health check.
        current = pendingTarget ?? state?.Current
            ?? throw new IOException("Pending MCP activation has no version target.");
        ValidateVersionPath(current);
        if ((state != null && !Same(state.Current, current)) || !Directory.Exists(current))
            throw new IOException("Pending MCP activation does not name one existing version.");
        if (!Healthy(current))
        {
            // Roll back to the committed state; a first activation has none and continues without one.
            var committed = ReadState().Current;
            if (committed != null && Directory.Exists(committed)) CreateJunction(Link, committed);
            DeleteJunction(pending);
            if (hasPendingState) File.Delete(pendingState);
            if (committed != null && !Healthy(committed))
                throw new IOException("Recovered MCP server failed its health check.");
            return;
        }
        if (pendingTarget != null) Directory.Move(pending, Link);
        else CreateJunction(Link, current);
        if (hasPendingState) File.Move(pendingState, StatePath, overwrite: true);
    }

    // A stored tree counts as healthy only if it still matches its version name and passes its check.
    // Recovery also accepts the #244 name (<version>-<sha8 of the server dll>) so it can roll back to a
    // version installed before #253; Install never creates or reuses such a name (VerifyVersion).
    private bool Healthy(string version)
    {
        try
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(version));
            var treeName = VersionName(version);
            if (!string.Equals(treeName, name, StringComparison.Ordinal))
            {
                using var dll = File.OpenRead(Path.Combine(version, Server + ".dll"));
                var hash = Convert.ToHexString(SHA256.HashData(dll))[..8].ToLowerInvariant();
                if (!string.Equals(treeName[..^8] + hash, name, StringComparison.Ordinal))
                    return false;
                // Legacy DLL hash plus health check confirm only an unchanged main DLL and server startup.
                // This rollback compatibility path does not guarantee the integrity of the other files.
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or
            UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException) { return false; }
        return _healthCheck(Path.Combine(version, Server + ".exe"));
    }

    private static void VerifyVersion(string directory)
    {
        try
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(directory));
            if (!string.Equals(VersionName(directory), name, StringComparison.Ordinal))
                throw new IOException("The stored MCP server tree no longer matches its version name.");
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException
                                   or KeyNotFoundException or InvalidOperationException)
        {
            throw new IOException($"Cannot reuse MCP server version directory '{directory}'.", ex);
        }
    }

    // The committed state.json Current, when it differs from the failed target and passes its check.
    private string? CommittedFallback(string failed)
    {
        var committed = ReadState().Current;
        return committed != null && !Same(committed, failed) && Directory.Exists(committed) && Healthy(committed)
            ? committed : null;
    }

    private void Activate(State next)
    {
        ValidateVersionPath(next.Current!);
        var pending = Link + ".next";
        var pendingState = StatePath + ".next";
        var oldTarget = CurrentTarget();
        var removed = false;
        var switched = false;
        if (Directory.Exists(pending) || new DirectoryInfo(pending).LinkTarget != null || File.Exists(pendingState))
            throw new IOException("An unfinished MCP activation exists; inspect McpServer.next and state.json.next.");
        try
        {
            WriteToDisk(pendingState, next);
            CreateJunction(pending, next.Current!);
            if (oldTarget != null)
            {
                DeleteJunction(Link);
                removed = true;
            }
            Directory.Move(pending, Link);
            switched = true;
            File.Move(pendingState, StatePath, overwrite: true);
        }
        catch
        {
            if (switched) DeleteJunction(Link);
            if (removed && oldTarget != null) CreateJunction(Link, oldTarget);
            throw;
        }
        finally
        {
            DeleteJunction(pending);
            if (File.Exists(pendingState)) File.Delete(pendingState);
        }
    }

    private static void CreateJunction(string link, string target)
    {
        // cmd expands these characters even inside quotes; reject them before invoking it.
        if ((link + target).IndexOfAny(['"', '%', '!', '\r', '\n']) >= 0)
            throw new IOException("Unsupported characters in MCP junction paths.");
        var start = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            Arguments = $"/d /v:off /c mklink /J \"{link}\" \"{target}\"",
        };
        using var process = Process.Start(start) ?? throw new IOException("Cannot create MCP junction.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        Task.WhenAll(output, error).GetAwaiter().GetResult();
        if (process.ExitCode != 0) throw new IOException("Cannot create MCP junction: " + error.Result.Trim());
    }

    private static void DeleteJunction(string path)
    {
        if (new DirectoryInfo(path).LinkTarget != null) Directory.Delete(path, recursive: false);
    }

    private void ValidateVersionPath(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!Same(Path.GetDirectoryName(full), _versions))
            throw new InvalidDataException("MCP version path is outside the version store.");
        EnsurePlainDirectory(full);
    }

    private void DeleteVersion(string path)
    {
        ValidateVersionPath(path);
        DeleteTree(path);
    }

    private static void DeleteTree(string path)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.Directory) == 0) File.Delete(entry);
            else if ((attributes & FileAttributes.ReparsePoint) != 0) Directory.Delete(entry, recursive: false);
            else DeleteTree(entry);
        }
        Directory.Delete(path, recursive: false);
    }

    private static void CopyTree(string source, string destination)
    {
        EnsurePlainDirectory(source);
        Directory.CreateDirectory(destination);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Reparse points are not supported in an MCP server source tree.");
            var target = Path.Combine(destination, Path.GetFileName(entry));
            if ((attributes & FileAttributes.Directory) != 0) CopyTree(entry, target);
            else File.Copy(entry, target);
        }
    }

    private static void EnsurePlainDirectory(string path)
    {
        if ((Directory.Exists(path) || new DirectoryInfo(path).LinkTarget != null) &&
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("MCP version directories must not be reparse points.");
    }

    private void RemoveEmptyVersions(bool existed)
    {
        if (!existed && Directory.Exists(_versions) && !Directory.EnumerateFileSystemEntries(_versions).Any())
            Directory.Delete(_versions, recursive: false);
    }

    private static bool Same(string? a, string? b) => a != null && b != null &&
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
}
