using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class NavisworksSelectionTools : NavisworksToolBase
{
    public NavisworksSelectionTools(NavisworksToolContext context)
        : base(context)
    {
    }

    [McpServerTool]
    [Description("Preview or apply a permanent world transform to current selection, excluding descendants of selected ancestors. Never automatically repeat an incremental transform.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<TransformItemsResponse> TransformItems(
        [Description("translate, rotate or scale.")] string operation,
        [Description("Translation [dx,dy,dz] in mm, rotation [degrees], or positive scale [sx,sy,sz].")] double[] values,
        [Description("World x, y or z. Required for rotate only.")] string axis = "",
        [Description("World pivot [x,y,z] in mm, required for scale and rotate only.")] double[] pivotMm = null,
        [Description("False previews. True applies the requested change.")] bool apply = false,
        [Description("Optional explicit Navisworks host instance ID.")] string instanceId = "",
        [Description("Optional Navisworks version when exactly one host matches.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.TransformItemsAsync(new TransformItemsRequest
        {
            Operation = operation, Values = values, Axis = axis, PivotMm = pivotMm,
            Apply = apply,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Read or change the host selection resolution for future picks. Preview by default. Does not change the current selection. Check effective after apply.")]
    [ToolCapabilities(ToolEffects.Host, RequiresHost = true, RequiresDocument = true)]
    public Task<SelectionResolutionResponse> SelectionResolution(
        [Description("get, file, layer, first_object, last_unique, last_object or geometry.")] string mode,
        [Description("False previews. True applies the requested change.")] bool apply = false,
        [Description("Optional explicit Navisworks host instance ID.")] string instanceId = "",
        [Description("Optional Navisworks version when exactly one host matches.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.SelectionResolutionAsync(new SelectionResolutionRequest
        {
            Mode = mode,
            Apply = apply,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Returns read-only status of the current Navisworks selection: selected item count and optional combined bounding box. Use before visibility or view operations to verify what is selected.")]
    [ToolCapabilities(ToolEffects.None, RequiresHost = true, RequiresDocument = true)]
    public Task<SelectionStatusResponse> SelectionStatus(
        [Description("Include the combined selection bounding box. Default is true.")] bool includeBoundingBox = true,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.SelectionStatusAsync(new SelectionStatusRequest
        {
            IncludeBoundingBox = includeBoundingBox,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Returns display names for the current Navisworks selection in copy-ready order. Use this when the user asks to copy, list, export, or summarize selected object names. Optional path/source fields help disambiguate repeated names. A page also stops at about 80 KB (budgetTruncated). When truncated, call again with offset=nextOffset.")]
    [ToolCapabilities(ToolEffects.None, RequiresHost = true, RequiresDocument = true)]
    public Task<SelectionCopyNamesResponse> SelectionCopyNames(
        [Description("Maximum selected items to return. Default is 10000, maximum is 100000.")] int limit = 10000,
        [Description("Include full item paths. Default is false.")] bool includePaths = false,
        [Description("Include source file names when available. Default is false.")] bool includeSourceFiles = false,
        [Description("Zero-based selection position to start at; pass nextOffset.")] int offset = 0,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.SelectionCopyNamesAsync(new SelectionCopyNamesRequest
        {
            Limit = limit,
            IncludePaths = includePaths,
            IncludeSourceFiles = includeSourceFiles,
            Offset = offset,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Returns a read-only preview of currently selected top-level Navisworks items: display name, class, path, source file, hidden state, child count, and optional per-item bounding boxes. It does not traverse descendants.")]
    [ToolCapabilities(ToolEffects.None, RequiresHost = true, RequiresDocument = true)]
    public Task<SelectedItemsPreviewResponse> SelectedItemsPreview(
        [Description("Maximum selected items to return. Default is 20, maximum is 100.")] int limit = 20,
        [Description("Include per-item bounding boxes. Default is false because bounding boxes can be expensive on large selections.")] bool includeBoundingBoxes = false,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.SelectedItemsPreviewAsync(new SelectedItemsPreviewRequest
        {
            Limit = limit,
            IncludeBoundingBoxes = includeBoundingBoxes,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Returns currently selected Navisworks items with their structured parent chain from model root to each selected item. Use when the user asks for selected objects, their owners, parents, hierarchy, or structure up to the top; the response is suitable for exporting to text or JSON.")]
    [ToolCapabilities(ToolEffects.None, RequiresHost = true, RequiresDocument = true)]
    public Task<SelectedItemsAncestryResponse> SelectedItemsAncestry(
        [Description("Maximum selected items to return. Default is 20, maximum is 100.")] int limit = 20,
        [Description("Include bounding boxes for each chain node. Default is false because bounding boxes can be expensive on large selections.")] bool includeBoundingBoxes = false,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.SelectedItemsAncestryAsync(new SelectedItemsAncestryRequest
        {
            Limit = limit,
            IncludeBoundingBoxes = includeBoundingBoxes,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Returns the full current Navisworks selection as either a merged parent tree or a flat list. It reads Application.ActiveDocument.CurrentSelection without changing selection, supports more than 100 selected items, and includes selected counts/truncation flags. A page also stops at about 80 KB (budgetTruncated). When truncated, call again with offset=nextOffset.")]
    [ToolCapabilities(ToolEffects.None, RequiresHost = true, RequiresDocument = true)]
    public Task<SelectedItemsTreeResponse> SelectedItemsTree(
        [Description("Maximum selected items to return. Default is 10000, maximum is 100000. If selection is larger, response.truncated is true.")] int maxItems = 10000,
        [Description("Zero-based position in the selection of the first item to return. Pass nextOffset from the previous page. Default is 0.")] int offset = 0,
        [Description("Optional maximum path depth to return from model root. Omit for full chains.")] int? maxDepth = null,
        [Description("Response format: tree or flat. Default is tree.")] string format = "tree",
        [Description("Include bounding boxes for returned nodes/items. Default is false because bounding boxes can be expensive on large selections.")] bool includeBoundingBoxes = false,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.SelectedItemsTreeAsync(new SelectedItemsTreeRequest
        {
            MaxItems = maxItems,
            Offset = offset,
            MaxDepth = maxDepth,
            Format = format,
            IncludeBoundingBoxes = includeBoundingBoxes,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Selects or deselects previously matched Navisworks items by opaque match handles. Supports mode='replace' (default), " +
        "'add', or 'remove' (deselect handles from the current selection). Pass clear=true without matchHandles to clear the current selection. " +
        "Alternatively use mode='all' or mode='invert' without matchHandles or clear=true. Selection changes immediately. " +
        "Use mode='instances' for native instances, mode='same_name' for native Item Name, or mode='same_type' for native Item Type " +
        "based on the current selection, without handles or clear. Expansion limits and input errors stop before replacement.")]
    [ToolCapabilities(ToolEffects.View, RequiresHost = true, RequiresDocument = true)]
    public Task<SelectItemsResponse> SelectItems(
        [Description("Opaque match handles returned by find_items.")] List<string> matchHandles = null,
        [Description("True clears the current selection; pass no matchHandles. Default is false.")] bool clear = false,
        [Description("Selection update mode: 'replace' (default), 'add' (append to current selection), or 'remove' (deselect from current selection). " +
            "Without handles or clear: all selects everything, invert selects the complement. " +
            "instances, same_name, same_type replace selection with related items from the current selection.")] string mode = "replace",
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.SelectItemsAsync(new SelectItemsRequest
        {
            MatchHandles = matchHandles ?? new List<string>(),
            Clear = clear,
            Mode = mode,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

}
