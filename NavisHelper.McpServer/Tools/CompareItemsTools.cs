using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class CompareItemsTools : NavisworksToolBase
{
    public CompareItemsTools(NavisworksToolContext context)
        : base(context)
    {
    }

    [McpServerTool]
    [Description("Compare two single-item handles in the active document. Return native counts by side. Only explicit apply changes selection. Large native comparisons may block. " +
        "Alternatively supply two model root indices or exactly two selected items. Request result pages with resultKind and side.")]
    [ToolCapabilities(ToolEffects.View, RequiresHost = true, RequiresDocument = true)]
    public Task<CompareItemsResponse> CompareItems(
        [Description("First current single-item match handle; omit for roots or selection.")] string leftHandle = "",
        [Description("Second distinct single-item match handle; omit for roots or selection.")] string rightHandle = "",
        [Description("name, unique_id, geometry.")] string matchBy = "name",
        [Description("geometry, properties (defaults), name, type, transform, material.")] string[] compare = null,
        [Description("none, different or unmatched. The latter two allow selection replacement with apply.")] string select = "none",
        [Description("False previews. True applies the requested change.")] bool apply = false,
        [Description("Optional explicit Navisworks host instance ID.")] string instanceId = "",
        [Description("Optional Navisworks version when exactly one host matches.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default,
        [Description("Compare exactly two selected items, in returned selection order. Exclusive with handles and root indices.")] bool useSelection = false,
        [Description("Zero-based left index in active document.Models; use list_root_items modelIndex at depth 0.")] int? leftRootIndex = null,
        [Description("Zero-based distinct right model index. Root names may be duplicated.")] int? rightRootIndex = null,
        [Description("none (counts only), different or unmatched; pages contain actual items without inferred partners.")] string resultKind = "none",
        [Description("Result page side: left or right.")] string side = "left",
        [Description("Zero-based result offset; continuation requires fingerprint.")] int offset = 0,
        [Description("Maximum rows, 1..200.")] int pageSize = 100,
        [Description("Fingerprint from a previous page. Changed inputs, criteria or result membership/order require restarting.")] string fingerprint = null,
        [Description("Read-only review of filtered AR/KR opening inventories in aligned mm coordinates. Omit native inputs.")] OpeningReviewRequest openingReview = null)
    {
        return _hostBridgeClient.CompareItemsAsync(new CompareItemsRequest
        {
            LeftHandle = leftHandle, RightHandle = rightHandle, MatchBy = matchBy, Compare = compare, Select = select,
            Apply = apply, OpeningReview = openingReview,
            UseSelection = useSelection, LeftRootIndex = leftRootIndex, RightRootIndex = rightRootIndex,
            ResultKind = resultKind, Side = side, Offset = offset, PageSize = pageSize, Fingerprint = fingerprint,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }
}
