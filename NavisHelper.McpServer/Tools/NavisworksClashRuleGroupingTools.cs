using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class NavisworksClashRuleGroupingTools : NavisworksToolBase
{
    public NavisworksClashRuleGroupingTools(NavisworksToolContext context)
        : base(context)
    {
    }

    [McpServerTool]
    [Description("Groups clashes in one transaction via distance, element/suffix/dedup rules, template naming, sorting, and status masks. Dry-run.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<ClashGroupByRulesResponse> ClashGroupByRules(
        [Description("Test name (exact/contains); empty=all.")] string testName = "",
        [Description("Test names.")] List<string> testNames = null,
        [Description("Statuses; default New/Active.")] List<string> statusFilters = null,
        [Description("Include all statuses.")] bool includeAllStatuses = false,
        [Description("Include ignored clashes.")] bool includeIgnored = false,
        [Description("Only ungrouped clashes. Default true.")] bool ungroupedOnly = true,
        [Description("Always-merge distance, mm. Default 300.")] double alwaysMergeDistanceMm = ClashRuleGroupingEngine.DefaultAlwaysMergeDistanceMm,
        [Description("Shared-element distance, mm. Default 400.")] double sharedElementMergeDistanceMm = ClashRuleGroupingEngine.DefaultSharedElementMergeDistanceMm,
        [Description("Merge same pair at any distance.")] bool mergeSamePairAnyDistance = true,
        [Description("Merge same compact item at any distance.")] bool? mergeSameCompactElementAnyDistance = null,
        [Description("Compact item masks (e.g. VALVE, ОПОР).")] List<string> compactElementPatterns = null,
        [Description("Excluded compact masks (e.g. PIPE).")] List<string> excludeCompactElementPatterns = null,
        [Description("Suffixes stripped. Default [' ИЗОЛ'].")] List<string> stripElementNameSuffixes = null,
        [Description("none, approve_duplicates, skip_duplicates.")] string insulationDuplicateAction = "none",
        [Description("Exclude items matching name/path masks.")] List<string> excludeNameContains = null,
        [Description("Status for duplicates. Default Approved.")] string duplicateStatus = "Approved",
        [Description("Comment for approved duplicates.")] string duplicateComment = "Duplicate insulation clash",
        [Description("Sort: depth_desc, depth_asc, count_desc, z_desc, z_asc, name_asc.")] string sortBy = ClashRuleGroupingEngine.DefaultSortBy,
        [Description("Template. Default '{index:0000}_{testName}'.")] string groupNameTemplate = ClashRuleGroupingEngine.DefaultGroupNameTemplate,
        [Description("Starting index. Default 1.")] int startIndex = 1,
        [Description("Min clashes per group. Default 1.")] int minGroupSize = 1,
        [Description("Ordered name-mask status/comment rules.")] List<ClashRuleStatusAction> statusRules = null,
        [Description("Max results examined (max 100000).")] int maxResults = ClashRuleGroupingEngine.DefaultMaxResults,
        [Description("Max planned groups returned.")] int previewLimit = ClashRuleGroupingEngine.DefaultPreviewLimit,
        [Description("False previews; true applies changes.")] bool apply = false,
        [Description("Host instance_id.")] string instanceId = "",
        [Description("Navisworks version.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.ClashGroupByRulesAsync(new ClashGroupByRulesRequest
        {
            TestName = testName,
            TestNames = testNames ?? new List<string>(),
            StatusFilters = statusFilters ?? new List<string>(),
            IncludeAllStatuses = includeAllStatuses,
            IncludeIgnored = includeIgnored,
            UngroupedOnly = ungroupedOnly,
            AlwaysMergeDistanceMm = alwaysMergeDistanceMm,
            SharedElementMergeDistanceMm = sharedElementMergeDistanceMm,
            MergeSamePairAnyDistance = mergeSamePairAnyDistance,
            MergeSameCompactElementAnyDistance = mergeSameCompactElementAnyDistance,
            CompactElementPatterns = compactElementPatterns ?? new List<string>(),
            ExcludeCompactElementPatterns = excludeCompactElementPatterns ?? new List<string>(),
            StripElementNameSuffixes = stripElementNameSuffixes ?? new List<string>(),
            InsulationDuplicateAction = insulationDuplicateAction,
            ExcludeNameContains = excludeNameContains ?? new List<string>(),
            DuplicateStatus = duplicateStatus,
            DuplicateComment = duplicateComment,
            SortBy = sortBy,
            GroupNameTemplate = groupNameTemplate,
            StartIndex = startIndex,
            MinGroupSize = minGroupSize,
            StatusRules = statusRules ?? new List<ClashRuleStatusAction>(),
            MaxResults = maxResults,
            PreviewLimit = previewLimit,
            Apply = apply,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }
}
