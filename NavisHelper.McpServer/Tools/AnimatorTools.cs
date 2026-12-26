using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class AnimatorTools : NavisworksToolBase
{
    private readonly Func<AnimatorScenesRequest, CancellationToken, HostTargetOptions, Task<AnimatorScenesResponse>> _list;

    public AnimatorTools(NavisworksToolContext context) : base(context) => _list = _hostBridgeClient.AnimatorListScenesAsync;

    internal AnimatorTools(NavisworksToolContext context,
        Func<AnimatorScenesRequest, CancellationToken, HostTargetOptions, Task<AnimatorScenesResponse>> list) : base(context) => _list = list;

    [McpServerTool]
    [Description("Lists existing Animator scenes with explicit kinds and document identity. Read-only; no UI activation, playback or scene edits.")]
    [ToolCapabilities(ToolEffects.None, RequiresHost = true, RequiresDocument = true)]
    public Task<AnimatorScenesResponse> AnimatorListScenes(
        [Description("Zero-based scene offset; nonnegative, 0 starts paging.")] int offset = 0,
        [Description("Page limit, 1..100.")] int limit = 50,
        [Description("Target instance ID or doc:/title: alias.")] string instanceId = "",
        [Description("Target Navisworks version; empty selects normally.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        if (limit is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(limit));
        return _list(new AnimatorScenesRequest { Offset = offset, Limit = limit },
            cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }
}
