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
    [Description("Read-only results: statuses, assignees, item names/roots/paths; after clash_list_tests. Grouping invalidates handles; result names stay valid.")]
    [ToolCapabilities(ToolEffects.None, RequiresHost = true, RequiresDocument = true)]
    public Task<ClashListResultsResponse> ClashListResults(
        [Description("Test name: exact, else contains; empty=all.")] string testName = "",
        [Description("Result rows per page; max 50000.")] int limit = 500,
        [Description("Statuses: New, Active, Reviewed, Approved, Resolved.")] List<string> statusFilters = null,
        [Description("Include all statuses.")] bool includeAllStatuses = false,
        [Description("Zero-based result offset.")] int resultOffset = 0,
        [Description("Include item names and roots.")] bool includeItemNames = true,
        [Description("Include full item paths.")] bool includeItemPaths = false,
        [Description("Include assignee.")] bool includeAssignedTo = true,
        [Description("Include up to 20 newest comments.")] bool includeComments = false,
        [Description("Fold repeated rows.")] bool dedupe = false,
        [Description("Keep the first result per unordered pair of native items in each test, independent of point. Cannot be combined with dedupe.")] bool deduplicateByElementPair = false,
        [Description("Skip results when either primary path contains any listed literal substring. Case insensitive, up to 32.")] List<string> excludePathSubstrings = null,
        [Description("Include ignored results.")] bool includeIgnored = false,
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
