using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class TimelinerTools : NavisworksToolBase
{
    private readonly Func<TimelinerAnimationRequest, CancellationToken, HostTargetOptions, Task<TimelinerAnimationResponse>> _bind;
    private readonly Func<TimelinerSimulationRequest, CancellationToken, HostTargetOptions, Task<TimelinerSimulationResponse>> _simulate;

    public TimelinerTools(NavisworksToolContext context) : base(context) { }

    internal TimelinerTools(NavisworksToolContext context,
        Func<TimelinerAnimationRequest, CancellationToken, HostTargetOptions, Task<TimelinerAnimationResponse>> bind,
        Func<TimelinerSimulationRequest, CancellationToken, HostTargetOptions, Task<TimelinerSimulationResponse>> simulate) : base(context)
    { _bind = bind; _simulate = simulate; }

    [McpServerTool]
    [Description("Previews or explicitly applies a native Animator scene link to one exact TimeLiner task on Manage 2026/2027. " +
        "Apply requires a single-use previewToken; re-preview reads the link. No replacement of a different link, schedule editing or saving; never retry.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<TimelinerAnimationResponse> TimelinerBindAnimation(
        [Description("Exact task indexPath from timeliner_list_tasks on the same unchanged host/document.")] string indexPath,
        [Description("Scene ID from animator_list_scenes: REF: followed by exactly 64 uppercase hex digits.")] string sceneId,
        [Description("False previews; true applies the confirmed link using previewToken.")] bool apply = false,
        [Description("Preview token; required on apply, exactly 32 lowercase hex digits, single use within 2 minutes.")] string previewToken = "",
        [Description("Target instance ID or doc:/title: alias.")] string instanceId = "",
        [Description("Target Navisworks version; Manage 2026/2027 only.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        var request = new TimelinerAnimationRequest { IndexPath = indexPath, SceneId = sceneId, Apply = apply, PreviewToken = previewToken };
        TimelinerAnimationPreview.Validate(request);
        AnimatorPlayback.Validate(new AnimatorPlayRequest { SceneId = sceneId });
        if (apply && (previewToken == null || !Regex.IsMatch(previewToken, "\\A[0-9a-f]{32}\\z")))
            throw new ArgumentException("Apply requires the exact previewToken.", nameof(previewToken));
        return (_bind ?? _hostBridgeClient.TimelinerBindAnimationAsync)(request,
            cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Samples actual object motion at TimeLiner dates for one linked Animator scene on Manage 2026/2027. " +
        "Transient planned simulation; reports requested/observed dates, task activity, displacement and restoration. No saving or clearance test; never retry.")]
    [ToolCapabilities(ToolEffects.View, RequiresHost = true, RequiresDocument = true)]
    public Task<TimelinerSimulationResponse> TimelinerSimulateAnimation(
        [Description("Exact task indexPath from timeliner_list_tasks on the same unchanged host/document.")] string indexPath,
        [Description("Exact linked sceneId from animator_list_scenes: REF: plus 64 uppercase hex digits.")] string sceneId,
        [Description("Sampling steps, 2..50; default 24.")][Range(2, 50)] int steps = 24,
        [Description("Target instance ID or doc:/title: alias.")] string instanceId = "",
        [Description("Target Navisworks version; Manage 2026/2027 only.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        var request = new TimelinerSimulationRequest { IndexPath = indexPath, SceneId = sceneId, Steps = steps };
        TimelinerSimulation.Validate(request);
        return (_simulate ?? _hostBridgeClient.TimelinerSimulateAnimationAsync)(request,
            cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Lists Timeliner tasks with paging and the complete schedule CSV fingerprint. Read-only.")]
    [ToolCapabilities(ToolEffects.None, RequiresHost = true, RequiresDocument = true)]
    public Task<TimelinerListResponse> TimelinerListTasks(
        [Description("Zero-based matched-row offset; nonnegative.")] int offset = 0,
        [Description("Page limit, 1..200.")] int limit = 100,
        [Description("Literal case-insensitive name substring.")] string nameContains = "",
        [Description("Exact case-sensitive task type; empty means all.")] string taskType = "",
        [Description("Exact case-sensitive status; empty means all.")] string status = "",
        [Description("Exact zero-based slash index path; empty means all.")] string indexPath = "",
        [Description("Complete schedule SHA-256 from a prior page; rejects stale paging.")] string expectedSha256 = "",
        [Description("Filter enabled tasks; null means all.")] bool? enabled = null,
        [Description("Target instance ID or doc:/title: alias.")] string instanceId = "",
        [Description("Target Navisworks version; empty selects normally.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default) =>
        _hostBridgeClient.TimelinerListTasksAsync(new TimelinerListRequest
        {
            Offset = offset, Limit = limit, NameContains = nameContains, TaskType = taskType, Status = status,
            IndexPath = indexPath, ExpectedSha256 = expectedSha256, Enabled = enabled,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));

    [McpServerTool]
    [Description("Previews or exports full TimeLiner CSV. Protected. Apply requires the exact preview or listing SHA-256.")]
    [ToolCapabilities(ToolEffects.Files, RequiresHost = true, RequiresDocument = true)]
    public Task<TimelinerExportResponse> TimelinerExportCsv(
        [Description("Absolute .csv destination in an existing directory.")] string outputPath,
        [Description("False previews without writing; true publishes verified CSV.")] bool apply = false,
        [Description("Allow replacing an existing destination on apply.")] bool overwrite = false,
        [Description("Exact lowercase complete CSV SHA-256 required on apply.")] string expectedSha256 = "",
        [Description("Target instance ID or doc:/title: alias.")] string instanceId = "",
        [Description("Target Navisworks version; empty selects normally.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default) =>
        _hostBridgeClient.TimelinerExportCsvAsync(new TimelinerExportRequest
        {
            OutputPath = outputPath, Apply = apply, Overwrite = overwrite, ExpectedSha256 = expectedSha256,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
}
