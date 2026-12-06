using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace NavisHelper.Agent.Contracts
{
    public static class ClashReportBcfExport
    {
        public static List<string> Write(ClashGenerateReportResponse report, string bcfPath, string author,
            DateTimeOffset generatedAt, Func<string, byte[]> readSnapshotPng)
        {
            TryWrite(report, bcfPath, author, generatedAt, readSnapshotPng, out var warnings);
            return warnings;
        }

        public static bool TryWrite(ClashGenerateReportResponse report, string bcfPath, string author,
            DateTimeOffset generatedAt, Func<string, byte[]> readSnapshotPng, out List<string> warnings)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            if (string.IsNullOrWhiteSpace(bcfPath)) throw new ArgumentException("A BCF path is required.", nameof(bcfPath));
            warnings = new List<string>();
            var factor = report.MetresPerModelUnit;
            if (!factor.HasValue || double.IsNaN(factor.Value) || double.IsInfinity(factor.Value) || factor.Value <= 0)
            {
                warnings.Add("BCF export skipped: document units are unavailable or invalid.");
                return false;
            }

            ClashReportBcfResult result = null;
            string failure = null;
            try
            {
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
                        var path = item.ScreenshotPath;
                        if (!Path.IsPathRooted(path))
                            path = Path.Combine(Path.GetDirectoryName(bcfPath) ?? string.Empty, path.Replace('/', Path.DirectorySeparatorChar));
                        return readSnapshotPng(path);
                    },
                });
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
            if (failure != null) warnings.Add(failure);
            return failure == null;
        }
    }
}
