using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class AnimatorPathTools : NavisworksToolBase
{
    private readonly Func<AnimatorPlayRequest, CancellationToken, HostTargetOptions, Task<AnimatorPlayResponse>> _play;
    public AnimatorPathTools(NavisworksToolContext context) : base(context) => _play = _hostBridgeClient.AnimatorPlaySceneAsync;
    internal AnimatorPathTools(NavisworksToolContext context,
        Func<AnimatorPlayRequest, CancellationToken, HostTargetOptions, Task<AnimatorPlayResponse>> play) : base(context) => _play = play;

    [McpServerTool]
    [Description("Checks sampled Animator surface intersections against explicit stationary paths on Navisworks 2026/2027. " +
        "Returns positions, pairs, initial contacts and restoration evidence; incomplete checks fail. No continuous clearance or engineering approval; never retry.")]
    [ToolCapabilities(ToolEffects.View, RequiresHost = true, RequiresDocument = true)]
    public async Task<CallToolResult> AnimatorCheckPath(
        [Description("Fresh sceneId from animator_list_scenes on the same unchanged host/document.")] string sceneId,
        [Description("1..100 canonical non-root slash index paths, e.g. 0/2/4; explicit stationary scope.")]
        [MinLength(1), MaxLength(100)] string[] stationaryPaths,
        [Description("Required explicit instance ID; no doc:/title: aliases or automatic host selection.")] string instanceId,
        [Description("Sampling intervals, 2..100; includes both endpoints, default 24.")][Range(2, 100)] int steps = 24,
        [Description("Target Navisworks version; 2024/2025 fail explicitly.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(instanceId) || instanceId.Trim().StartsWith("doc:", StringComparison.OrdinalIgnoreCase) ||
            instanceId.Trim().StartsWith("title:", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("An explicit instanceId is required.", nameof(instanceId));
        if (stationaryPaths == null || stationaryPaths.Length is < 1 or > 100)
            throw new ArgumentException("Supply 1..100 stationaryPaths.", nameof(stationaryPaths));
        var request = new AnimatorPlayRequest { SceneId = sceneId, Steps = steps, StationaryPaths = stationaryPaths.ToArray() };
        AnimatorPlayback.Validate(request);
        cancellationToken.ThrowIfCancellationRequested();
        var response = await _play(request, cancellationToken, new HostTargetOptions
            { InstanceId = instanceId.Trim(), NavisworksVersion = navisworksVersion ?? "" }).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var ok = Matches(request, response);
        return new CallToolResult
        {
            IsError = !ok,
            Content = [new TextContentBlock { Text = JsonSerializer.Serialize(new
            {
                ok, errorCode = ok ? null : ErrorCodes.CommandFailed,
                message = ok ? "Discrete surface samples only; candidates are unconfirmed."
                    : "Missing, incomplete or mismatched path evidence, or unverified restoration. Never retry uncertain playback.",
                evidence = response,
            }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals }) }],
        };
    }

    private static bool Matches(AnimatorPlayRequest request, AnimatorPlayResponse response)
    {
        var path = response?.PathCheck;
        if (path == null || !path.Complete || !path.Restored || !response.Restored || response.SceneId != request.SceneId ||
            response.Steps != request.Steps || !double.IsFinite(response.DurationSeconds) || response.DurationSeconds is <= 0 or > 3600 ||
            path.Method != "translated_triangle_surface_contact_1e-6_mm" ||
            path.Coverage != "discrete_samples_only; surfaces_only; no_containment_swept_fit_or_safety_claim" ||
            path.PairCount <= 0 || (long)path.PairCount * (request.Steps + 1) > 10000 || path.TriangleCount is < 1 or > 32768 ||
            path.MovingPaths == null || path.StationaryPaths == null || path.MovingPaths.Length == 0 || path.StationaryPaths.Length == 0 ||
            response.GeometryCount != path.MovingPaths.Length || path.PairCount != (long)path.MovingPaths.Length * path.StationaryPaths.Length ||
            path.TriangleCount < path.MovingPaths.Length + path.StationaryPaths.Length ||
            path.MovingPaths.Distinct(StringComparer.Ordinal).Count() != path.MovingPaths.Length ||
            path.StationaryPaths.Distinct(StringComparer.Ordinal).Count() != path.StationaryPaths.Length ||
            path.MovingPaths.Intersect(path.StationaryPaths, StringComparer.Ordinal).Any() ||
            path.MovingPaths.Concat(path.StationaryPaths).Any(p => p == null || !Regex.IsMatch(p, @"\A(0|[1-9][0-9]*)(/(0|[1-9][0-9]*))+\z")) ||
            path.StationaryPaths.Any(p => !request.StationaryPaths.Any(root => p == root || p.StartsWith(root + "/", StringComparison.Ordinal))) ||
            request.StationaryPaths.Any(root => !path.StationaryPaths.Any(p => p == root || p.StartsWith(root + "/", StringComparison.Ordinal))) ||
            path.Samples?.Count != request.Steps + 1 || response.Samples?.Count != request.Steps + 1)
            return false;
        var initial = new HashSet<(string, string)>();
        for (var i = 0; i <= request.Steps; i++)
        {
            var sample = path.Samples[i];
            var position = response.Samples[i];
            var time = response.DurationSeconds * i / request.Steps;
            if (sample == null || position == null || !double.IsFinite(sample.TimeSeconds) || !double.IsFinite(position.TimeSeconds) ||
                Math.Abs(sample.TimeSeconds - time) > 1e-6 || Math.Abs(position.TimeSeconds - time) > 1e-6 ||
                !double.IsFinite(position.XMm) || !double.IsFinite(position.YMm) || !double.IsFinite(position.ZMm) ||
                sample.Intersections == null || sample.Candidates == null || sample.Intersections.Concat(sample.Candidates).Any(pair =>
                    pair == null || !path.MovingPaths.Contains(pair.MovingPath, StringComparer.Ordinal) ||
                    !path.StationaryPaths.Contains(pair.StationaryPath, StringComparer.Ordinal)))
                return false;
            var seen = new HashSet<(string, string)>();
            foreach (var pair in sample.Intersections.Concat(sample.Candidates))
            {
                var id = (pair.MovingPath, pair.StationaryPath);
                if (i == 0 && seen.Count < sample.Intersections.Count) initial.Add(id);
                if (!seen.Add(id) || pair.InitialIntersection != initial.Contains(id)) return false;
            }
        }
        return true;
    }
}
