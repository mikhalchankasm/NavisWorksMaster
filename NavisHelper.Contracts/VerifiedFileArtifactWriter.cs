using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace NavisHelper.Agent.Contracts
{
    public sealed class VerifiedFileArtifact
    {
        public string OutputPath { get; set; }
        public long BytesWritten { get; set; }
        public string Sha256 { get; set; }
    }

    public static class VerifiedFileArtifactWriter
    {
        public static VerifiedFileArtifact WriteUtf8(string absolutePath, string content, bool overwriteExisting)
        {
            return WriteUtf8(absolutePath, content, overwriteExisting, null, null);
        }

        internal static VerifiedFileArtifact WriteUtf8(
            string absolutePath,
            string content,
            bool overwriteExisting,
            Action<string> beforeVerify,
            Action<string> deleteBackup)
        {
            if (string.IsNullOrWhiteSpace(absolutePath))
                throw new ArgumentException("An absolute output path is required.", nameof(absolutePath));
            if (!Path.IsPathRooted(absolutePath))
                throw new ArgumentException("outputPath must be absolute.", nameof(absolutePath));

            var path = Path.GetFullPath(absolutePath);
            var partialPath = path + ".partial." + Guid.NewGuid().ToString("N") + ".tmp";
            var ownsPartial = false;
            string backupPath = null;
            var replacedExisting = false;
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);
            if (File.Exists(path) && !overwriteExisting)
                throw new IOException("Output file already exists: " + path);

            VerifiedFileArtifact artifact;
            try
            {
                var bytes = new UTF8Encoding(false).GetBytes(content ?? string.Empty);
                var expectedHash = ComputeSha256(bytes);
                using (var stream = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    ownsPartial = true;
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }

                if (beforeVerify != null)
                    beforeVerify(partialPath);

                var partialInfo = new FileInfo(partialPath);
                if (!partialInfo.Exists || partialInfo.Length != bytes.LongLength)
                    throw new IOException("Output artifact verification failed for " + path + ".");
                byte[] actualHash;
                using (var read = new FileStream(partialPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    actualHash = ComputeSha256(read);
                if (!actualHash.SequenceEqual(expectedHash))
                    throw new IOException("Output artifact hash verification failed for " + path + ".");

                if (File.Exists(path))
                {
                    if (!overwriteExisting)
                        throw new IOException("Output file appeared during write and overwriteExisting=false: " + path);
                    backupPath = path + ".backup." + Guid.NewGuid().ToString("N") + ".tmp";
                    File.Replace(partialPath, path, backupPath);
                    replacedExisting = true;
                }
                else
                {
                    File.Move(partialPath, path);
                }
                ownsPartial = false;

                artifact = new VerifiedFileArtifact
                {
                    OutputPath = path,
                    BytesWritten = partialInfo.Length,
                    Sha256 = ToHex(actualHash),
                };
            }
            catch (Exception writeError)
            {
                if (ownsPartial)
                    TryDelete(partialPath);
                if (replacedExisting && !string.IsNullOrWhiteSpace(backupPath) && File.Exists(backupPath))
                {
                    try
                    {
                        if (File.Exists(path))
                            File.Replace(backupPath, path, null);
                        else
                            File.Move(backupPath, path);
                    }
                    catch (Exception restoreError)
                    {
                        throw new IOException("Artifact write/verification failed and the original could not be restored. Recovery backup remains at '" + backupPath + "': " + restoreError.Message, writeError);
                    }
                }
                throw;
            }

            if (!string.IsNullOrWhiteSpace(backupPath))
                TryDelete(backupPath, deleteBackup);

            return artifact;
        }

        private static byte[] ComputeSha256(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return sha.ComputeHash(bytes);
        }

        private static byte[] ComputeSha256(Stream stream)
        {
            using (var sha = SHA256.Create())
                return sha.ComputeHash(stream);
        }

        private static string ToHex(byte[] bytes)
        {
            var builder = new StringBuilder((bytes == null ? 0 : bytes.Length) * 2);
            if (bytes != null)
            {
                foreach (var value in bytes)
                    builder.Append(value.ToString("x2"));
            }
            return builder.ToString();
        }

        private static void TryDelete(string path, Action<string> deleteAction = null)
        {
            try
            {
                if (File.Exists(path))
                {
                    if (deleteAction != null)
                        deleteAction(path);
                    else
                        File.Delete(path);
                }
            }
            catch
            {
            }
        }
    }
}
