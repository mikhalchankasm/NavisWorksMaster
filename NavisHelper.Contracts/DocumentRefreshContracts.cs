using System;
using System.Collections.Generic;
using System.IO;

namespace NavisHelper.Agent.Contracts
{
    public sealed class RefreshDocumentRequest
    {
    }

    public sealed class RefreshDocumentResponse
    {
        public bool Updated { get; set; }
        public string DocumentPath { get; set; }
        public string Format { get; set; }
        public int ModelCountBefore { get; set; }
        public int ModelCountAfter { get; set; }
        public long ElapsedMs { get; set; }
        public string Message { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public static class DocumentRefreshRules
    {
        public static string DetectFormat(string documentPath)
        {
            if (string.IsNullOrWhiteSpace(documentPath))
                return string.Empty;

            return Path.GetExtension(documentPath.Trim()).TrimStart('.').ToLowerInvariant();
        }

        public static string BuildStaticSnapshotWarning(string format)
        {
            if (string.Equals(format, "nwd", StringComparison.OrdinalIgnoreCase))
                return "The active document is a self-contained .nwd snapshot; Refresh (F5) only reloads linked source files (such as in .nwf or appended source models).";

            return null;
        }

        public static string BuildSummaryMessage(bool updated, string documentPath, int modelCountBefore, int modelCountAfter)
        {
            var name = string.IsNullOrWhiteSpace(documentPath)
                ? "active document"
                : Path.GetFileName(documentPath);

            if (updated)
                return "Refreshed " + name + ": updated modified source files on disk (models: " + modelCountBefore + " -> " + modelCountAfter + ").";

            return "Checked " + name + ": all loaded files are already up to date (models: " + modelCountAfter + ").";
        }
    }
}
