using System;
using System.IO;
using System.Text;

namespace NavisHelper.Core
{
    internal sealed class ProtectedModeSettingsStore
    {
        internal ProtectedModeSettingsStore(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("A settings file path is required.", nameof(filePath));
            FilePath = filePath;
        }

        internal string FilePath { get; }

        internal static ProtectedModeSettingsStore CreateDefault()
        {
            return new ProtectedModeSettingsStore(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "NavisHelper", "protected_mode.ini"));
        }

        internal bool ReadEnabled()
        {
            if (TryReadSettingsFile(out var enabled))
                return enabled;

            if (HasUnrecoveredBackup())
            {
                Logger.Warn(
                    "Protected mode settings file is missing while a replace backup exists; keeping protected mode enabled: " + FilePath,
                    "ProtectedMode");
                return true;
            }

            // Re-check once in case a concurrent replace restored the target between FileNotFound and backup scan.
            return TryReadSettingsFile(out enabled) && enabled;
        }

        private bool TryReadSettingsFile(out bool enabled)
        {
            try
            {
                var content = File.ReadAllText(FilePath).Trim();
                if (string.Equals(content, "Enabled=true", StringComparison.OrdinalIgnoreCase)) { enabled = true; return true; }
                if (string.Equals(content, "Enabled=false", StringComparison.OrdinalIgnoreCase)) { enabled = false; return true; }
                Logger.Warn("Protected mode settings file contains unexpected content; keeping protected mode enabled: " + FilePath, "ProtectedMode");
                enabled = true;
                return true;
            }
            catch (FileNotFoundException) { enabled = false; return false; }
            catch (DirectoryNotFoundException) { enabled = false; return true; }
            catch (Exception ex)
            {
                Logger.Warn("Failed to read protected mode settings; keeping protected mode enabled: " + ex.Message, "ProtectedMode");
                enabled = true;
                return true;
            }
        }

        private bool HasUnrecoveredBackup()
        {
            try
            {
                var fullPath = Path.GetFullPath(FilePath);
                var directory = Path.GetDirectoryName(fullPath);
                if (string.IsNullOrEmpty(directory)) return false;
                return Directory.GetFiles(directory, Path.GetFileName(fullPath) + ".backup.*.tmp").Length > 0;
            }
            catch (DirectoryNotFoundException) { return false; }
            catch (Exception ex)
            {
                Logger.Warn("Failed to inspect protected mode settings backups; keeping protected mode enabled: " + ex.Message, "ProtectedMode");
                return true;
            }
        }

        internal bool TryWriteEnabled(bool enabled)
        {
            string tempPath = null;
            try
            {
                var fullPath = Path.GetFullPath(FilePath);
                var directory = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                tempPath = Path.Combine(
                    directory ?? string.Empty,
                    Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
                var payload = new UTF8Encoding(false).GetBytes(
                    (enabled ? "Enabled=true" : "Enabled=false") + Environment.NewLine);
                using (var stream = new FileStream(
                    tempPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    4096,
                    FileOptions.WriteThrough))
                {
                    stream.Write(payload, 0, payload.Length);
                    stream.Flush(true);
                }

                ReplaceAtomically(tempPath, fullPath);
                tempPath = null;
                return true;
            }
            catch (Exception ex)
            {
                Logger.Warn("Failed to write protected mode settings: " + ex.Message, "ProtectedMode");
                return false;
            }
            finally
            {
                if (tempPath != null)
                    TryDeleteTempFile(tempPath);
            }
        }

        private static void ReplaceAtomically(string tempPath, string targetPath)
        {
            if (File.Exists(targetPath) && TryReplaceWithBackup(tempPath, targetPath))
                return;

            try
            {
                File.Move(tempPath, targetPath);
            }
            catch (IOException) when (File.Exists(targetPath))
            {
                if (!TryReplaceWithBackup(tempPath, targetPath))
                    File.Move(tempPath, targetPath);
            }
        }

        private static bool TryReplaceWithBackup(string tempPath, string targetPath)
        {
            var backupPath = targetPath + ".backup." + Guid.NewGuid().ToString("N") + ".tmp";
            var replaced = false;
            try
            {
                File.Replace(tempPath, targetPath, backupPath, true);
                replaced = true;
                return true;
            }
            catch (FileNotFoundException) when (!File.Exists(targetPath) && !File.Exists(backupPath))
            {
                // Target disappeared concurrently before ReplaceFile moved it to backup; fall through to atomic move.
                return false;
            }
            catch
            {
                if (File.Exists(backupPath) && !File.Exists(targetPath))
                {
                    try
                    {
                        File.Move(backupPath, targetPath);
                    }
                    catch (Exception restoreEx)
                    {
                        Logger.Warn(
                            "Failed to restore protected mode settings backup after replace error: " + restoreEx.Message,
                            "ProtectedMode");
                    }
                }

                throw;
            }
            finally
            {
                if (replaced || File.Exists(targetPath))
                    TryDeleteTempFile(backupPath);
            }
        }

        private static void TryDeleteTempFile(string tempPath)
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (Exception ex)
            {
                Logger.Warn("Failed to delete temporary protected mode settings file: " + ex.Message, "ProtectedMode");
            }
        }
    }
}
