using System;
using System.IO;
using System.Text;

namespace NavisHelper.Agent.Contracts
{
    public static class AtomicExport
    {
        public static void WriteText(string path, bool overwrite, string text)
        {
            Write(path, overwrite, stream =>
            {
                using (var writer = new StreamWriter(stream, new UTF8Encoding(true), 4096, true))
                    writer.Write(text);
            });
        }

        public static void Write(string path, bool overwrite, Action<Stream> serialize)
        {
            if (serialize == null) throw new ArgumentNullException(nameof(serialize));
            var target = Path.GetFullPath(path);
            var staged = Path.Combine(Path.GetDirectoryName(target), Path.GetRandomFileName());
            var owned = false;
            try
            {
                using (var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    owned = true;
                    serialize(stream);
                    stream.Flush(true);
                }
                // File.Move refuses a target that appeared during serialization.
                if (overwrite && File.Exists(target))
                    Replace(staged, target);
                else
                    File.Move(staged, target);
                owned = false;
            }
            finally
            {
                if (owned) TryDelete(staged);
            }
        }

        private static void Replace(string staged, string target)
        {
            // Windows ReplaceFile can remove the old name before a failed rename.
            // Request a backup even though the successful operation does not need one.
            var backup = staged + ".bak";
            try
            {
                File.Replace(staged, target, backup);
            }
            catch (IOException)
            {
                if (File.Exists(backup) && !File.Exists(target))
                {
                    try { File.Move(backup, target); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        throw new IOException("Could not restore the previous export. Backup retained at " + backup, ex);
                    }
                }
                throw;
            }
            TryDelete(backup);
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
