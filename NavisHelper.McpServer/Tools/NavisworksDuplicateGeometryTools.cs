using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.McpServer.Tools;

internal sealed class NavisworksDuplicateGeometryTools : NavisworksToolBase
{
    public NavisworksDuplicateGeometryTools(NavisworksToolContext context) : base(context) { }

    [McpServerTool]
    [Description("Finds possible duplicates by bounding box and primitive count. The first 25 groups per page have a matchHandle for select_items. Read-only.")]
    [ToolCapabilities(ToolEffects.None, RequiresHost = true, RequiresDocument = true)]
    public Task<FindDuplicateGeometryResponse> FindDuplicateGeometry(
        [Description("Match handles from find_items or other queries; pass these or useSelection=true, not both.")] List<string> matchHandles = null,
        [Description("Scan the current selection instead of matchHandles. Default false.")] bool useSelection = false,
        [Description("Rounding grid for bounding boxes in model units (0.01 = 1 cm in a metre model); 0.0001-1.")] double gridSize = 0.01,
        [Description("Grouping mode: all, within_root or across_roots. Default all.")] string mode = "all",
        [Description("Maximum returned groups, clamped to 1-1000 with at most 2000 preview paths per page. Handles for the first 25. Default 50.")] int maxGroups = 50,
        [Description("Zero-based group offset. Use nextOffset while groupsTruncated is true. Keep scope unchanged.")] int offset = 0,
        [Description("Preview paths per group, clamped to 1-20. Default 5.")] int previewPerGroup = 5,
        [Description("Leave out groups whose items share parent and name (E3D fitting pairs). Default false.")] bool excludeSameParentAndName = false,
        [Description("Positive tolerance in mm for each box coordinate against a fixed representative. Overrides gridSize.")] double? toleranceMm = null,
        [Description("Skip display names containing any listed literal substring, case insensitive. Up to 32 patterns.")] List<string> excludeNamePatterns = null,
        [Description("Optional explicit Navisworks host instance_id.")] string instanceId = "",
        [Description("Optional Navisworks version, when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        if (!DuplicateGeometryModes.TryNormalize(mode, out var normalizedMode))
            throw new InvalidOperationException(ErrorCodes.SchemaViolation + ": mode must be all, within_root or across_roots.");
        var error = DuplicateGeometryRules.ValidateOptions(toleranceMm, excludeNamePatterns);
        if (error != null) throw new InvalidOperationException(ErrorCodes.SchemaViolation + ": " + error);
        return _hostBridgeClient.FindDuplicateGeometryAsync(new FindDuplicateGeometryRequest
        {
            MatchHandles = matchHandles,
            UseSelection = useSelection,
            GridSize = gridSize,
            ToleranceMm = toleranceMm,
            ExcludeNamePatterns = excludeNamePatterns,
            Mode = normalizedMode,
            MaxGroups = maxGroups,
            Offset = offset,
            PreviewPerGroup = previewPerGroup,
            ExcludeSameParentAndName = excludeSameParentAndName,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }
}
