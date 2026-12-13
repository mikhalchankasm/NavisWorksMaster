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
    [Description("Measures exact minimum 3D clearance between two model item sets (side A and side B) using Navisworks native geometry clearance with automatic exact BBOX pre-filtering. Above 2000 geometry items/side or 50000 pairs after pre-filtering, fails fast with too_heavy unless allowHeavy=true. Also reports contactKind ('separated', 'touching', or 'penetrating_or_touching' with bboxOverlapDepthMm at 0 mm).")]
    [ToolCapabilities(ToolEffects.None, RequiresHost = true, RequiresDocument = true)]
    public Task<MeasureMinDistanceResponse> MeasureMinDistance(
        [Description("Match handle for side A from find_items/find_root_items_by_name. Pass one of matchHandleA, pathA, or selectionSetA.")] string matchHandleA = "",
        [Description("Exact printed model-tree path for side A (e.g. 'Model.nwd / Area / Pipe').")] string pathA = "",
        [Description("Selection Set or Search Set name or folder path for side A.")] string selectionSetA = "",
        [Description("Match handle for side B from find_items/find_root_items_by_name. Pass one of matchHandleB, pathB, or selectionSetB.")] string matchHandleB = "",
        [Description("Exact printed model-tree path for side B.")] string pathB = "",
        [Description("Selection Set or Search Set name or folder path for side B.")] string selectionSetB = "",
        [Description("Measure to/from pipe/beam centerlines when available. Default false (surface-to-surface).")] bool useCenterlines = false,
        [Description("Allow running native clearance above the default 2000 items/side or 50000 pairs limit (still capped at 25000/side). Default false.")] bool allowHeavy = false,
        [Description("Optional BBOX cutoff radius in mm: skip items whose bounding box is farther than this radius from the opposite side.")] double? maxSearchRadiusMm = null,
        [Description("Optional cooperative deadline in seconds (1-180) for pre-filtering and clearance.")] int? maxSeconds = null,
        [Description("Select the smaller of two verified nested sibling cylinders per multi-leaf side. Refuses ambiguity. No material inference.")] bool preferInnerCylinder = false,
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
            AllowHeavy = allowHeavy,
            MaxSearchRadiusMm = maxSearchRadiusMm,
            MaxSeconds = maxSeconds,
            PreferInnerCylinder = preferInnerCylinder,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }
}
