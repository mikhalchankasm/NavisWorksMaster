using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace NavisHelper.Agent.Contracts
{
    public static class ClashReportBcfExport
    {
        public const long DefaultMaxSnapshotBytes = 200L * 1024 * 1024;

        public static List<string> Write(ClashGenerateReportResponse report, string bcfPath, string author,
            DateTimeOffset generatedAt, Func<string, byte[]> readSnapshotPng)
        {
            TryWrite(report, bcfPath, author, generatedAt, readSnapshotPng, out var warnings);
            return warnings;
        }

        public static bool TryWrite(ClashGenerateReportResponse report, string bcfPath, string author,
            DateTimeOffset generatedAt, Func<string, byte[]> readSnapshotPng, out List<string> warnings,
            long maxSnapshotBytes = DefaultMaxSnapshotBytes, int maxEntries = BcfArchiveLimits.MaxEntries)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            if (string.IsNullOrWhiteSpace(bcfPath)) throw new ArgumentException("A BCF path is required.", nameof(bcfPath));
            if (maxSnapshotBytes < 0) throw new ArgumentOutOfRangeException(nameof(maxSnapshotBytes));
            if (maxEntries < 0) throw new ArgumentOutOfRangeException(nameof(maxEntries));
            // Never above what the reader accepts: a larger limit would write an archive nobody can import.
            maxEntries = Math.Min(maxEntries, BcfArchiveLimits.MaxEntries);
            warnings = new List<string>();
            var factor = report.MetresPerModelUnit;
            if (!factor.HasValue || double.IsNaN(factor.Value) || double.IsInfinity(factor.Value) || factor.Value <= 0)
            {
                warnings.Add("BCF export skipped: document units are unavailable or invalid.");
                return false;
            }

            ClashReportBcfResult result = null;
            string failure = null;
            long snapshotBytes = 0;
            var budgetExceeded = false;
            var omittedSnapshots = 0;
            try
            {
                var reportFolder = Path.GetDirectoryName(Path.GetFullPath(bcfPath));
                var imagesDirectory = Path.Combine(reportFolder, "images");
                var imagesFolder = imagesDirectory + Path.DirectorySeparatorChar;
                result = ClashReportBcfBuilder.Build(report.Items, new ClashReportBcfOptions
                {
                    MetresPerModelUnit = factor.Value,
                    Author = author,
                    GeneratedAt = generatedAt,
                    DeferSnapshots = true,
                    LoadSnapshotPng = item =>
                    {
                        if (readSnapshotPng == null || !item.ScreenshotCaptured || string.IsNullOrEmpty(item.ScreenshotPath))
                            return null;
                        var path = Path.IsPathRooted(item.ScreenshotPath) ? null
                            : Path.GetFullPath(Path.Combine(reportFolder, item.ScreenshotPath.Replace('/', Path.DirectorySeparatorChar)));
                        if (path == null || !path.StartsWith(imagesFolder, StringComparison.OrdinalIgnoreCase))
                            throw new ArgumentException("Screenshot path is outside the report images folder: " + item.ScreenshotPath);
                        for (var directory = new DirectoryInfo(Path.GetDirectoryName(path)); directory != null; directory = directory.Parent)
                        {
                            if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                                throw new ArgumentException("Screenshot path is outside the report images folder: " + item.ScreenshotPath);
                            if (string.Equals(directory.FullName, imagesDirectory, StringComparison.OrdinalIgnoreCase)) break;
                        }
                        var snapshot = new FileInfo(path);
                        if (snapshot.Exists && (snapshot.Attributes & FileAttributes.ReparsePoint) != 0)
                            throw new ArgumentException("Screenshot path is outside the report images folder: " + item.ScreenshotPath);
                        var extension = snapshot.Extension;
                        var passesThrough = string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase);
                        if (budgetExceeded || (passesThrough && snapshot.Exists && snapshot.Length > maxSnapshotBytes - snapshotBytes))
                        {
                            budgetExceeded = true;
                            omittedSnapshots++;
                            return null;
                        }
                        var bytes = readSnapshotPng(path);
                        if (bytes == null || bytes.Length == 0) return null;
                        if (bytes.LongLength > maxSnapshotBytes - snapshotBytes)
                        {
                            budgetExceeded = true;
                            omittedSnapshots++;
                            return null;
                        }
                        snapshotBytes += bytes.LongLength;
                        return bytes;
                    },
                });
                if (!FitsEntryLimit(result.Document, maxEntries))
                    failure = "BCF export skipped: archive entries exceed the limit of " + maxEntries.ToString(CultureInfo.InvariantCulture) + ".";
                else
                    BcfArchiveWriter.Write(result.Document, bcfPath);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                failure = "BCF export failed: " + ex.Message;
            }
            if (result != null)
            {
                for (var i = 0; i < Math.Min(result.Warnings.Count, 20); i++)
                    warnings.Add("BCF: " + result.Warnings[i]);
                var omitted = result.Warnings.Count - 20;
                if (omitted > 0)
                    warnings.Add("BCF: " + omitted.ToString(CultureInfo.InvariantCulture) + " more warnings.");
            }
            if (omittedSnapshots > 0)
                warnings.Add("BCF: " + omittedSnapshots.ToString(CultureInfo.InvariantCulture)
                    + " snapshots omitted for the size budget.");
            if (failure != null) warnings.Add(failure);
            return failure == null;
        }

        private static bool FitsEntryLimit(BcfDocument document, int maxEntries)
        {
            long entries = document.Project == null ? 1 : 2;
            long possibleSnapshots = 0;
            foreach (var topic in document.Topics)
            {
                // Each topic has a directory entry and markup, plus an optional viewpoint and snapshot.
                entries += topic.Viewpoint == null ? 2 : 3;
                if (topic.Viewpoint != null && (topic.SnapshotPng?.Length > 0 || topic.SnapshotPngLoader != null))
                    possibleSnapshots++;
            }
            if (entries > maxEntries) return false;
            if (entries + possibleSnapshots <= maxEntries) return true;

            // Resolve snapshots only near the limit; retain their bytes so loaders and size budgets run once.
            foreach (var topic in document.Topics)
            {
                if (topic.Viewpoint == null) continue;
                if (topic.SnapshotPng == null || topic.SnapshotPng.Length == 0)
                    topic.SnapshotPng = topic.SnapshotPngLoader?.Invoke();
                topic.SnapshotPngLoader = null;
                if (topic.SnapshotPng?.Length > 0 && ++entries > maxEntries) return false;
            }
            return true;
        }
    }
}
