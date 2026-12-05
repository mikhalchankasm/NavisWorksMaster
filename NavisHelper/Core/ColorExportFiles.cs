using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace NavisHelper.Core
{
    /// <summary>
    /// File names and the depth header of the text files written by "Export colors" and read by
    /// "Import colors". Lines are <c>name;r,g,b;transparency</c>; the optional first line
    /// <c>#depth=N</c> or <c>#depth=all</c> has no ';', so imports that predate it skip it.
    /// </summary>
    internal static class ColorExportFiles
    {
        internal const string DepthHeaderPrefix = "#depth=";
        internal const string AllLevels = "all";

        /// <summary>Levels below a selected item that an import walks when the file has no depth header.</summary>
        internal const int LegacyImportDepth = 3;

        // The export and import logs live in the same folder; an item with one of these names would overwrite it.
        private static readonly string[] ReservedStems = { "_export_log", "_import_log" };

        // A file name component holds 255 characters, including ".txt".
        private const int MaxStemLength = 255 - 4;

        internal static string SanitizeFileName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var builder = new StringBuilder(name.Length);
            foreach (var c in name)
                builder.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            return builder.ToString();
        }

        /// <summary>
        /// One file stem per name, in order, or null for a blank name. The first item with a given
        /// sanitized name keeps it unchanged, which is what earlier exports wrote; later items get
        /// " (2)", " (3)" and so on instead of overwriting it. A suffix never takes a name another
        /// selected item has on its own, so such an item still finds its legacy file. Names are
        /// compared case-insensitively, as Windows compares file names. Export and import both call
        /// this on the selection order.
        /// </summary>
        internal static string[] AssignFileStems(IList<string> names)
        {
            var used = new HashSet<string>(ReservedStems, StringComparer.OrdinalIgnoreCase);
            var nextSuffix = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var stems = new string[names.Count];
            for (var i = 0; i < names.Count; i++)
            {
                var sanitized = string.IsNullOrWhiteSpace(names[i]) ? null : SanitizeFileName(names[i]);
                if (sanitized != null && used.Add(sanitized))
                    stems[i] = sanitized;
            }
            for (var i = 0; i < names.Count; i++)
            {
                if (stems[i] != null || string.IsNullOrWhiteSpace(names[i]))
                    continue;
                var sanitized = SanitizeFileName(names[i]);
                int suffix;
                if (!nextSuffix.TryGetValue(sanitized, out suffix))
                    suffix = 2;
                string stem;
                do
                {
                    var tail = " (" + suffix.ToString(CultureInfo.InvariantCulture) + ")";
                    stem = sanitized.Substring(0, Math.Min(sanitized.Length, MaxStemLength - tail.Length)) + tail;
                    suffix++;
                }
                while (!used.Add(stem));
                nextSuffix[sanitized] = suffix;
                stems[i] = stem;
            }
            return stems;
        }

        /// <summary>The header for a file exported down to <paramref name="maxDepth"/> levels, or every level when null.</summary>
        internal static string DepthHeader(int? maxDepth)
        {
            return DepthHeaderPrefix + (maxDepth.HasValue ? maxDepth.Value.ToString(CultureInfo.InvariantCulture) : AllLevels);
        }

        /// <summary>
        /// Levels below a selected item that an import walks: the depth the export recorded, null for
        /// every level, or <see cref="LegacyImportDepth"/> for a file without a header.
        /// </summary>
        internal static int? ReadMaxDepth(IEnumerable<string> lines)
        {
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                var text = line.Trim();
                if (!text.StartsWith(DepthHeaderPrefix, StringComparison.Ordinal))
                    break;
                var value = text.Substring(DepthHeaderPrefix.Length);
                if (string.Equals(value, AllLevels, StringComparison.Ordinal))
                    return null;
                int depth;
                if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out depth))
                    return depth;
                break;
            }
            return LegacyImportDepth;
        }
    }
}
