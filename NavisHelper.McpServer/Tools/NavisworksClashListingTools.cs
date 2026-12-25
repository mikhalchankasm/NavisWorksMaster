using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.McpServer.Tools;

internal sealed class NavisworksClashListingTools : NavisworksToolBase
{
    public NavisworksClashListingTools(NavisworksToolContext context)
        : base(context)
    {
    }

    [McpServerTool]
    [Description("Lists tests and per-test clash counts/metrics (tests[].total). Read-only.")]
    [ToolCapabilities(ToolEffects.None, RequiresHost = true, RequiresDocument = true)]
    public Task<ClashListTestsResponse> ClashListTests(
        [Description("Tests per page; max 10000.")] int limit = 200,
        [Description("Zero-based offset. Default 0.")] int offset = 0,
        [Description("Test-name prefix filter.")] string namePrefix = "",
        [Description("Test-name contains filter.")] string nameContains = "",
        [Description("Include per-status counts; false = fast totals only.")] bool includeStatusCounts = true,
        [Description("Include groupCount, ungroupedCount, maxDepthMm.")] bool includeSummaryMetrics = false,
        [Description("Host instance_id.")] string instanceId = "",
        [Description("Navisworks version.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.ClashListTestsAsync(new ClashListTestsRequest
        {
            Limit = limit,
            Offset = offset,
            NamePrefix = namePrefix,
            NameContains = nameContains,
            IncludeStatusCounts = includeStatusCounts,
            IncludeSummaryMetrics = includeSummaryMetrics,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Results after clash_list_tests. Grouping invalidates handles but preserves result names.")]
    [ToolCapabilities(ToolEffects.None, RequiresHost = true, RequiresDocument = true)]
    public Task<ClashListResultsResponse> ClashListResults(
        [Description("Test name: exact, else contains; empty=all.")] string testName = "",
        [Description("Rows/page, max 50000.")] int limit = 500,
        [Description("Statuses: New, Active, Reviewed, Approved, Resolved.")] List<string> statusFilters = null,
        [Description("All statuses.")] bool includeAllStatuses = false,
        [Description("Zero-based offset.")] int resultOffset = 0,
        [Description("Names and roots.")] bool includeItemNames = true,
        [Description("Full paths.")] bool includeItemPaths = false,
        [Description("Assignee.")] bool includeAssignedTo = true,
        [Description("Up to 20 latest comments.")] bool includeComments = false,
        [Description("Literal comment body search, ordinal case-insensitive, max 256 chars; implies matching previews.")] string commentContains = "",
        [Description("Fold repeated rows.")] bool dedupe = false,
        [Description("First row per unordered item pair per test. Requires dedupe=false.")] bool deduplicateByElementPair = false,
        [Description("Skip either path matching any of 32 case-insensitive substrings.")] List<string> excludePathSubstrings = null,
        [Description("Ignored rows.")] bool includeIgnored = false,
        [Description("Host instance_id.")] string instanceId = "",
        [Description("Navisworks version.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.ClashListResultsAsync(new ClashListResultsRequest
        {
            TestName = testName,
            Limit = limit,
            StatusFilters = statusFilters ?? new List<string>(),
            IncludeAllStatuses = includeAllStatuses,
            ResultOffset = resultOffset,
            IncludeItemNames = includeItemNames,
            IncludeItemPaths = includeItemPaths,
            IncludeAssignedTo = includeAssignedTo,
            IncludeComments = includeComments,
            CommentContains = commentContains,
            Dedupe = dedupe,
            DeduplicateByElementPair = deduplicateByElementPair,
            ExcludePathSubstrings = excludePathSubstrings,
            IncludeIgnored = includeIgnored,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Read-only problem-zone clusters. hybrid splits object pairs by clash-point distance without reliable discipline/architecture classification. For real groups: clash_group_by_proximity.")]
    [ToolCapabilities(ToolEffects.None, RequiresHost = true, RequiresDocument = true)]
    public Task<ClashListClustersResponse> ClashListClusters(
        [Description("Test name: exact, else contains; empty=all.")] string testName = "",
        [Description("Test names; empty with testName empty means all.")] List<string> testNames = null,
        [Description("Statuses; omitted=New/Active; all: includeAllStatuses=true.")] List<string> statusFilters = null,
        [Description("Include all statuses instead of New/Active.")] bool includeAllStatuses = false,
        [Description("hybrid: object pairs split by distance; object_pair; spatial.")] string groupMode = "hybrid",
        [Description("Spatial split/group distance, mm.")] double clusterDistanceMm = 300,
        [Description("Maximum clusters to return. Default is 100, maximum is 5000.")] int limit = 100,
        [Description("Sorted cluster offset, zero-based; page: nextResultOffset/hasMoreClusters.")] int resultOffset = 0,
        [Description("Preview rows per cluster; max 50.")] int previewRowsPerCluster = 5,
        [Description("Filtered raw results before truncation; max 50000.")] int maxResults = 500,
        [Description("Exclude if either side name/path contains any value.")] List<string> excludeItemNameContains = null,
        [Description("compact omits long previewRows paths; full includes them.")] string verbosity = "compact",
        [Description("Include results marked by NavisHelper ignore rules. Default is false.")] bool includeIgnored = false,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.ClashListClustersAsync(new ClashListClustersRequest
        {
            TestName = testName,
            TestNames = testNames ?? new List<string>(),
            StatusFilters = statusFilters ?? new List<string>(),
            IncludeAllStatuses = includeAllStatuses,
            GroupMode = groupMode,
            ClusterDistanceMm = clusterDistanceMm,
            Limit = limit,
            ResultOffset = resultOffset,
            PreviewRowsPerCluster = previewRowsPerCluster,
            MaxResults = maxResults,
            ExcludeItemNameContains = excludeItemNameContains ?? new List<string>(),
            Verbosity = verbosity,
            IncludeIgnored = includeIgnored,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

}
