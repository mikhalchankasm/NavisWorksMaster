using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class NavisworksMeasureTools : NavisworksToolBase
{
    public NavisworksMeasureTools(NavisworksToolContext context)
        : base(context)
    {
    }

    [McpServerTool]
    [Description("Measures exact minimum 3D clearance between two model item sets (side A and side B) using Navisworks native geometry clearance without creating clash tests or mutating selection. Specify each side via exactly one of matchHandle, exact model-tree path, or selectionSet. Returns exact distance (mm and document units), closest 3D points on both sides, horizontal/vertical components, and AABB comparison distance.")]
    [ToolCapabilities(ToolEffects.None, RequiresHost = true, RequiresDocument = true)]
    public Task<MeasureMinDistanceResponse> MeasureMinDistance(
        [Description("Match handle for side A from find_items/find_root_items_by_name. Pass one of matchHandleA, pathA, or selectionSetA.")] string matchHandleA = "",
        [Description("Exact printed model-tree path for side A (e.g. 'Model.nwd / Area / Pipe').")] string pathA = "",
        [Description("Selection Set or Search Set name or folder path for side A.")] string selectionSetA = "",
        [Description("Match handle for side B from find_items/find_root_items_by_name. Pass one of matchHandleB, pathB, or selectionSetB.")] string matchHandleB = "",
        [Description("Exact printed model-tree path for side B.")] string pathB = "",
        [Description("Selection Set or Search Set name or folder path for side B.")] string selectionSetB = "",
        [Description("Measure to/from pipe/beam centerlines when available. Default false (surface-to-surface).")] bool useCenterlines = false,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.MeasureMinDistanceAsync(new MeasureMinDistanceRequest
        {
            MatchHandleA = matchHandleA,
            PathA = pathA,
            SelectionSetA = selectionSetA,
            MatchHandleB = matchHandleB,
            PathB = pathB,
            SelectionSetB = selectionSetB,
            UseCenterlines = useCenterlines,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }
}
