using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class AnimatorTools : NavisworksToolBase
{
    private readonly Func<AnimatorScenesRequest, CancellationToken, HostTargetOptions, Task<AnimatorScenesResponse>> _list;
    private readonly Func<AnimatorCreateRequest, CancellationToken, HostTargetOptions, Task<AnimatorCreateResponse>> _create;

    public AnimatorTools(NavisworksToolContext context) : base(context) => _list = _hostBridgeClient.AnimatorListScenesAsync;

    internal AnimatorTools(NavisworksToolContext context,
        Func<AnimatorScenesRequest, CancellationToken, HostTargetOptions, Task<AnimatorScenesResponse>> list,
        Func<AnimatorCreateRequest, CancellationToken, HostTargetOptions, Task<AnimatorCreateResponse>> create = null) : base(context)
    {
        _list = list;
        _create = create;
    }

    [McpServerTool]
    [Description("Creates one native Animator scene translating the current selection on Navisworks 2026/2027. " +
        "Preview by default; apply requires the matching previewToken. No automatic saving or playback.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<AnimatorCreateResponse> AnimatorCreateScene(
        [Description("Unique nonblank scene name; duplicate names are refused.")] string name,
        [Description("2..100 keys with timeSeconds and absolute xMm/yMm/zMm offsets from the initial position, up to 1000000 mm per axis. " +
            "Start at zero time and offset. Times strictly increase up to 3600 s. Include movement and only finite values.")]
        [MinLength(2), MaxLength(100)] List<AnimatorKeyframeInput> keyframes,
        [Description("False previews; true writes the active document with matching previewToken and unchanged selection/name/keys.")] bool apply = false,
        [Description("Token from preview, required for apply; expires after 2 minutes, single use, one pending preview per host.")] string previewToken = "",
        [Description("Target instance ID or doc:/title: alias.")] string instanceId = "",
        [Description("Target Navisworks version; 2024/2025 explicitly fail.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        if (keyframes == null || keyframes.Count is < 2 or > 100 || keyframes.Any(k => k == null))
            throw new ArgumentException("keyframes must contain 2..100 objects.", nameof(keyframes));
        if (apply && string.IsNullOrWhiteSpace(previewToken))
            throw new ArgumentException("apply requires a matching previewToken.", nameof(previewToken));
        var request = new AnimatorCreateRequest { Name = name, Apply = apply, PreviewToken = previewToken,
            Keyframes = keyframes.Select(k => new AnimatorKeyframe
            { TimeSeconds = k.TimeSeconds, XMm = k.XMm, YMm = k.YMm, ZMm = k.ZMm }).ToList() };
        AnimatorCreateValidation.Validate(request);
        return (_create ?? _hostBridgeClient.AnimatorCreateSceneAsync)(request,
            cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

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

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class AnimatorKeyframeInput
{
    [JsonPropertyName("timeSeconds")]
    public required double TimeSeconds { get; set; }
    [JsonPropertyName("xMm")]
    public required double XMm { get; set; }
    [JsonPropertyName("yMm")]
    public required double YMm { get; set; }
    [JsonPropertyName("zMm")]
    public required double ZMm { get; set; }
}
