using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;

namespace NavisHelper.Agent.Contracts
{
    public static class DwfExport
    {
        public static Action<string> CreateExporter(object document)
        {
            var method = document.GetType().GetMethod("ExportAsDwf", BindingFlags.Instance | BindingFlags.Public,
                null, new[] { typeof(string) }, null);
            if (method == null || method.GetParameters()[0].ParameterType != typeof(string) || method.ReturnType != typeof(void)) return null;
            return path =>
            {
                try { method.Invoke(document, new object[] { path }); }
                catch (TargetInvocationException ex) when (ex.InnerException != null)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                    throw;
                }
            };
        }

        public static SaveDocumentResponse Export(SaveDocumentAsRequest request, string sourcePath, Action<string> export, Func<string, string> inspect = null)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (request.ExportDwf != true || request.EmbedTextures == true || !string.IsNullOrWhiteSpace(request.FileVersion))
                throw new ArgumentException("DWF requires exportDwf=true and does not accept embedTextures or fileVersion.");
            var path = ValidatePath(request.Path);
            if (!string.IsNullOrWhiteSpace(sourcePath) &&
                string.Equals(path, Path.GetFullPath(sourcePath), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("DWF export cannot replace the original source document.");
            var existed = File.Exists(path);
            if (existed && request.Overwrite != true)
                throw new ArgumentException("The target file already exists. Pass overwrite=true to replace it.");
            var original = existed ? inspect?.Invoke(path) : null;
            if (existed && !string.IsNullOrWhiteSpace(sourcePath))
            {
                var source = inspect?.Invoke(sourcePath);
                if (source == null || original == null || source.Split('/')[0] == original.Split('/')[0])
                    throw new ArgumentException("Cannot establish that the destination is distinct from the source document.");
            }
            if (export == null)
                throw new NotSupportedException("This Navisworks version has no public Document.ExportAsDwf(string).");

            var staged = Path.Combine(Path.GetDirectoryName(path), "." + Guid.NewGuid().ToString("N") + ".dwf");
            try
            {
                CheckDeadline();
                try { export(staged); }
                catch (ArgumentException ex) { throw new IOException("The SDK rejected DWF export: " + ex.Message, ex); }
                CheckDeadline();
                using (var input = File.OpenRead(staged))
                {
                    // DWF package header: (DWF Vxx.xx). A ZIP or DWFX alone is not a DWF export.
                    var header = new byte[12];
                    if (input.Length <= header.Length || input.Read(header, 0, header.Length) != header.Length ||
                        System.Text.Encoding.ASCII.GetString(header, 0, 6) != "(DWF V" ||
                        header[6] < '0' || header[6] > '9' || header[7] < '0' || header[7] > '9' ||
                        header[8] != '.' || header[9] < '0' || header[9] > '9' ||
                        header[10] < '0' || header[10] > '9' || header[11] != ')')
                        throw new IOException("The SDK did not produce a nonempty file with a DWF signature.");
                    input.Position = 0;
                    try
                    {
                        using (var archive = new ZipArchive(input, ZipArchiveMode.Read, true))
                        {
                            var manifest = archive.GetEntry("manifest.xml");
                            if (manifest == null || manifest.Length == 0) throw new IOException("Missing DWF manifest.");
                            using (var content = manifest.Open()) content.CopyTo(Stream.Null);
                        }
                    }
                    catch (InvalidDataException ex) { throw new IOException("Incomplete DWF package.", ex); }
                    input.Position = 0;
                    AtomicExport.Write(path, existed, output =>
                    {
                        input.CopyTo(output);
                        if (existed && (inspect == null ? !File.Exists(path) : inspect(path) != original))
                            throw new IOException("The export destination changed during DWF generation.");
                        CheckDeadline();
                    });
                }
                return new SaveDocumentResponse
                {
                    Path = path, Format = "dwf", FileSizeBytes = new FileInfo(path).Length, Overwritten = existed,
                };
            }
            finally
            {
                try { File.Delete(staged); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static string ValidatePath(string path)
        {
            path = path?.Replace('/', Path.DirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) ||
                path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
                throw new ArgumentException("path must be a fully qualified .dwf path.");
            var root = Path.GetPathRoot(path);
            if (root.EndsWith(":", StringComparison.Ordinal) || (Path.DirectorySeparatorChar == '\\' && root.Length < 3))
                throw new ArgumentException("path must be fully qualified.");
            foreach (var part in path.Substring(root.Length).TrimStart('\\', '/').Split(new[] { '\\', '/' }))
            {
                if (part.Length == 0 || part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal) ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.IndexOfAny(new[] { '<', '>', ':', '"', '|', '?', '*' }) >= 0 ||
                    IsReservedName(part))
                    throw new ArgumentException("path contains a malformed component.");
            }
            var fullPath = Path.GetFullPath(path);
            if (!string.Equals(Path.GetExtension(fullPath), ".dwf", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("exportDwf requires a .dwf path; .dwfx is not supported.");
            if (!Directory.Exists(Path.GetDirectoryName(fullPath)))
                throw new ArgumentException("The target directory does not exist.");
            return fullPath;
        }

        private static bool IsReservedName(string part)
        {
            var name = part.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
            return name == "CON" || name == "PRN" || name == "AUX" || name == "NUL" ||
                (name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal)) &&
                    "123456789¹²³".IndexOf(name[3]) >= 0);
        }

        private static void CheckDeadline()
        {
            if (HostRequestDeadline.Current?.ShouldStop == true)
                throw new OperationCanceledException("DWF export stopped before publishing the destination.");
        }
    }
}
