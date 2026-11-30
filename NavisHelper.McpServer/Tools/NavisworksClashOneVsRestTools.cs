using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.McpServer.Tools;

internal sealed class NavisworksClashOneVsRestTools : NavisworksToolBase
{
    public NavisworksClashOneVsRestTools(NavisworksToolContext context) : base(context) { }

    [McpServerTool]
    [Description("One node vs its siblings (pairs) or all siblings (single). Creates Selection Sets or binds directly (createSelectionSets=false in pairs mode). Dry-run; never runs tests.")]
    [ToolCapabilities(ToolEffects.Document | ToolEffects.LocalState, RequiresHost = true, RequiresDocument = true)]
    public Task<ClashOneVsRestResponse> ClashOneVsRest(
        [Description("Handle for target node; preferred for deep nodes.")] string targetMatchHandle = "",
        [Description("Exact node path if targetMatchHandle empty.")] string targetPath = "",
        [Description("pairs: test/sibling; single: one test vs all siblings.")] string mode = ClashOneVsRestPlanner.ModePairs,
        [Description("False previews; true creates sets/tests.")] bool apply = false,
        [Description("Sibling-name include masks (*, ?).")] List<string> includeNameMasks = null,
        [Description("Sibling-name exclude masks (*, ?).")] List<string> excludeNameMasks = null,
        [Description("Include hidden siblings. Default true.")] bool includeHidden = true,
        [Description("Selection Sets folder, '/'-separated.")] string setFolder = "",
        [Description("{a}, {b}, {index} test name template.")] string pairNameTemplate = ClashOneVsRestPlanner.DefaultPairNameTemplate,
        [Description("hard, hard_conservative, clearance, duplicate.")] string testType = "hard",
        [Description("Tolerance, mm. Default 1.")] double toleranceMm = ClashOneVsRestPlanner.DefaultToleranceMm,
        [Description("[{nameMask,testType,toleranceMm}] overrides.")] List<ClashOneVsRestOverride> pairOverrides = null,
        [Description("Skip siblings whose BBox misses target.")] bool bboxPrefilter = false,
        [Description("True creates Selection Sets; false binds via modelPath (pairs mode).")] bool createSelectionSets = true,
        [Description("Replace same-name sets/tests.")] bool overwriteExisting = false,
        [Description("Max planned tests (max 500). Default 200.")] int limit = 200,
        [Description("Host instance_id.")] string instanceId = "",
        [Description("Navisworks version.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.ClashOneVsRestAsync(new ClashOneVsRestRequest
        {
            Apply = apply,
            TargetMatchHandle = targetMatchHandle,
            TargetPath = targetPath,
            Mode = mode,
            IncludeNameMasks = includeNameMasks ?? new List<string>(),
            ExcludeNameMasks = excludeNameMasks ?? new List<string>(),
            IncludeHidden = includeHidden,
            SetFolder = setFolder,
            PairNameTemplate = pairNameTemplate,
            TestType = testType,
            ToleranceMm = toleranceMm,
            PairOverrides = pairOverrides ?? new List<ClashOneVsRestOverride>(),
            BboxPrefilter = bboxPrefilter,
            CreateSelectionSets = createSelectionSets,
            OverwriteExisting = overwriteExisting,
            Limit = limit,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }
}
