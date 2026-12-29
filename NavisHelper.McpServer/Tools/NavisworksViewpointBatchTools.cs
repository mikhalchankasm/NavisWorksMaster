using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.McpServer.Tools;

internal sealed class NavisworksViewpointBatchTools : NavisworksToolBase
{
    public NavisworksViewpointBatchTools(NavisworksToolContext context) : base(context) { }

    [McpServerTool]
    [Description("Saves up to 200 viewpoints from position + target (or direction) + up in one call; Navisworks computes the orientation, no quaternions. " +
        "isolateHandles saves a view with everything else hidden, together with the current colors. The whole batch is checked before the first save. " +
        "Restores camera, selection and visibility afterwards. Dry-run by default.")]
    [ToolCapabilities(ToolEffects.View | ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<CreateViewpointsBatchResponse> CreateViewpointsBatch(
        [Description("1-200 views. Each: name (required), position and exactly one of target or direction in document units, " +
            "up (default 0,0,1; set it when looking straight up or down), folderPath, projection, " +
            "heightField (perspective: vertical angle in radians; orthographic: vertical extent), isolateHandles (match handles to keep visible).")] List<ViewpointBatchView> views,
        [Description("Saved Viewpoints folder for views without their own folderPath; empty means root. Missing folders are created.")] string folderPath = "",
        [Description("perspective or orthographic, for views without their own projection.")] string projection = "perspective",
        [Description("False checks every view, handle and name conflict; true saves the viewpoints.")] bool apply = false,
        [Description("Optional explicit Navisworks host instance_id.")] string instanceId = "",
        [Description("Optional Navisworks version, when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default) =>
        _hostBridgeClient.CreateViewpointsBatchAsync(new CreateViewpointsBatchRequest
        {
            Views = views, FolderPath = folderPath, Projection = projection, Apply = apply,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
}
