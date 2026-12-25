using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    public sealed class ClashListTestsRequest
    {
        public int? Limit { get; set; }
        public int? Offset { get; set; }
        public string NamePrefix { get; set; }
        public string NameContains { get; set; }
        public bool? IncludeStatusCounts { get; set; }
        public bool? IncludeSummaryMetrics { get; set; }
    }

    public sealed class ClashListTestsResponse
    {
        public int TotalTestCount { get; set; }
        public int MatchedTestCount { get; set; }
        public int ReturnedTestCount { get; set; }
        public int Offset { get; set; }
        public int NextOffset { get; set; }
        public bool HasMoreTests { get; set; }
        public bool Truncated { get; set; }
        public List<ClashTestSummary> Tests { get; set; } = new List<ClashTestSummary>();
    }

    public sealed class ClashTestSummary
    {
        public int TestIndex { get; set; }
        public string Handle { get; set; }
        public string TestHandle { get; set; }
        public string Name { get; set; }
        public int Total { get; set; }
        public int New { get; set; }
        public int Active { get; set; }
        public int? GroupCount { get; set; }
        public int? UngroupedCount { get; set; }
        public double? MaxDepthMm { get; set; }
        public Dictionary<string, int> StatusCounts { get; set; } = new Dictionary<string, int>();
    }

    public static class ClashTestSummaryMetricsHelper
    {
        public static void InitializeSummaryMetrics(ClashTestSummary summary)
        {
            if (summary == null)
                return;
            summary.GroupCount = 0;
            summary.UngroupedCount = 0;
            summary.MaxDepthMm = 0;
        }

        public static void RecordDistanceMm(ClashTestSummary summary, double distanceMm)
        {
            if (summary == null || double.IsNaN(distanceMm) || double.IsInfinity(distanceMm))
                return;
            var penetrationMm = distanceMm < 0 ? Math.Round(-distanceMm, 3) : 0.0;
            if (!summary.MaxDepthMm.HasValue || penetrationMm > summary.MaxDepthMm.Value)
                summary.MaxDepthMm = penetrationMm;
        }
    }

    public sealed class ClashListResultsRequest
    {
        public string TestName { get; set; }
        public int? Limit { get; set; }
        public int? ResultOffset { get; set; }
        public bool? IncludeItemNames { get; set; }
        public bool? IncludeItemPaths { get; set; }
        public bool? IncludeAssignedTo { get; set; }
        public bool? IncludeComments { get; set; }
        public string CommentContains { get; set; }
        public bool? Dedupe { get; set; }
        public bool? DeduplicateByElementPair { get; set; }
        public List<string> ExcludePathSubstrings { get; set; }
        public bool? IncludeIgnored { get; set; }
        public List<string> StatusFilters { get; set; } = new List<string>();
        public bool? IncludeAllStatuses { get; set; }
    }

    public sealed class ClashListResultsResponse
    {
        public string RequestedTestName { get; set; }
        public string CommentContains { get; set; }
        public int MatchedTestCount { get; set; }
        public int TotalResultCount { get; set; }
        public int MatchedResultCount { get; set; }
        public int DedupedResultCount { get; set; }
        public int ExcludedPathCount { get; set; }
        public int RawCount { get; set; }
        public int? UniquePairCount { get; set; }
        public int? UnresolvedPairCount { get; set; }
        public string PairRepresentativeRule { get; set; }
        public int ReturnedResultCount { get; set; }
        public int ResultOffset { get; set; }
        public int NextResultOffset { get; set; }
        public bool HasMoreResults { get; set; }
        public bool Truncated { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
        public List<ClashResultSummary> Results { get; set; } = new List<ClashResultSummary>();
    }

    public sealed class ClashPairFilter<T> where T : class
    {
        private readonly Dictionary<T, int> _identities = new Dictionary<T, int>();
        private readonly HashSet<(int, int, int)> _pairs = new HashSet<(int, int, int)>();
        private readonly List<string> _exclusions = new List<string>();

        public ClashPairFilter(List<string> exclusions)
        {
            if (exclusions == null) return;
            if (exclusions.Count > 32) throw new ArgumentException("excludePathSubstrings accepts up to 32 strings.");
            foreach (var pattern in exclusions)
            {
                if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > 128)
                    throw new ArgumentException("excludePathSubstrings requires non-blank substrings of at most 128 characters.");
                _exclusions.Add(pattern.Trim());
            }
        }

        public bool HasExclusions => _exclusions.Count != 0;
        public int UniquePairCount => _pairs.Count;
        public int UnresolvedPairCount { get; private set; }
        public const string RepresentativeRule = "first_in_test_traversal";

        public bool Excludes(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            foreach (var token in _exclusions)
                if (path.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private int Identity(T item)
        {
            int id;
            if (!_identities.TryGetValue(item, out id)) _identities.Add(item, id = _identities.Count);
            return id;
        }

        public bool KeepPair(int testIndex, T first, T second)
        {
            if (first == null || second == null)
            {
                UnresolvedPairCount++;
                return true;
            }
            var a = Identity(first);
            var b = Identity(second);
            return _pairs.Add((testIndex, Math.Min(a, b), Math.Max(a, b)));
        }
    }

    public sealed class ClashResultSummary
    {
        public int Index { get; set; }
        public int TestIndex { get; set; }
        public int ResultIndex { get; set; }
        public string Handle { get; set; }
        public string TestHandle { get; set; }
        public string ResultHandle { get; set; }
        public string ResultGuid { get; set; }
        public string TestName { get; set; }
        public string GroupPath { get; set; }
        public string GroupHandle { get; set; }
        public string Name { get; set; }
        public string Status { get; set; }
        public string AssignedTo { get; set; }
        public string Item1Name { get; set; }
        public string Item2Name { get; set; }
        public string Item1Path { get; set; }
        public string Item2Path { get; set; }
        public string Item1Root { get; set; }
        public string Item2Root { get; set; }
        public string Item1SourceFile { get; set; }
        public string Item2SourceFile { get; set; }
        public List<string> Item1Names { get; set; } = new List<string>();
        public List<string> Item2Names { get; set; } = new List<string>();
        public int Item1ItemCount { get; set; }
        public int Item2ItemCount { get; set; }
        public Point3Info ClashPoint { get; set; }
        public double? DistanceMm { get; set; }
        public bool Ignored { get; set; }
        public int CommentCount { get; set; }
        public int MatchingCommentCount { get; set; }
        public bool CommentsTruncated { get; set; }
        public List<ClashCommentInfo> Comments { get; set; } = new List<ClashCommentInfo>();
    }

    public static class ClashResultGuidHelper
    {
        public static string Read(Func<Guid> readNativeGuid)
        {
            try
            {
                var guid = readNativeGuid();
                return guid == Guid.Empty ? null : guid.ToString("D");
            }
            catch
            {
                // Native identity is optional; never substitute a generated identity.
                return null;
            }
        }
    }

    public sealed class ClashCommentInfo
    {
        public string Body { get; set; }
        public string Author { get; set; }
        public string Status { get; set; }
        public string CreatedUtc { get; set; }
    }

    public sealed class ClashCommentSelectionResult
    {
        public List<ClashCommentInfo> Comments { get; set; } = new List<ClashCommentInfo>();
        public int TotalCount { get; set; }
        public int MatchedCount { get; set; }
        public bool Truncated { get; set; }
    }

    public static class ClashCommentSelection
    {
        public const int MaxFilterChars = 256;

        public static void ValidateFilter(string commentContains)
        {
            if (!string.IsNullOrEmpty(commentContains) &&
                (string.IsNullOrWhiteSpace(commentContains) || commentContains.Length > MaxFilterChars))
                throw new ArgumentException("commentContains requires a non-blank literal of at most 256 characters.");
        }

        public static ClashCommentSelectionResult Select(IList<ClashCommentInfo> comments,
            string internalPrefix, int maxComments, int maxBodyChars, string commentContains = null)
        {
            ValidateFilter(commentContains);
            var searching = !string.IsNullOrEmpty(commentContains);
            if (maxComments < 0)
                throw new ArgumentOutOfRangeException(nameof(maxComments));
            if (maxBodyChars < 1 || (searching && maxBodyChars < commentContains.Length))
                throw new ArgumentOutOfRangeException(nameof(maxBodyChars));
            var result = new ClashCommentSelectionResult();
            var visible = new List<ClashCommentInfo>();
            foreach (var comment in comments ?? new List<ClashCommentInfo>())
            {
                if (comment == null || string.IsNullOrWhiteSpace(comment.Body) ||
                    (!string.IsNullOrEmpty(internalPrefix) &&
                     comment.Body.StartsWith(internalPrefix, StringComparison.OrdinalIgnoreCase)))
                    continue;
                result.TotalCount++;
                if (!searching || comment.Body.IndexOf(commentContains, StringComparison.OrdinalIgnoreCase) >= 0)
                    visible.Add(comment);
            }
            result.MatchedCount = visible.Count;
            var start = Math.Max(0, visible.Count - maxComments);
            result.Truncated = start > 0;
            for (var index = start; index < visible.Count; index++)
            {
                var comment = visible[index];
                var body = comment.Body;
                if (body.Length > maxBodyChars)
                {
                    if (searching)
                    {
                        var match = body.IndexOf(commentContains, StringComparison.OrdinalIgnoreCase);
                        var excerptStart = Math.Max(0, match - (maxBodyChars - commentContains.Length) / 2);
                        if (char.IsLowSurrogate(body[excerptStart])) excerptStart++;
                        var length = Math.Min(maxBodyChars, body.Length - excerptStart);
                        if (length > 0 && char.IsHighSurrogate(body[excerptStart + length - 1])) length--;
                        body = body.Substring(excerptStart, length);
                    }
                    else
                    {
                        var length = maxBodyChars - 1;
                        if (length > 0 && char.IsHighSurrogate(body[length - 1])) length--;
                        body = body.Substring(0, length) + "…";
                    }
                    result.Truncated = true;
                }
                result.Comments.Add(new ClashCommentInfo
                {
                    Body = body, Author = comment.Author, Status = comment.Status, CreatedUtc = comment.CreatedUtc
                });
            }
            return result;
        }
    }

    public sealed class ClashListClustersRequest
    {
        public string TestName { get; set; }
        public List<string> TestNames { get; set; } = new List<string>();
        public List<string> StatusFilters { get; set; } = new List<string>();
        public bool? IncludeAllStatuses { get; set; }
        public List<string> ExcludeItemNameContains { get; set; } = new List<string>();
        public string GroupMode { get; set; }
        public double? ClusterDistanceMm { get; set; }
        public int? Limit { get; set; }
        public int? ResultOffset { get; set; }
        public int? PreviewRowsPerCluster { get; set; }
        public int? MaxResults { get; set; }
        public string Verbosity { get; set; }
        public bool? IncludeIgnored { get; set; }
    }

    public sealed class ClashListClustersResponse
    {
        public string RequestedTestName { get; set; }
        public int MatchedTestCount { get; set; }
        public int TotalResultCount { get; set; }
        public int MatchedResultCount { get; set; }
        public int RawResultCount { get; set; }
        public int ClusterCount { get; set; }
        public int ReturnedClusterCount { get; set; }
        public int ResultOffset { get; set; }
        public int NextResultOffset { get; set; }
        public bool HasMoreClusters { get; set; }
        public bool Truncated { get; set; }
        public bool ResultsTruncated { get; set; }
        public int MaxResults { get; set; }
        public string GroupMode { get; set; }
        public double ClusterDistanceMm { get; set; }
        public int PreviewRowsPerCluster { get; set; }
        public int WeakAssociationCount { get; set; }
        public int ExcludedByItemNameCount { get; set; }
        public Dictionary<string, int> TotalStatusCounts { get; set; } = new Dictionary<string, int>();
        public Dictionary<string, int> MatchedStatusCounts { get; set; } = new Dictionary<string, int>();
        public Dictionary<string, int> ReturnedStatusCounts { get; set; } = new Dictionary<string, int>();
        public Dictionary<string, int> ExcludedByItemNameCounts { get; set; } = new Dictionary<string, int>();
        public List<ClashClusterSummary> Clusters { get; set; } = new List<ClashClusterSummary>();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class ClashClusterSummary
    {
        public int Index { get; set; }
        public string ClusterId { get; set; }
        public string GroupMode { get; set; }
        public int ClashCount { get; set; }
        public bool WeakAssociation { get; set; }
        public string AssociationKeyA { get; set; }
        public string AssociationKeyB { get; set; }
        public string DisplayNameA { get; set; }
        public string DisplayNameB { get; set; }
        public string AssociationLevelA { get; set; }
        public string AssociationLevelB { get; set; }
        public string SourceFileA { get; set; }
        public string SourceFileB { get; set; }
        public Point3Info Centroid { get; set; }
        public BoundingBoxInfo BoundingBox { get; set; }
        public Dictionary<string, int> StatusCounts { get; set; } = new Dictionary<string, int>();
        public List<string> Tags { get; set; } = new List<string>();
        public List<ClashClusterPreviewRow> PreviewRows { get; set; } = new List<ClashClusterPreviewRow>();
        public bool PreviewRowsTruncated { get; set; }
        public BoundingBoxInfo ArtifactBox { get; set; }
        public string ViewpointName { get; set; }
        public string ViewpointPath { get; set; }
        public bool ViewpointCreated { get; set; }
        public string ScreenshotPath { get; set; }
        public bool ScreenshotCaptured { get; set; }
        public string TopViewScreenshotPath { get; set; }
        public bool TopViewScreenshotCaptured { get; set; }
        public int FullBoxTransparencyItemCount { get; set; }
        public string ArtifactErrorMessage { get; set; }
    }

    public sealed class ClashClusterPreviewRow
    {
        public int TestIndex { get; set; }
        public int ResultIndex { get; set; }
        public string TestHandle { get; set; }
        public string ResultHandle { get; set; }
        public string TestName { get; set; }
        public string GroupPath { get; set; }
        public string ResultName { get; set; }
        public string Status { get; set; }
        public string Item1Name { get; set; }
        public string Item2Name { get; set; }
        public string Item1Path { get; set; }
        public string Item2Path { get; set; }
        public Point3Info ClashPoint { get; set; }
    }
}
