using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class NavisworksFindItemsJobTools : NavisworksToolBase
{
    public NavisworksFindItemsJobTools(NavisworksToolContext context)
        : base(context)
    {
    }

    [McpServerTool]
    [Description("Starts an asynchronous, UI-yielding chunked find_items search job and returns immediately with operationId and instanceId. Supports whole_model or scoped searches and handlePerCondition without hitting the 55-second synchronous timeout. Poll find_items_status and cancel with cancel_find_items, passing the returned instanceId to both.")]
    [ToolCapabilities(ToolEffects.LocalState, RequiresHost = true, RequiresDocument = true)]
    public Task<FindItemsJobStatusResponse> StartFindItems(
        [Description("Simple scalar query to search for.")] string query = "",
        [Description("Alias for query. Pass query or value, not both.")] string value = "",
        [Description("Simple-mode comparison: equals, not_equals, contains, starts_with, ends_with, wildcard, defined, not_defined.")] string comparison = FindItemsComparisons.Contains,
        [Description("Simple-mode category display name. Default is Item.")] string category = "Item",
        [Description("Simple-mode property display name. Default is Name.")] string property = "Name",
        [Description("Optional grouped search (max 1 search) with combineOperator all/any and conditions.")] List<FindItemsSearch> searches = null,
        [Description("Maximum preview rows per logical match.")] int previewLimit = 10,
        [Description("Search scope: whole_model, current_selection, under_handle, or under_named_node.")] string scope = "",
        [Description("Match handle for scope=under_handle.")] string scopeHandle = "",
        [Description("Exact container-node name for scope=under_named_node. Model filenames prefer depth 0/1 over deeper matches. " +
            "For files use find_root_items_by_name(modelFilesOnly=true) then scope=under_handle.")] string scopeNodeName = "",
        [Description("Exact model-tree path for scope=under_named_node.")] string scopeNodePath = "",
        [Description("Match traversal: all or first.")] string matchDepth = "",
        [Description("Return counts, depthHistogram, and sample values without creating match handles.")] bool countOnly = false,
        [Description("Simple-mode string option. Default true.")] bool ignoreCase = true,
        [Description("Simple-mode string option. Default false.")] bool ignoreDiacritics = false,
        [Description("Simple-mode string option. Default false.")] bool ignoreCharWidth = false,
        [Description("Return one match handle per condition for one OR search of 2 to 1000 conditions, without countOnly.")] bool handlePerCondition = false,
        [Description("Maximum nodes scanned per UI chunk (100..50000). Default 5000.")] int chunkMaxItems = FindItemsJobRules.DefaultChunkMaxItems,
        [Description("Maximum milliseconds per UI chunk (20..1000). Default 150.")] int chunkMaxMs = FindItemsJobRules.DefaultChunkMaxMs,
        [Description("Maximum total nodes to scan before stopping (up to 20000000). Default 5000000.")] int maxScannedItems = FindItemsJobRules.DefaultMaxScannedItems,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(query) && !string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException(ErrorCodes.SchemaViolation + ": pass query or value, not both.");
        var effectiveQuery = string.IsNullOrWhiteSpace(value) ? query : value;

        return _hostBridgeClient.StartFindItemsAsync(new StartFindItemsJobRequest
        {
            Search = new FindItemsRequest
            {
                Query = effectiveQuery,
                Queries = new List<string>(),
                Comparison = comparison,
                Category = category,
                Property = property,
                Searches = searches ?? new List<FindItemsSearch>(),
                PreviewLimit = previewLimit,
                Scope = scope,
                ScopeHandle = scopeHandle,
                ScopeNodeName = scopeNodeName,
                ScopeNodePath = scopeNodePath,
                MatchDepth = matchDepth,
                CountOnly = countOnly,
                HandlePerCondition = handlePerCondition,
                IgnoreCase = ignoreCase,
                IgnoreDiacritics = ignoreDiacritics,
                IgnoreCharWidth = ignoreCharWidth,
            },
            ChunkMaxItems = chunkMaxItems,
            ChunkMaxMs = chunkMaxMs,
            MaxScannedItems = maxScannedItems,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Returns running, completed, failed, or canceled for a job started by start_find_items, with scanned/matched counts and the final FindItemsResponse (including matchHandle and conditionMatches) when completed. Read-only, bypasses host_busy.")]
    [ToolCapabilities(ToolEffects.None, RequiresHost = true, RequiresDocument = false)]
    public Task<FindItemsJobStatusResponse> FindItemsStatus(
        [Description("Operation id returned by start_find_items.")] string operationId,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.FindItemsStatusAsync(
            new FindItemsJobStatusRequest { OperationId = operationId },
            cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Requests cancellation of a background search started by start_find_items. Bypasses host_busy and takes effect before the next UI chunk, releasing intermediate wrappers cleanly.")]
    [ToolCapabilities(ToolEffects.LocalState, RequiresHost = true, RequiresDocument = false)]
    public Task<FindItemsJobStatusResponse> CancelFindItems(
        [Description("Operation id returned by start_find_items.")] string operationId,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.CancelFindItemsAsync(
            new CancelFindItemsJobRequest { OperationId = operationId },
            cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }
}
