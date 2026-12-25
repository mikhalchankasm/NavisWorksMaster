using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class QuantificationTools : NavisworksToolBase
{
    public QuantificationTools(NavisworksToolContext context) : base(context) { }

    [McpServerTool]
    [Description("Lists Quantification Workbook items with row-ID paging and optional variables. Read-only; no UI activation or export.")]
    [ToolCapabilities(ToolEffects.None, RequiresHost = true, RequiresDocument = true)]
    public Task<QuantificationResponse> QuantificationListItems(
        [Description("Return rows after this row ID; nonnegative, 0 starts paging.")] long afterRowId = 0,
        [Description("Page limit, 1..100.")] int limit = 50,
        [Description("Literal case-insensitive item name substring; empty means all.")] string nameContains = "",
        [Description("Exact case-sensitive WBS code. Empty means all.")] string wbs = "",
        [Description("Exact item row ID; null means all.")] long? rowId = null,
        [Description("Include SDK display values and active units for each returned item.")] bool includeVariables = false,
        [Description("Target instance ID or doc:/title: alias.")] string instanceId = "",
        [Description("Target Navisworks version; empty selects normally.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default) =>
        _hostBridgeClient.QuantificationListItemsAsync(new QuantificationRequest
        {
            AfterRowId = afterRowId, Limit = limit, NameContains = nameContains, Wbs = wbs,
            RowId = rowId, IncludeVariables = includeVariables,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
}
