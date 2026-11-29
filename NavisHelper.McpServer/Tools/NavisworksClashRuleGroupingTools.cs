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
    [Description("Groups clashes in one transaction using tiered distance, shared/compact-element rules, suffix normalization, template naming, sorting, and name-mask status/comment rules. Dry-run by default.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<ClashGroupByRulesResponse> ClashGroupByRules(
        [Description("Test name (exact or contains); empty=all.")] string testName = "",
        [Description("Optional list of test names.")] List<string> testNames = null,
        [Description("Statuses; default New/Active.")] List<string> statusFilters = null,
        [Description("Include all statuses.")] bool includeAllStatuses = false,
        [Description("Include ignored clashes.")] bool includeIgnored = false,
        [Description("Only ungrouped clashes. Default true.")] bool ungroupedOnly = true,
        [Description("Always-merge 3D point distance, mm. Default 300.")] double alwaysMergeDistanceMm = ClashRuleGroupingEngine.DefaultAlwaysMergeDistanceMm,
        [Description("Shared-element merge distance, mm. Default 400.")] double sharedElementMergeDistanceMm = ClashRuleGroupingEngine.DefaultSharedElementMergeDistanceMm,
        [Description("Merge same element pair at any distance. Default true.")] bool mergeSamePairAnyDistance = true,
        [Description("Merge same compact element at any distance.")] bool? mergeSameCompactElementAnyDistance = null,
        [Description("Compact-element name/path masks (e.g. VALVE, ОПОР).")] List<string> compactElementPatterns = null,
        [Description("Patterns excluded from compact (e.g. PIPE, ТРУБ).")] List<string> excludeCompactElementPatterns = null,
        [Description("Suffixes stripped before matching. Default [' ИЗОЛ'].")] List<string> stripElementNameSuffixes = null,
        [Description("Sort: depth_desc, depth_asc, count_desc, z_desc, z_asc, name_asc.")] string sortBy = ClashRuleGroupingEngine.DefaultSortBy,
        [Description("Group name template. Default '{index:0000}_{testName}'.")] string groupNameTemplate = ClashRuleGroupingEngine.DefaultGroupNameTemplate,
        [Description("Starting group index. Default 1.")] int startIndex = 1,
        [Description("Minimum clashes per group. Default 1.")] int minGroupSize = 1,
        [Description("Ordered name-mask status/comment rules ({namePattern, status, comment, assignedTo, matchTarget, excludeFromGrouping}).")] List<ClashRuleStatusAction> statusRules = null,
        [Description("Max results examined (up to 100000).")] int maxResults = ClashRuleGroupingEngine.DefaultMaxResults,
        [Description("Max planned groups returned inline.")] int previewLimit = ClashRuleGroupingEngine.DefaultPreviewLimit,
        [Description("False previews; true creates groups and applies status rules.")] bool apply = false,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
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
