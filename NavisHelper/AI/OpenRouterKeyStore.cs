using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.AI
{
    internal interface IEnvironmentVariableAccessor
    {
        string Get(string name, EnvironmentVariableTarget target);
        void Set(string name, string value, EnvironmentVariableTarget target);
    }

    internal sealed class SystemEnvironmentVariableAccessor :
        IEnvironmentVariableAccessor
    {
        public string Get(string name, EnvironmentVariableTarget target)
        {
            return Environment.GetEnvironmentVariable(name, target);
        }

        public void Set(
            string name,
            string value,
            EnvironmentVariableTarget target)
        {
            if (value != null)
                throw new InvalidOperationException();
            Environment.SetEnvironmentVariable(name, value, target);
        }
    }

    // User and Process are logical slots. Only explicit disconnect can modify
    // the legacy environment, never validation, persistence or rollback.
    internal sealed class ProtectedKeyStorage : IEnvironmentVariableAccessor
    {
        private readonly string _path;
        private readonly IEnvironmentVariableAccessor _legacy;
        private string _session;

        internal ProtectedKeyStorage(string path, IEnvironmentVariableAccessor legacy)
        {
            _path = path;
            _legacy = legacy;
        }

        public string Get(string name, EnvironmentVariableTarget target)
        {
            if (target == EnvironmentVariableTarget.Process)
                return _session;
            if (target != EnvironmentVariableTarget.User)
                throw new ArgumentOutOfRangeException(nameof(target));
            var encrypted = Capture();
            if (encrypted == null)
                return null;
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) throw new PlatformNotSupportedException();
            var bytes = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(bytes); }
            finally { Array.Clear(bytes, 0, bytes.Length); }
        }

        public void Set(string name, string value, EnvironmentVariableTarget target)
        {
            if (target == EnvironmentVariableTarget.Process)
            {
                _session = value;
                return;
            }
            if (target != EnvironmentVariableTarget.User)
                throw new ArgumentOutOfRangeException(nameof(target));
            if (value == null)
            {
                Restore(null);
                return;
            }

            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) throw new PlatformNotSupportedException();
            var bytes = Encoding.UTF8.GetBytes(value);
            byte[] encrypted;
            try { encrypted = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser); }
            finally { Array.Clear(bytes, 0, bytes.Length); }
            Restore(encrypted);
        }

        internal byte[] Capture()
        {
            RequireAbsolutePath();
            try { return File.ReadAllBytes(_path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        internal void Restore(byte[] encrypted)
        {
            RequireAbsolutePath();
            if (encrypted == null)
            {
                try { File.Delete(_path); }
                catch (DirectoryNotFoundException) { return; }
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            AtomicExport.Write(_path, true, stream => stream.Write(encrypted, 0, encrypted.Length));
        }

        private bool IsAbsolute => Path.IsPathRooted(_path) && Path.GetPathRoot(_path).Length >= 3;

        private void RequireAbsolutePath()
        {
            if (!IsAbsolute)
                throw new InvalidOperationException();
        }

        // Keep the snapshot, write and possible rollback exclusive across
        // Navisworks sessions. A competing mutation fails without waiting.
        internal FileStream AcquireProfileLock()
        {
            RequireAbsolutePath();
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            return new FileStream(_path + ".lock", FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }

        internal bool HasStoredKey => IsAbsolute && File.Exists(_path);

        internal string ReadActiveKey(string name)
        {
            // Do not revive a stale environment key after a decryption failure.
            using (AcquireProfileLock())
            {
                var stored = Get(name, EnvironmentVariableTarget.User);
                if (stored != null)
                    return stored;
                var process = _legacy.Get(name, EnvironmentVariableTarget.Process);
                return string.IsNullOrWhiteSpace(process)
                    ? _legacy.Get(name, EnvironmentVariableTarget.User)
                    : process;
            }
        }

        internal bool ClearLegacy(string name)
        {
            foreach (var target in new[] { EnvironmentVariableTarget.User, EnvironmentVariableTarget.Process })
            {
                try
                {
                    if (_legacy.Get(name, target) != null)
                        _legacy.Set(name, null, target);
                    if (_legacy.Get(name, target) != null) return false;
                }
                catch { return false; }
            }
            return true;
        }
    }

    internal sealed class KeyStoreMutationResult
    {
        internal KeyStoreMutationResult(
            bool isSuccess,
            bool hasUserValue,
            bool hasProcessValue,
            bool hasRuntimeValue,
            bool generationMatched,
            int generation)
        {
            IsSuccess = isSuccess;
            HasUserValue = hasUserValue;
            HasProcessValue = hasProcessValue;
            HasRuntimeValue = hasRuntimeValue;
            GenerationMatched = generationMatched;
            Generation = generation;
        }

        internal bool IsSuccess { get; }
        internal bool HasUserValue { get; }
        internal bool HasProcessValue { get; }
        internal bool HasRuntimeValue { get; }
        internal bool GenerationMatched { get; }
        internal int Generation { get; }
        internal bool HasAnyValue =>
            HasUserValue || HasProcessValue || HasRuntimeValue;
        internal bool IsFullyConnected =>
            HasUserValue && HasProcessValue && HasRuntimeValue;
        internal bool IsFullyDisconnected => IsSuccess && !HasAnyValue;
    }

    internal sealed class OpenRouterKeySnapshot
    {
        internal OpenRouterKeySnapshot(string key, int generation)
        {
            Key = key;
            Generation = generation;
        }

        internal string Key { get; }
        internal int Generation { get; }
    }

    internal sealed class OpenRouterKeyStore
    {
        internal const string EnvironmentVariableName = "OPEN_ROUTER_NW_KEY";

        private static readonly Lazy<OpenRouterKeyStore> LazyCurrent =
            new Lazy<OpenRouterKeyStore>(
                () => new OpenRouterKeyStore(
                    new ProtectedKeyStorage(
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                            Environment.SpecialFolderOption.DoNotVerify), "NavisHelper", "Settings", "openrouter.key"),
                        new SystemEnvironmentVariableAccessor())));

        private readonly object _sync = new object();
        private readonly IEnvironmentVariableAccessor _environment;
        private string _runtimeKey;
        private int _generation;

        internal OpenRouterKeyStore(IEnvironmentVariableAccessor environment)
        {
            _environment = environment ??
                           throw new ArgumentNullException(nameof(environment));
        }

        internal static OpenRouterKeyStore Current => LazyCurrent.Value;

        internal int Generation
        {
            get
            {
                lock (_sync)
                    return _generation;
            }
        }

        internal bool HasKey => !string.IsNullOrWhiteSpace(GetKey());

        internal string GetKey()
        {
            lock (_sync)
                return GetKeyUnsafe();
        }

        internal OpenRouterKeySnapshot Capture()
        {
            lock (_sync)
                return new OpenRouterKeySnapshot(GetKeyUnsafe(), _generation);
        }

        internal KeyStoreMutationResult TryActivateExistingKey(
            string validatedKey,
            int expectedGeneration)
        {
            return ActivateExistingKey(
                validatedKey,
                expectedGeneration,
                CancellationToken.None);
        }

        internal KeyStoreMutationResult TryActivateExistingKey(
            string validatedKey,
            int expectedGeneration,
            CancellationToken cancellationToken)
        {
            return ActivateExistingKey(
                validatedKey,
                expectedGeneration,
                cancellationToken);
        }

        private KeyStoreMutationResult ActivateExistingKey(
            string validatedKey,
            int? expectedGeneration,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (string.IsNullOrWhiteSpace(validatedKey))
                return CurrentState(false);

            lock (_sync)
            {
                if (expectedGeneration.HasValue &&
                    expectedGeneration.Value != _generation)
                    return CurrentStateUnsafe(false, false);
                var previousProcess = Read(EnvironmentVariableTarget.Process);
                var previousRuntime = _runtimeKey;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    _environment.Set(
                        EnvironmentVariableName,
                        validatedKey,
                        EnvironmentVariableTarget.Process);
                    cancellationToken.ThrowIfCancellationRequested();
                    _runtimeKey = validatedKey;
                    _generation++;
                    return CurrentStateUnsafe(true);
                }
                catch
                {
                    TrySet(previousProcess, EnvironmentVariableTarget.Process);
                    _runtimeKey = previousRuntime;
                    return CurrentStateUnsafe(false);
                }
            }
        }

        internal KeyStoreMutationResult SaveValidatedKey(string validatedKey)
        {
            return SaveValidatedKey(validatedKey, null);
        }

        internal KeyStoreMutationResult TrySaveValidatedKey(
            string validatedKey,
            int expectedGeneration)
        {
            return SaveValidatedKey(
                validatedKey,
                expectedGeneration,
                CancellationToken.None);
        }

        internal KeyStoreMutationResult TrySaveValidatedKey(
            string validatedKey,
            int expectedGeneration,
            CancellationToken cancellationToken)
        {
            return SaveValidatedKey(
                validatedKey,
                expectedGeneration,
                cancellationToken);
        }

        private KeyStoreMutationResult SaveValidatedKey(
            string validatedKey,
            int? expectedGeneration,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (string.IsNullOrWhiteSpace(validatedKey))
                return CurrentState(false);

            lock (_sync)
            {
                if (expectedGeneration.HasValue &&
                    expectedGeneration.Value != _generation)
                    return CurrentStateUnsafe(false, false);
                string previousUser = null;
                var storage = _environment as ProtectedKeyStorage;
                byte[] previousBytes = null;
                FileStream writeLock = null;
                var userWritten = false;
                var previousProcess = Read(EnvironmentVariableTarget.Process);
                var previousRuntime = _runtimeKey;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // Preserve even an unreadable DPAPI blob on cancellation. An
                    // explicit validated connection can replace a damaged key.
                    if (storage != null)
                    {
                        writeLock = storage.AcquireProfileLock();
                        previousBytes = storage.Capture();
                    }
                    else
                        previousUser = _environment.Get(EnvironmentVariableName, EnvironmentVariableTarget.User);
                    cancellationToken.ThrowIfCancellationRequested();
                    _environment.Set(
                        EnvironmentVariableName,
                        validatedKey,
                        EnvironmentVariableTarget.User);
                    userWritten = true;
                    cancellationToken.ThrowIfCancellationRequested();
                    _environment.Set(
                        EnvironmentVariableName,
                        validatedKey,
                        EnvironmentVariableTarget.Process);
                    cancellationToken.ThrowIfCancellationRequested();
                    _runtimeKey = validatedKey;
                    _generation++;
                    return CurrentStateUnsafe(true);
                }
                catch
                {
                    if (userWritten && storage != null)
                    {
                        try { storage.Restore(previousBytes); }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                        {
                            // Invalidate pending checks if the file may have changed.
                            _generation++;
                        }
                    }
                    else if (userWritten)
                        TrySet(previousUser, EnvironmentVariableTarget.User);
                    TrySet(previousProcess, EnvironmentVariableTarget.Process);
                    _runtimeKey = previousRuntime;
                    return CurrentStateUnsafe(false);
                }
                finally { writeLock?.Dispose(); }
            }
        }

        internal KeyStoreMutationResult Disconnect()
        {
            lock (_sync)
            {
                var storage = _environment as ProtectedKeyStorage;
                FileStream writeLock;
                _generation++;
                try { writeLock = storage?.AcquireProfileLock(); }
                catch { return CurrentStateUnsafe(false); }
                using (writeLock)
                {
                    // Preserve the selected account if legacy cleanup fails.
                    if (storage != null && !storage.ClearLegacy(EnvironmentVariableName))
                        return CurrentStateUnsafe(false);
                    return ClearSlotsUnsafe();
                }
            }
        }

        private KeyStoreMutationResult ClearSlotsUnsafe()
        {
            var userDeleted = TrySet(null, EnvironmentVariableTarget.User);
            var processDeleted = TrySet(null, EnvironmentVariableTarget.Process);
            _runtimeKey = null;
            var state = CurrentStateUnsafe(userDeleted && processDeleted);
            return new KeyStoreMutationResult(
                state.IsFullyDisconnected,
                state.HasUserValue,
                state.HasProcessValue,
                state.HasRuntimeValue,
                true,
                _generation);
        }

        private KeyStoreMutationResult CurrentState(bool success)
        {
            lock (_sync)
                return CurrentStateUnsafe(success);
        }

        private KeyStoreMutationResult CurrentStateUnsafe(
            bool success,
            bool generationMatched = true)
        {
            return new KeyStoreMutationResult(
                success,
                _environment is ProtectedKeyStorage storage
                    ? storage.HasStoredKey
                    : !string.IsNullOrWhiteSpace(Read(EnvironmentVariableTarget.User)),
                !string.IsNullOrWhiteSpace(Read(EnvironmentVariableTarget.Process)),
                !string.IsNullOrWhiteSpace(_runtimeKey),
                generationMatched,
                _generation);
        }

        private string Read(EnvironmentVariableTarget target)
        {
            try
            {
                return _environment.Get(EnvironmentVariableName, target);
            }
            catch
            {
                return null;
            }
        }

        private string GetKeyUnsafe()
        {
            if (!string.IsNullOrWhiteSpace(_runtimeKey))
                return _runtimeKey;

            if (_environment is ProtectedKeyStorage storage)
            {
                try { return storage.ReadActiveKey(EnvironmentVariableName); }
                catch { return null; }
            }

            var processKey = Read(EnvironmentVariableTarget.Process);
            if (!string.IsNullOrWhiteSpace(processKey))
                return processKey;

            return Read(EnvironmentVariableTarget.User);
        }

        private bool TrySet(string value, EnvironmentVariableTarget target)
        {
            try
            {
                _environment.Set(EnvironmentVariableName, value, target);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
