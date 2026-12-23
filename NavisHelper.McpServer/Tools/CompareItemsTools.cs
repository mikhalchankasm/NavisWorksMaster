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
    [Description("Compare two single-item handles in the active document. Return native counts by side. Only explicit apply changes selection. Large native comparisons may block.")]
    [ToolCapabilities(ToolEffects.View, RequiresHost = true, RequiresDocument = true)]
    public Task<CompareItemsResponse> CompareItems(
        [Description("First current single-item match handle.")] string leftHandle,
        [Description("Second distinct single-item match handle.")] string rightHandle,
        [Description("name, unique_id, geometry.")] string matchBy = "name",
        [Description("geometry, properties (defaults), name, type, transform, material.")] string[] compare = null,
        [Description("none, different or unmatched. The latter two allow selection replacement with apply.")] string select = "none",
        [Description("False previews. True applies the requested change.")] bool apply = false,
        [Description("Optional explicit Navisworks host instance ID.")] string instanceId = "",
        [Description("Optional Navisworks version when exactly one host matches.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.CompareItemsAsync(new CompareItemsRequest
        {
            LeftHandle = leftHandle, RightHandle = rightHandle, MatchBy = matchBy, Compare = compare, Select = select,
            Apply = apply,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }
}
