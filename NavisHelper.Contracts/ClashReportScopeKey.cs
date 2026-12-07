using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace NavisHelper.Agent.Contracts
{
    public static class ClashReportScopeKey
    {
        private const string ResultFingerprintVersion = "v1|";
        private const string RebuildAdvice = " Rebuild from resultOffset=0 with append=false and overwrite=true, or choose an empty outputDirectory.";

        public static string BuildResultFingerprint(
            IEnumerable<(int TestIndex, int ResultIndex, Guid ResultId, string Status)> orderedRows,
            Func<bool> shouldStop = null)
        {
            using (var hash = SHA256.Create())
            using (var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write))
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                foreach (var row in orderedRows)
                {
                    if (shouldStop?.Invoke() == true || row.ResultId == Guid.Empty)
                        return null;

                    writer.Write(row.TestIndex);
                    writer.Write(row.ResultIndex);
                    writer.Write(row.ResultId.ToByteArray());
                    writer.Write(row.Status ?? string.Empty);
                }

                if (shouldStop?.Invoke() == true)
                    return null;
                writer.Flush();
                stream.FlushFinalBlock();
                return ResultFingerprintVersion + BitConverter.ToString(hash.Hash).Replace("-", string.Empty);
            }
        }

        public static string GetResultFingerprintError(string previous, string current)
        {
            if (!IsResultFingerprint(previous))
                return "The existing manifest has no verifiable clash result fingerprint." + RebuildAdvice;
            if (current == null)
                return "The current report contains clash results without verifiable identities." + RebuildAdvice;
            if (!string.Equals(previous, current, StringComparison.OrdinalIgnoreCase))
                return "The eligible clash results or their statuses changed since the report started." + RebuildAdvice;
            return null;
        }

        private static bool IsResultFingerprint(string fingerprint)
        {
            if (fingerprint == null || fingerprint.Length != ResultFingerprintVersion.Length + 64
                || !fingerprint.StartsWith(ResultFingerprintVersion, StringComparison.Ordinal))
                return false;
            return fingerprint.Skip(ResultFingerprintVersion.Length).All(Uri.IsHexDigit);
        }

        public static string Build(ClashGenerateReportRequest request, string documentIdentity, IReadOnlyList<Guid> matchedTestIds)
        {
            return Build(request, documentIdentity, matchedTestIds, null);
        }

        public static string Build(ClashGenerateReportRequest request, string documentIdentity, IReadOnlyList<Guid> matchedTestIds,
            IReadOnlyList<int> testIndices)
        {
            if (string.IsNullOrWhiteSpace(documentIdentity)) throw new ArgumentException("Document identity is required.", nameof(documentIdentity));
            if (matchedTestIds == null) throw new ArgumentNullException(nameof(matchedTestIds));
            var key = new StringBuilder("v2|").Append(Build(request).Substring(3));
            key.Append(documentIdentity.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(documentIdentity).Append('|');
            if (testIndices != null && testIndices.Count != matchedTestIds.Count)
                throw new ArgumentException("Each resolved test requires its original index.", nameof(testIndices));
            for (var i = 0; i < matchedTestIds.Count; i++)
            {
                var id = matchedTestIds[i];
                if (id == Guid.Empty) throw new ArgumentException("Resolved tests require non-empty GUIDs.", nameof(matchedTestIds));
                key.Append(id.ToString("D")).Append(':');
                if (testIndices != null)
                    key.Append(testIndices[i].ToString(CultureInfo.InvariantCulture));
                key.Append('|');
            }
            key.Append('|').Append(ClashReportOptionHelper.NormalizeArtifactGranularity(request.ArtifactGranularity)).Append('|');
            var mode = ClashClusterKeyHelper.NormalizeReportMode(request.GroupMode);
            if (mode != null && mode != ClashClusterKeyHelper.ModeNone)
            {
                var distance = request.ClusterDistanceMm.GetValueOrDefault(300);
                if (double.IsNaN(distance) || double.IsInfinity(distance) || distance <= 0)
                    throw new ArgumentException("Cluster distance must be finite and positive.", nameof(request));
                key.Append(distance.ToString("R", CultureInfo.InvariantCulture));
            }
            return key.ToString();
        }

        public static string Build(ClashGenerateReportRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            var key = new StringBuilder("v1|");
            AppendSet(key, (request.TestNames ?? new List<string>()).Concat(new[] { request.TestName }));
            // The effective filter, as the report applies it: no filter and ["New","Active"] are the same scope.
            var statuses = ClashStatusFilterHelper.Normalize(request.StatusFilters, request.IncludeAllStatuses == true, true);
            AppendSet(key, statuses.IncludeAllStatuses ? new[] { "*" } : (IEnumerable<string>)statuses.StatusFilters);
            key.Append(request.Dedupe == true ? "1|" : "0|");
            AppendSet(key, request.ExcludeItemNameContains);
            // Aliases such as "off" and "none" are one grouping, as the report resolves them.
            AppendSet(key, new[] { ClashClusterKeyHelper.NormalizeReportMode(request.GroupMode) ?? request.GroupMode ?? "none" });
            return key.ToString();
        }

        private static void AppendSet(StringBuilder key, IEnumerable<string> values)
        {
            var normalized = (values ?? Enumerable.Empty<string>())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim().ToUpperInvariant())
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal);
            foreach (var value in normalized)
                key.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
            key.Append('|');
        }
    }
}
