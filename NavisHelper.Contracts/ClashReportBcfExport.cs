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
            if (report == null) throw new ArgumentNullException(nameof(report));
            if (string.IsNullOrWhiteSpace(bcfPath)) throw new ArgumentException("A BCF path is required.", nameof(bcfPath));
            var factor = report.MetresPerModelUnit;
            if (!factor.HasValue || double.IsNaN(factor.Value) || double.IsInfinity(factor.Value) || factor.Value <= 0)
                return new List<string> { "BCF export skipped: document units are unavailable or invalid." };

            var warnings = new List<string>();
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
                foreach (var warning in result.Warnings) warnings.Add("BCF: " + warning);
            if (warnings.Count > 20)
            {
                var omitted = warnings.Count - 20;
                warnings.RemoveRange(20, omitted);
                warnings.Add("BCF: " + omitted.ToString(CultureInfo.InvariantCulture) + " more warnings.");
            }
            if (failure != null) warnings.Add(failure);
            return warnings;
        }
    }
}
