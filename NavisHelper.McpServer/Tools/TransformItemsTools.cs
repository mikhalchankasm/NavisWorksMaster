using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class TransformItemsTools : NavisworksToolBase
{
    public TransformItemsTools(NavisworksToolContext context)
        : base(context)
    {
    }

    [McpServerTool]
    [Description("Preview or apply a permanent world transform to current selection, excluding descendants of selected ancestors. Never automatically repeat an incremental transform.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<TransformItemsResponse> TransformItems(
        [Description("translate, rotate, scale or snap.")] string operation,
        [Description("Translation [dx,dy,dz] or snap target [x,y,z] in mm, rotation [degrees], or positive scale [sx,sy,sz].")] double[] values,
        [Description("World x, y or z. Required for rotate only. Optional axis lock for snap.")] string axis = "",
        [Description("World [x,y,z] in mm. Required as pivot for scale and rotate, or as source anchor for snap. Omit only for translate.")] double[] pivotMm = null,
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
}
