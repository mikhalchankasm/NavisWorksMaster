using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace NavisHelper.Agent.Contracts
{
    public sealed class TimelinerExportRequest
    {
        public string OutputPath { get; set; }
        public bool Apply { get; set; }
        public bool Overwrite { get; set; }
        public string ExpectedSha256 { get; set; }
    }

    public sealed class TimelinerExportResponse
    {
        public bool Available { get; set; }
        public string Reason { get; set; }
        public bool Applied { get; set; }
        public string OutputPath { get; set; }
        public int TaskCount { get; set; }
        public string Sha256 { get; set; }
        public long FileSizeBytes { get; set; }
        public bool Verified { get; set; }
    }

    /// <summary>
    /// CSV policy: UTF-8 with BOM, comma separators, CRLF records (including the last),
    /// fixed property-name headers in the order below, and snapshot preorder without sorting or filtering.
    /// Every non-null field is RFC 4180 quoted; embedded quotes double, CR/LF stay verbatim.
    /// Null is an unquoted empty field; an empty string is quoted empty, preserving both.
    /// Text starting with an apostrophe, TAB/CR/LF, or a formula marker (= + - @) after
    /// whitespace gets one leading apostrophe. Remove exactly that prefix when decoding
    /// quoted text starting with an apostrophe. Numeric columns are never text-escaped:
    /// Depth is invariant decimal, Enabled is lowercase true/false, nullable doubles use
    /// invariant round-trip format. Date strings are preserved exactly as supplied by #1106.
    /// Invalid Unicode, other control characters, nonfinite numbers and incomplete preorder
    /// paths are rejected, subject to the reader's limits. Invalid input/I/O/cancellation
    /// throws; unavailable snapshots return Available=false and never touch the filesystem.
    /// Preview is read-only and Verified=false. Apply requires the exact lowercase SHA-256
    /// of the complete CSV bytes including BOM, and sets Verified only after staged readback.
    /// Fingerprint uses the identical serializer; unavailable snapshots cannot be fingerprinted.
    /// Callers must retain exclusive ownership of the input snapshot for the entire synchronous operation.
    /// Paths must be fully qualified .csv files in existing directories, with no device paths,
    /// traversal components, Windows reserved names, trailing dots/spaces or alternate streams.
    /// Preview may describe an existing destination; only apply enforces Overwrite (default false).
    /// </summary>
    public static class TimelinerCsv
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(true, true);
        private static readonly string[] Headers =
        {
            "IndexPath", "ParentIndexPath", "Depth", "Name", "DisplayId", "SynchronizationId",
            "TaskType", "Status", "Enabled", "PlannedStart", "PlannedEnd", "ActualStart", "ActualEnd",
            "ProgressPercent", "TotalCost"
        };

        public static string Fingerprint(TimelinerSnapshot snapshot)
        {
            int count;
            return Digest(Serialize(snapshot, out count));
        }

        public static TimelinerExportResponse Export(TimelinerSnapshot snapshot, TimelinerExportRequest request)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (request == null) throw new ArgumentNullException(nameof(request));
            // The caller owns the request exclusively during capture, before deadline callbacks or file access.
            var outputPath = request.OutputPath;
            var apply = request.Apply;
            var overwrite = request.Overwrite;
            var expected = request.ExpectedSha256;
            CheckDeadline();
            if (!snapshot.Available)
                return new TimelinerExportResponse { Reason = snapshot.Reason ?? "Timeliner snapshot is unavailable." };

            var path = ValidatePath(outputPath);
            if (apply && (expected == null || expected.Length != 64 ||
                expected.Trim("0123456789abcdef".ToCharArray()).Length != 0))
                throw new ArgumentException("Apply requires a lowercase SHA-256 fingerprint.", nameof(request));
            int count;
            var bytes = Serialize(snapshot, out count);
            var digest = Digest(bytes);
            var response = new TimelinerExportResponse
            {
                Available = true, OutputPath = path, TaskCount = count, Sha256 = digest, FileSizeBytes = bytes.LongLength
            };
            CheckDeadline();
            if (!apply) return response;
            if (!string.Equals(expected, digest, StringComparison.Ordinal))
                throw new InvalidDataException("Timeliner snapshot changed since preview.");
            if (!overwrite && File.Exists(path)) throw new IOException("The CSV destination already exists.");
            CheckDeadline();
            AtomicExport.Write(path, overwrite, stream =>
            {
                for (var offset = 0; offset < bytes.Length; offset += 4096)
                {
                    CheckDeadline();
                    stream.Write(bytes, offset, Math.Min(4096, bytes.Length - offset));
                }
                stream.Flush();
                stream.Position = 0;
                var buffer = new byte[4096];
                var position = 0;
                while (position < bytes.Length)
                {
                    CheckDeadline();
                    var read = stream.Read(buffer, 0, Math.Min(buffer.Length, bytes.Length - position));
                    if (read == 0) throw new InvalidDataException("Staged CSV is truncated.");
                    for (var i = 0; i < read; i++)
                        if (buffer[i] != bytes[position + i]) throw new InvalidDataException("Staged CSV differs from source.");
                    position += read;
                }
                if (stream.ReadByte() != -1) throw new InvalidDataException("Staged CSV has trailing bytes.");
                // Recheck the private request snapshot. No live document is accessed during publication.
                if (!string.Equals(Fingerprint(snapshot), digest, StringComparison.Ordinal))
                    throw new InvalidDataException("Timeliner snapshot changed during export.");
                CheckDeadline();
            });
            response.Applied = true;
            response.Verified = true;
            return response;
        }

        private static byte[] Serialize(TimelinerSnapshot snapshot, out int count)
        {
            CheckDeadline();
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (!snapshot.Available) throw new NotSupportedException("Timeliner snapshot is unavailable.");
            if (snapshot.Tasks == null || snapshot.Tasks.Count > TimelinerReader.MaximumTaskCount)
                throw new InvalidDataException("Invalid Timeliner task collection.");
            var rows = snapshot.Tasks.ToArray();
            count = rows.Length;
            var csv = new StringBuilder();
            AppendRecord(csv, Headers, false);
            var next = new int[TimelinerReader.MaximumDepth + 1];
            var parents = new string[next.Length];
            var previousDepth = -1;
            var characters = 0;
            foreach (var row in rows)
            {
                CheckDeadline();
                if (row == null || row.Depth < 0 || row.Depth >= next.Length || row.Depth > previousDepth + 1)
                    throw new InvalidDataException("Invalid Timeliner hierarchy depth.");
                var depth = row.Depth;
                var parent = depth == 0 ? null : parents[depth - 1];
                var path = (parent == null ? "" : parent + "/") + next[depth].ToString(CultureInfo.InvariantCulture);
                if (row.IndexPath != path || row.ParentIndexPath != parent)
                    throw new InvalidDataException("Timeliner snapshot is not a complete preorder tree.");
                next[depth]++;
                parents[depth] = path;
                if (depth + 1 < next.Length) next[depth + 1] = 0;
                previousDepth = depth;
                var fields = new[]
                {
                    row.IndexPath, row.ParentIndexPath, depth.ToString(CultureInfo.InvariantCulture), row.Name,
                    row.DisplayId, row.SynchronizationId, row.TaskType, row.Status, row.Enabled ? "true" : "false",
                    row.PlannedStart, row.PlannedEnd, row.ActualStart, row.ActualEnd,
                    Number(row.ProgressPercent), Number(row.TotalCost)
                };
                for (var i = 0; i < fields.Length; i++)
                    if (!IsScalar(i)) ValidateText(fields[i], ref characters);
                AppendRecord(csv, fields, true);
            }
            CheckDeadline();
            var payload = csv.ToString();
            var preamble = Utf8.GetPreamble();
            var bytes = new byte[preamble.Length + Utf8.GetByteCount(payload)];
            Buffer.BlockCopy(preamble, 0, bytes, 0, preamble.Length);
            Utf8.GetBytes(payload, 0, payload.Length, bytes, preamble.Length);
            CheckDeadline();
            return bytes;
        }

        private static bool IsScalar(int column) { return column == 2 || column == 8 || column >= 13; }

        private static string Number(double? value)
        {
            if (!value.HasValue) return null;
            if (double.IsNaN(value.Value) || double.IsInfinity(value.Value))
                throw new InvalidDataException("Timeliner numbers must be finite.");
            return value.Value.ToString("R", CultureInfo.InvariantCulture);
        }

        private static void ValidateText(string value, ref int characters)
        {
            if (value == null) return;
            if (value.Length > TimelinerReader.MaximumTextCharacters - characters)
                throw new InvalidDataException("Timeliner total text limit exceeded.");
            characters += value.Length;
            for (var i = 0; i < value.Length; i++)
            {
                if (i % 4096 == 0) CheckDeadline();
                var c = value[i];
                if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])) { i++; continue; }
                if (char.IsSurrogate(c) || (char.IsControl(c) && c != '\t' && c != '\r' && c != '\n'))
                    throw new InvalidDataException("Timeliner text contains malformed Unicode or unsupported controls.");
            }
        }

        private static void AppendRecord(StringBuilder csv, string[] fields, bool escapeText)
        {
            for (var i = 0; i < fields.Length; i++)
            {
                if (i > 0) csv.Append(',');
                var field = fields[i];
                if (field == null) continue;
                csv.Append('"');
                if (escapeText && !IsScalar(i) && NeedsEscape(field)) csv.Append('\'');
                csv.Append(field.Replace("\"", "\"\""));
                csv.Append('"');
            }
            csv.Append("\r\n");
        }

        private static bool NeedsEscape(string text)
        {
            if (text.Length == 0) return false;
            if (text[0] == '\'' || text[0] == '\t' || text[0] == '\r' || text[0] == '\n') return true;
            var i = 0;
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            return i < text.Length && "=+-@".IndexOf(text[i]) >= 0;
        }

        private static string Digest(byte[] bytes)
        {
            CheckDeadline();
            using (var sha = SHA256.Create())
            {
                var result = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
                CheckDeadline();
                return result;
            }
        }

        private static string ValidatePath(string path)
        {
            var full = NormalizePath(path);
            if (!Directory.Exists(Path.GetDirectoryName(full)) || Directory.Exists(full))
                throw new ArgumentException("The CSV path requires a .csv file in an existing directory.");
            return full;
        }

        internal static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("An absolute .csv path is required.");
            path = path.Replace('/', Path.DirectorySeparatorChar);
            if (!Path.IsPathRooted(path) || path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
                path.StartsWith(@"\\.\", StringComparison.Ordinal))
                throw new ArgumentException("An absolute .csv path is required.");
            var root = Path.GetPathRoot(path);
            if (root.EndsWith(":", StringComparison.Ordinal) || (Path.DirectorySeparatorChar == '\\' && root.Length < 3))
                throw new ArgumentException("The CSV path must be fully qualified.");
            var characters = 0;
            ValidateText(path, ref characters);
            // Validate the server and share too, including roots without a final separator.
            var unc = path.StartsWith(@"\\", StringComparison.Ordinal);
            var parts = path.Substring(unc ? 2 : root.Length).Split(new[] { '\\', '/' });
            if (unc && parts.Length < 3) throw new ArgumentException("The CSV path requires a file under the share.");
            foreach (var part in parts)
            {
                var name = part.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
                if (part.Length == 0 || part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal) ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.IndexOfAny(new[] { '<', '>', ':', '"', '|', '?', '*' }) >= 0 ||
                    name == "CON" || name == "PRN" || name == "AUX" || name == "NUL" ||
                    (name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal)) &&
                    "123456789¹²³".IndexOf(name[3]) >= 0))
                    throw new ArgumentException("The CSV path contains a malformed component.");
            }
            var fullPath = Path.GetFullPath(path);
            if (!string.Equals(Path.GetExtension(fullPath), ".csv", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The CSV path requires a .csv file in an existing directory.");
            return fullPath;
        }

        private static void CheckDeadline()
        {
            if (HostRequestDeadline.Current?.ShouldStop == true) throw new OperationCanceledException();
        }
    }
}
