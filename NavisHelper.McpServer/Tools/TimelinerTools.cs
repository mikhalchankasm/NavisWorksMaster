using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class TimelinerTools : NavisworksToolBase
{
    public TimelinerTools(NavisworksToolContext context) : base(context) { }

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
    [Description("Previews or exports the complete Timeliner schedule CSV. Protected; apply requires the exact preview SHA-256.")]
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
