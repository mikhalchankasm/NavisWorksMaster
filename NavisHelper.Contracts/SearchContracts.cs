using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    public sealed class FindItemsRequest
    {
        public string Query { get; set; }
        public List<string> Queries { get; set; } = new List<string>();
        public string Comparison { get; set; }
        public string Category { get; set; }
        public string Property { get; set; }
        public List<FindItemsSearch> Searches { get; set; } = new List<FindItemsSearch>();
        public int? PreviewLimit { get; set; }
        public string Scope { get; set; }
        public string ScopeHandle { get; set; }
        public string ScopeNodeName { get; set; }
        public string ScopeNodePath { get; set; }
        public string MatchDepth { get; set; }
        public bool? CountOnly { get; set; }
        public bool? HandlePerCondition { get; set; }
        public bool? Preflight { get; set; }
        public bool? IgnoreCase { get; set; }
        public bool? IgnoreDiacritics { get; set; }
        public bool? IgnoreCharWidth { get; set; }
        public int? MaxSeconds { get; set; }
        public bool? AllowBroadQuery { get; set; }
        public bool? IncludeBoundingBox { get; set; }
    }

    public sealed class FindItemsSearch
    {
        public string Query { get; set; }
        public string CombineOperator { get; set; }
        public List<FindItemsCondition> Conditions { get; set; } = new List<FindItemsCondition>();
    }

    public sealed class FindItemsCondition
    {
        public string Category { get; set; }
        public string Property { get; set; }
        public string CategoryInternal { get; set; }
        public string PropertyInternal { get; set; }
        public string DataType { get; set; }
        public bool? InheritFromAncestor { get; set; }
        public string Operator { get; set; }
        public string Comparison { get; set; }
        public string Value { get; set; }
        // Connects this condition to the preceding condition. The first condition
        // is always the beginning of the native Navisworks condition group.
        public string LogicalOperator { get; set; }
        public bool? Negate { get; set; }
        public bool? IgnoreCase { get; set; }
        public bool? IgnoreDiacritics { get; set; }
        public bool? IgnoreCharWidth { get; set; }
    }

    public sealed class FindItemsResponse
    {
        public List<FindItemsResult> Results { get; set; } = new List<FindItemsResult>();
        public FindItemsSummary Summary { get; set; } = new FindItemsSummary();
        public string Scope { get; set; }
        public string MatchDepth { get; set; }
        public bool CountOnly { get; set; }
        public int MatchedItemCount { get; set; }
        public int ScannedItemCount { get; set; }
        public Dictionary<int, int> DepthHistogram { get; set; } = new Dictionary<int, int>();
        public List<string> SampleValuesFromModel { get; set; } = new List<string>();
        public List<string> Warnings { get; set; } = new List<string>();
        public FindItemsPreflight Preflight { get; set; }
    }

    public sealed class FindItemsPreflight
    {
        public bool Ready { get; set; }
        public bool HasCurrentSelection { get; set; }
        public string UnderstoodScope { get; set; }
        public string UnderstoodProperty { get; set; }
        public string UnderstoodComparison { get; set; }
        public string UnderstoodMatchDepth { get; set; }
        public List<FindItemsClarification> Clarifications { get; set; } = new List<FindItemsClarification>();
    }

    public sealed class FindItemsClarification
    {
        public string Id { get; set; }
        public string Question { get; set; }
        public string SuggestedAnswer { get; set; }
        public List<string> Options { get; set; } = new List<string>();
    }

    public static class FindItemsScopes
    {
        public const string WholeModel = "whole_model";
        public const string CurrentSelection = "current_selection";
        public const string UnderHandle = "under_handle";
        public const string UnderNamedNode = "under_named_node";
    }

    public static class FindItemsMatchDepths
    {
        public const string First = "first";
        public const string All = "all";
    }

    public sealed class FindItemsResult
    {
        public string Query { get; set; }
        public string Status { get; set; }
        public List<FindItemsMatch> Matches { get; set; } = new List<FindItemsMatch>();
        public List<MatchPreviewItem> Suggestions { get; set; } = new List<MatchPreviewItem>();
        public List<FindItemsConditionMatch> ConditionMatches { get; set; } = new List<FindItemsConditionMatch>();
        public int? UnassignedItemCount { get; set; }
    }

    public sealed class FindItemsConditionMatch
    {
        public int ConditionIndex { get; set; }
        public string Value { get; set; }
        public int ItemCount { get; set; }
        public string MatchHandle { get; set; }
        public BoundingBoxInfo BoundingBox { get; set; }
    }

    public sealed class FindItemsMatch
    {
        public string MatchHandle { get; set; }
        public int ItemCount { get; set; }
        public List<MatchPreviewItem> Preview { get; set; } = new List<MatchPreviewItem>();
        public bool PreviewTruncated { get; set; }
        /// <summary>Combined box of every item the handle holds; null when not requested or without geometry.</summary>
        public BoundingBoxInfo BoundingBox { get; set; }
    }

    /// <summary>Adds the combined box of every returned match handle to a finished search (#1248).</summary>
    public static class FindItemsBoundingBoxes
    {
        public static string Describe(FindItemsRequest request)
        {
            return request != null && request.IncludeBoundingBox == true && request.CountOnly == true
                ? "includeBoundingBox needs match handles; countOnly returns none."
                : null;
        }

        public static void Fill(FindItemsResponse response, Func<string, BoundingBoxInfo> readBox, Func<bool> shouldStop)
        {
            var skipped = 0;
            BoundingBoxInfo Read(string handle)
            {
                if (string.IsNullOrWhiteSpace(handle))
                    return null;
                if (skipped == 0 && !shouldStop())
                {
                    var box = readBox(handle);
                    // Without a box after the deadline, "no geometry" cannot be told from "not computed".
                    if (box != null || !shouldStop())
                        return box;
                }
                skipped++;
                return null;
            }

            foreach (var result in response.Results)
            {
                foreach (var match in result.Matches)
                    match.BoundingBox = Read(match.MatchHandle);
                foreach (var condition in result.ConditionMatches)
                    condition.BoundingBox = Read(condition.MatchHandle);
            }
            if (skipped > 0)
                response.Warnings.Add("The time limit was reached: " + skipped +
                    " match handle(s) have no boundingBox although they may hold geometry. The handles are valid.");
        }
    }

    public sealed class MatchPreviewItem
    {
        public string DisplayName { get; set; }
        public string Path { get; set; }
        public string SourceFile { get; set; }
        public int? Depth { get; set; }
        public bool? IsModelFile { get; set; }
    }

    public sealed class FindItemsSummary
    {
        public int MatchedQueries { get; set; }
        public int NotFoundQueries { get; set; }
        // Reserved for search v2 exact/variant matching semantics.
        public int AmbiguousQueries { get; set; }
        // Reserved for search v2 exact/variant matching semantics.
        public int QueryTooAmbiguousQueries { get; set; }
        // Includes item counts from both matched and ambiguous branches.
        public int TotalItemsInMatches { get; set; }
    }

    public sealed class SelectBySearchRequest
    {
        public List<FindItemsCondition> Conditions { get; set; } = new List<FindItemsCondition>();
        public string Scope { get; set; }
        public List<FindItemsCondition> ParentConditions { get; set; } = new List<FindItemsCondition>();
        public bool? ReplaceSelection { get; set; }
        public int? MaxMatchedItems { get; set; }
        public int? PreviewLimit { get; set; }
    }

    public sealed class SelectBySearchResponse
    {
        public string Scope { get; set; }
        public int MatchedItemCount { get; set; }
        public int SelectedItemCount { get; set; }
        public bool ReplacedSelection { get; set; }
        public List<MatchPreviewItem> Preview { get; set; } = new List<MatchPreviewItem>();
    }

    public static class SelectBySearchScopes
    {
        public const string WholeModel = "whole_model";
        public const string DirectChildrenOf = "direct_children_of";
        public const string DescendantsOf = "descendants_of";
    }

    public sealed class SpatialPoint
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
    }

    public sealed class FindItemsByBboxRequest
    {
        // Coordinates are global document coordinates in the active Navisworks model units.
        public SpatialPoint Min { get; set; }
        public SpatialPoint Max { get; set; }
        public string MatchMode { get; set; }
        public bool? IncludeHidden { get; set; }
        public bool? IncludeContainers { get; set; }
        public string SourceFileContains { get; set; }
        public string NameContains { get; set; }
        public string ExcludeNameContains { get; set; }
        public int? MaxScannedItems { get; set; }
        public int? MaxResults { get; set; }
        public int? PreviewLimit { get; set; }
    }

    public sealed class FindItemsByBboxResponse
    {
        public string CoordinateSpace { get; set; }
        public SpatialPoint Min { get; set; }
        public SpatialPoint Max { get; set; }
        public string MatchMode { get; set; }
        public int ScannedItemCount { get; set; }
        public int MatchedItemCount { get; set; }
        public int ReturnedItemCount { get; set; }

        /// <summary>
        /// Appended models skipped whole, before any of their items was enumerated, because
        /// their own extents or source file ruled out every match. These items are absent
        /// from <see cref="ScannedItemCount"/> by design -- that is what the prune buys --
        /// so the two numbers together say how much of the model the call actually walked.
        /// </summary>
        public int PrunedModelCount { get; set; }

        /// <summary>
        /// Items whose own bounding box missed the zone -- leaves included, since a
        /// leaf outside the zone has no subtree to skip and still counts here. None
        /// of their descendants were walked and, like <see cref="PrunedModelCount"/>'s
        /// skipped models, those descendants are absent from
        /// <see cref="ScannedItemCount"/> by design -- that is what the prune buys.
        /// The outside item itself was counted, because its box had to be read to
        /// rule the branch out. Same meaning as isolate_by_box's outsideItemCount.
        /// </summary>
        public int OutsideItemCount { get; set; }

        public bool TraversalTruncated { get; set; }
        public bool ResultsTruncated { get; set; }
        public string MatchHandle { get; set; }
        public List<SpatialSearchItem> Preview { get; set; } = new List<SpatialSearchItem>();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class SpatialSearchItem
    {
        public string DisplayName { get; set; }
        public string Path { get; set; }
        public string SourceFile { get; set; }
        public SpatialPoint Min { get; set; }
        public SpatialPoint Max { get; set; }
    }

    public sealed class FindRootItemsByNameRequest
    {
        public List<string> Names { get; set; } = new List<string>();
        public string Comparison { get; set; }
        public int? PreviewLimit { get; set; }
        public bool? RootsOnly { get; set; }
        public int? MaxDepth { get; set; }
        public bool? ModelFilesOnly { get; set; }
    }

    public static class RootSearchFilterRules
    {
        public const int MaxSupportedDepth = 1;

        private static readonly HashSet<string> KnownModelExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".rvm", ".dwg", ".dgn", ".nwc", ".nwd", ".nwf", ".rvt", ".ifc",
            ".fbx", ".3ds", ".stp", ".step", ".igs", ".iges", ".sat", ".skp", ".vue", ".dxf",
        };

        public static string DescribeError(bool? rootsOnly, int? maxDepth)
        {
            if (maxDepth.HasValue && (maxDepth.Value < 0 || maxDepth.Value > MaxSupportedDepth))
                return "maxDepth must be 0 (model roots only) or 1 (roots and direct children).";

            if (rootsOnly.GetValueOrDefault(false) && maxDepth.HasValue && maxDepth.Value > 0)
                return "rootsOnly=true cannot be combined with maxDepth > 0.";

            return null;
        }

        public static int ResolveMaxDepth(bool? rootsOnly, int? maxDepth)
        {
            var error = DescribeError(rootsOnly, maxDepth);
            if (error != null)
                throw new ArgumentException(error);

            if (rootsOnly.GetValueOrDefault(false))
                return 0;

            return maxDepth.GetValueOrDefault(MaxSupportedDepth);
        }

        public static bool IsModelFileCandidate(int depth, string displayName, string sourceFile, bool hasModel)
        {
            if (depth <= 0 || hasModel)
                return true;

            return HasKnownModelExtension(displayName);
        }

        internal static bool HasKnownModelExtension(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return false;

            var trimmed = value.Trim();
            var dotIndex = trimmed.LastIndexOf('.');
            if (dotIndex < 0 || dotIndex >= trimmed.Length - 1)
                return false;

            return KnownModelExtensions.Contains(trimmed.Substring(dotIndex));
        }
    }

    public sealed class ListRootItemsRequest
    {
        public int? Limit { get; set; }
        public bool? IncludeAliases { get; set; }
    }

    public sealed class ListRootItemsResponse
    {
        public string DocumentTitle { get; set; }
        public int ModelCount { get; set; }
        public int RootItemCount { get; set; }
        public bool Truncated { get; set; }
        public List<RootItemInfo> Items { get; set; } = new List<RootItemInfo>();
    }

    public sealed class RootItemInfo
    {
        public int? ModelIndex { get; set; }
        public string DisplayName { get; set; }
        public string SourceFile { get; set; }
        public string FileName { get; set; }
        public string Path { get; set; }
        public int Depth { get; set; }
        public bool IsModelFile { get; set; }
        public int ChildCount { get; set; }
        public bool IsEmpty { get; set; }
        public List<string> Aliases { get; set; } = new List<string>();
    }

    public sealed class ListItemChildrenRequest
    {
        public string ParentMatchHandle { get; set; }
        public string ParentPath { get; set; }
        public string ParentName { get; set; }
        public string SourceFile { get; set; }
        public string Comparison { get; set; }
        public bool? IncludeHidden { get; set; }
        public int? Limit { get; set; }
        public bool? AllChildren { get; set; }
    }

    public sealed class ListItemChildrenResponse
    {
        public string DocumentTitle { get; set; }
        public string ParentDisplayName { get; set; }
        public string ParentPath { get; set; }
        public string ParentSourceFile { get; set; }
        public int TotalChildCount { get; set; }
        public int ReturnedChildCount { get; set; }
        public int SkippedHiddenChildCount { get; set; }
        public bool Truncated { get; set; }
        public string ChildrenMatchHandle { get; set; }
        public int ChildrenMatchHandleItemCount { get; set; }
        public List<ItemChildInfo> Children { get; set; } = new List<ItemChildInfo>();
    }

    public sealed class ItemChildInfo
    {
        public int Index { get; set; }
        public string DisplayName { get; set; }
        public string ClassDisplayName { get; set; }
        public string Path { get; set; }
        public string SourceFile { get; set; }
        public int ChildCount { get; set; }
        public bool IsHidden { get; set; }
    }
}
