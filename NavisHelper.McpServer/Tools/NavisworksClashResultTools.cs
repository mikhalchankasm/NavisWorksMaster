using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class NavisworksClashResultTools : NavisworksToolBase
{
    private const int BackgroundHostTimeoutMs = ProtocolConstants.MaximumHostRequestTimeoutMilliseconds;
    private readonly HostBackgroundJobStore _jobs;

    public NavisworksClashResultTools(NavisworksToolContext context, HostBackgroundJobStore jobs)
        : base(context)
    {
        _jobs = jobs;
    }

    [McpServerTool]
    [Description("Creates real groups by formula; dry-run. Paged groups: plannedGroupCount, returnedGroupCount, groupsTruncated, nextGroupOffset.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<ClashGroupResultsResponse> ClashGroupResults(
        [Description("False previews; true creates/updates groups.")] bool apply = false,
        [Description("Required test name. Exact match is preferred; otherwise contains-match is used.")] string testName = "",
        [Description("Optional list of test names. Use when grouping several explicit tests.")] List<string> testNames = null,
        [Description("Test handles from clash_list_tests.")] List<string> testHandles = null,
        [Description("Statuses; omitted=New/Active; all: includeAllStatuses=true.")] List<string> statusFilters = null,
        [Description("Include all statuses instead of New/Active.")] bool includeAllStatuses = false,
        [Description("Clash side used for grouping: A or B. Default is B.")] string groupBySide = "B",
        [Description("ancestor, root (appended model, depth-independent), source_file.")] string groupBy = "ancestor",
        [Description("Parent levels above clash item; 0=item itself.")] int ancestorLevelsUp = 1,
        [Description("owner_name or owner_path (separates same-name owners).")] string groupNameMode = "owner_name",
        [Description("Optional prefix added to each generated ClashResultGroup name.")] string groupNamePrefix = "",
        [Description("Append [NH:A]/[NH:B] for UI side detection.")] bool includeNavisHelperSideTag = true,
        [Description("False skips name conflicts; true rebuilds groups with target results.")] bool overwriteExisting = false,
        [Description("Ungroup NavisHelper groups for side/prefix before apply. Use carefully.")] bool ungroupExistingFirst = false,
        [Description("Minimum clash result count required to create a group. Default is 2.")] int minGroupSize = 2,
        [Description("Maximum filtered raw results to analyze before truncating. Default is 500, maximum is 50000.")] int maxResults = 500,
        [Description("Preview rows per planned group. Default is 5, maximum is 50.")] int previewRowsPerGroup = 5,
        [Description("Zero-based offset in the planned groups array. Default is 0.")] int groupOffset = 0,
        [Description("Maximum groups returned in this page. Default is 500, maximum is 5000.")] int groupLimit = 500,
        [Description("Return group aggregates without preview rows. Recommended for large matrices.")] bool aggregateOnly = false,
        [Description("On apply above 1000 results: required; ask user first.")] bool confirmLargeGrouping = false,
        [Description("Exclude if either item name/path contains any value.")] List<string> excludeItemNameContains = null,
        [Description("compact omits long previewRows paths; full includes them.")] string verbosity = "compact",
        [Description("Include results marked by NavisHelper ignore rules. Default is false.")] bool includeIgnored = false,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.ClashGroupResultsAsync(new ClashGroupResultsRequest
        {
            Apply = apply,
            TestName = testName,
            TestNames = testNames ?? new List<string>(),
            TestHandles = testHandles ?? new List<string>(),
            StatusFilters = statusFilters ?? new List<string>(),
            IncludeAllStatuses = includeAllStatuses,
            GroupBySide = groupBySide,
            GroupBy = groupBy,
            AncestorLevelsUp = ancestorLevelsUp,
            GroupNameMode = groupNameMode,
            GroupNamePrefix = groupNamePrefix,
            IncludeNavisHelperSideTag = includeNavisHelperSideTag,
            OverwriteExisting = overwriteExisting,
            UngroupExistingFirst = ungroupExistingFirst,
            MinGroupSize = minGroupSize,
            MaxResults = maxResults,
            PreviewRowsPerGroup = previewRowsPerGroup,
            GroupOffset = groupOffset,
            GroupLimit = groupLimit,
            AggregateOnly = aggregateOnly,
            ConfirmLargeGrouping = confirmLargeGrouping,
            ExcludeItemNameContains = excludeItemNameContains ?? new List<string>(),
            Verbosity = verbosity,
            IncludeIgnored = includeIgnored,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Groups results into one group or batch groups[] (up to 10000) in one transaction. Dry-run.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<ClashGroupCustomResponse> ClashGroupCustom(
        [Description("Test handle from clash_list_tests (or per item in groups).")] string testHandle = "",
        [Description("Target group name (single-group mode).")] string groupName = "",
        [Description("Result handles (single-group mode).")] List<string> resultHandles = null,
        [Description("Exact unique result names (single-group mode).")] List<string> resultNames = null,
        [Description("Batch group specs (up to 10000) in one call.")] List<ClashCustomGroupSpec> groups = null,
        [Description("Independent A/B display category/property selectors; exclusive with inline selectors and groups.")] ClashPropertyPair propertyPair = null,
        [Description("For propertyPair apply: hash from an explicitly approved preview; stale plans fail.")] string expectedPlanSha256 = "",
        [Description("False previews; true mutates document.")] bool apply = false,
        [Description("Rebuild existing same-name groups.")] bool overwriteExisting = false,
        [Description("Host instance_id.")] string instanceId = "",
        [Description("Navisworks version.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.ClashGroupCustomAsync(new ClashGroupCustomRequest
        {
            TestHandle = testHandle,
            ResultHandles = resultHandles ?? new List<string>(),
            ResultNames = resultNames ?? new List<string>(),
            GroupName = groupName,
            Groups = groups ?? new List<ClashCustomGroupSpec>(),
            PropertyPair = propertyPair,
            ExpectedPlanSha256 = expectedPlanSha256,
            Apply = apply,
            OverwriteExisting = overwriteExisting,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Ungroups handles/name-prefix groups in one test. Relist handles after grouping. Dry-run.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<ClashUngroupResponse> ClashUngroup(
        [Description("Test handle from clash_list_tests.")] string testHandle,
        [Description("Explicit group handles.")] List<string> groupHandles = null,
        [Description("Group-name prefix when groupHandles empty.")] string groupNamePrefix = "",
        [Description("False previews; true mutates.")] bool apply = false,
        [Description("Host instance_id.")] string instanceId = "",
        [Description("Navisworks version.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.ClashUngroupAsync(new ClashUngroupRequest
        {
            TestHandle = testHandle,
            GroupHandles = groupHandles ?? new List<string>(),
            GroupNamePrefix = groupNamePrefix,
            Apply = apply,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Sets status by results/groups/tests; group/test scopes cascade. Dry-run.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<ClashSetStatusResponse> ClashSetStatus(
        [Description("Scope: results, group, or test.")] string scope,
        [Description("New, Active, Reviewed, Approved, Resolved.")] string status,
        [Description("Test handle for results/group/test scope.")] string testHandle = "",
        [Description("Result handles (scope=results).")] List<string> resultHandles = null,
        [Description("Exact unique result names (scope=results).")] List<string> resultNames = null,
        [Description("Names excluded from change.")] List<string> excludeResultNames = null,
        [Description("Group handles (scope=group).")] List<string> groupHandles = null,
        [Description("Test handles (scope=test).")] List<string> testHandles = null,
        [Description("Optional assignee.")] string assignedTo = "",
        [Description("Optional comment.")] string comment = "",
        [Description("False previews; true mutates.")] bool apply = false,
        [Description("Confirm >500 result changes.")] bool confirmLargeStatusChange = false,
        [Description("Optional exact BEP group review: toleranceMm, rules, authorizedRuleIds, previewToken. Preview before apply.")] ClashBepReview bep = null,
        [Description("Host instance_id.")] string instanceId = "",
        [Description("Navisworks version.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.ClashSetStatusAsync(new ClashSetStatusRequest
        {
            Scope = scope,
            Status = status,
            TestHandle = testHandle,
            ResultHandles = resultHandles ?? new List<string>(),
            ResultNames = resultNames ?? new List<string>(),
            ExcludeResultNames = excludeResultNames ?? new List<string>(),
            GroupHandles = groupHandles ?? new List<string>(),
            TestHandles = testHandles ?? new List<string>(),
            AssignedTo = assignedTo,
            Comment = comment,
            Apply = apply,
            ConfirmLargeStatusChange = confirmLargeStatusChange,
            Bep = bep,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Groups per-test clashes by proximity: spatial, hybrid, object_pair. Dry-run.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<ClashGroupByProximityResponse> ClashGroupByProximity(
        [Description("Single test name.")] string testName = "",
        [Description("Test names.")] List<string> testNames = null,
        [Description("Test handles.")] List<string> testHandles = null,
        [Description("spatial, hybrid, object_pair. Default hybrid.")] string groupMode = "hybrid",
        [Description("Max cluster distance, mm. Default 500.")] double clusterDistanceMm = 500,
        [Description("Min results/group. Default 2.")] int minGroupSize = 2,
        [Description("Template: index, count, x, y, z, ownerA, ownerB.")] string groupNameTemplate = "Зона {index:D2} ({count} колл.)",
        [Description("Group-name prefix.")] string groupNamePrefix = "",
        [Description("Ungroup matching prefix first.")] bool ungroupExistingFirst = false,
        [Description("Statuses; default New/Active.")] List<string> statusFilters = null,
        [Description("Include all statuses.")] bool includeAllStatuses = false,
        [Description("Exclude matching item name/path.")] List<string> excludeItemNameContains = null,
        [Description("Max results analyzed. Default 500.")] int maxResults = 500,
        [Description("Include ignored.")] bool includeIgnored = false,
        [Description("False previews; true mutates.")] bool apply = false,
        [Description("Confirm >1000 results.")] bool confirmLargeGrouping = false,
        [Description("Host instance_id.")] string instanceId = "",
        [Description("Navisworks version.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.ClashGroupByProximityAsync(new ClashGroupByProximityRequest
        {
            TestName = testName,
            TestNames = testNames ?? new List<string>(),
            TestHandles = testHandles ?? new List<string>(),
            GroupMode = groupMode,
            ClusterDistanceMm = clusterDistanceMm,
            MinGroupSize = minGroupSize,
            GroupNameTemplate = groupNameTemplate,
            GroupNamePrefix = groupNamePrefix,
            UngroupExistingFirst = ungroupExistingFirst,
            StatusFilters = statusFilters ?? new List<string>(),
            IncludeAllStatuses = includeAllStatuses,
            ExcludeItemNameContains = excludeItemNameContains ?? new List<string>(),
            MaxResults = maxResults,
            IncludeIgnored = includeIgnored,
            Apply = apply,
            ConfirmLargeGrouping = confirmLargeGrouping,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Lists/adds/removes/resets document-persistent ignore rules. Added rules approve matches with reason comment; reapplied after test runs. Add/remove/reset: dry-run.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<ClashIgnoreRulesResponse> ClashIgnoreRules(
        [Description("Action: list, add, remove, or reset.")] string action,
        [Description("Rule for action=add; remove may also use ruleName.")] ClashIgnoreRule rule = null,
        [Description("Rule name for action=remove.")] string ruleName = "",
        [Description("False previews add/remove/reset; true persists in the Navisworks document. Default is false.")] bool apply = false,
        [Description("Optional explicit Navisworks host instance_id.")] string instanceId = "",
        [Description("Optional Navisworks version.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.ClashIgnoreRulesAsync(new ClashIgnoreRulesRequest
        {
            Action = action,
            Rule = rule,
            RuleName = ruleName,
            Apply = apply,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Streams CSV/XLSX clash points with distanceMm and optional item paths/roots. Dry-run.")]
    [ToolCapabilities(ToolEffects.Files, RequiresHost = true, RequiresDocument = true)]
    public Task<ClashExportPointsResponse> ClashExportPoints(
        [Description("Output .csv/.xlsx path.")] string outputPath,
        [Description("Test names.")] List<string> testNames = null,
        [Description("Test handles.")] List<string> testHandles = null,
        [Description("Origin in document coords.")] Point3Info origin = null,
        [Description("Rotation, deg. Default 0.")] double rotationDeg = 0,
        [Description("Levels zFrom/zTo (m).")] List<ClashExportLevel> levels = null,
        [Description("Grid size (m). Default 6.")] double gridSizeM = 6,
        [Description("Include ignored. Default false.")] bool includeIgnored = false,
        [Description("Include item paths/roots.")] bool includeItemPaths = false,
        [Description("Background run.")] bool background = false,
        [Description("False previews; true writes.")] bool apply = false,
        [Description("Host instance_id.")] string instanceId = "",
        [Description("Navisworks version.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        var request = new ClashExportPointsRequest
        {
            OutputPath = outputPath,
            TestNames = testNames ?? new List<string>(),
            TestHandles = testHandles ?? new List<string>(),
            Origin = origin,
            RotationDeg = rotationDeg,
            Levels = levels ?? new List<ClashExportLevel>(),
            GridSizeM = gridSizeM,
            IncludeIgnored = includeIgnored,
            IncludeItemPaths = includeItemPaths,
            Apply = apply,
        };
        var target = CreateTarget(instanceId, navisworksVersion);
        if (background)
        {
            var started = _jobs.Start("clash_export_points", async token =>
                (object)await _hostBridgeClient.ClashExportPointsAsync(request, token, target, BackgroundHostTimeoutMs));
            return Task.FromResult(new ClashExportPointsResponse
            {
                BackgroundOperationId = started.OperationId,
                OutputPath = outputPath,
                Applied = false,
                Message = BackgroundStartReply.Message(started.OperationId),
                Warnings = { BackgroundStartReply.Message(started.OperationId) },
            });
        }
        return _hostBridgeClient.ClashExportPointsAsync(request, cancellationToken, target);
    }

    [McpServerTool]
    [Description("Renumbers test groups/results; dry-run. Review plan before apply=true + confirmRename=true.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<ClashRenumberResultsResponse> ClashRenumberResults(
        [Description("False previews; true renames.")] bool apply = false,
        [Description("Test name (exact, else contains).")] string testName = "",
        [Description("Test names.")] List<string> testNames = null,
        [Description("Test handles.")] List<string> testHandles = null,
        [Description("top_level or recursive.")] string scope = "top_level",
        [Description("current or name order.")] string orderBy = "current",
        [Description("First number. Default 1.")] int startNumber = 1,
        [Description("Min zero-pad width.")] int numberWidth = 4,
        [Description("Separator after number.")] string separator = " - ",
        [Description("Prefix before number.")] string prefix = "",
        [Description("Suffix after number.")] string suffix = "",
        [Description("Keep existing name.")] bool preserveExistingName = true,
        [Description("Strip old leading number.")] bool stripExistingNumber = true,
        [Description("Include groups. Default true.")] bool includeGroups = true,
        [Description("Include results. Default true.")] bool includeResults = true,
        [Description("Include empty groups. Default false.")] bool includeEmptyGroups = false,
        [Description("Confirm document renames.")] bool confirmRename = false,
        [Description("Max items (max 50000). Default 5000.")] int limit = 5000,
        [Description("Host instance_id.")] string instanceId = "",
        [Description("Navisworks version.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.ClashRenumberResultsAsync(new ClashRenumberResultsRequest
        {
            Apply = apply,
            TestName = testName,
            TestNames = testNames ?? new List<string>(),
            TestHandles = testHandles ?? new List<string>(),
            Scope = scope,
            OrderBy = orderBy,
            StartNumber = startNumber,
            NumberWidth = numberWidth,
            Separator = separator,
            Prefix = prefix,
            Suffix = suffix,
            PreserveExistingName = preserveExistingName,
            StripExistingNumber = stripExistingNumber,
            IncludeGroups = includeGroups,
            IncludeResults = includeResults,
            IncludeEmptyGroups = includeEmptyGroups,
            ConfirmRename = confirmRename,
            Limit = limit,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

}
