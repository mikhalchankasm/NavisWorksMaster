using System.Reflection;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class AnimatorPathToolsTests
{
    private const string Tool = "animator_check_path";
    private static readonly string Scene = "REF:" + new string('A', 64);
    private static AnimatorPathTools Create(Func<AnimatorPlayRequest, CancellationToken, HostTargetOptions, Task<AnimatorPlayResponse>> send) =>
        new(new NavisworksToolContext(null, null, null, null, null), send);
    private static AnimatorPlayResponse Evidence() => new()
    {
        SceneId = Scene, GeometryCount = 1, Steps = 2, DurationSeconds = 2, Restored = true,
        Samples = Enumerable.Range(0, 3).Select(i => new AnimatorPlaySample { TimeSeconds = i, XMm = i * 10 }).ToList(),
        PathCheck = new AnimatorPathResult
        {
            Complete = true, Restored = true,
            MovingPaths = ["0/1/0"], StationaryPaths = ["0/2/0", "0/2/1"], PairCount = 2, TriangleCount = 3,
            Samples = Enumerable.Range(0, 3).Select(i => new AnimatorPathSample
            {
                TimeSeconds = i,
                Intersections = [new AnimatorPathPair { MovingPath = "0/1/0", StationaryPath = "0/2/0", InitialIntersection = true }],
                Candidates = [new AnimatorPathPair { MovingPath = "0/1/0", StationaryPath = "0/2/1" }],
            }).ToList(),
        },
    };

    [Fact]
    public async Task ForwardsPinnedScopeTokenAndAllEvidenceOnce()
    {
        using var cancellation = new CancellationTokenSource();
        var response = Evidence();
        var calls = 0;
        var tool = Create((request, token, target) =>
        {
            calls++;
            Assert.Equal((Scene, 2), (request.SceneId, request.Steps));
            Assert.Equal(new[] { "0/2" }, request.StationaryPaths);
            Assert.Equal(cancellation.Token, token);
            Assert.Equal(("host", "2027", ""), (target.InstanceId, target.NavisworksVersion, target.DocumentTitle));
            return Task.FromResult(response);
        });
        var result = await tool.AnimatorCheckPath(Scene, ["0/2"], "host", 2, "2027", cancellation.Token);
        Assert.False(result.IsError);
        using var payload = JsonDocument.Parse(Assert.Single(result.Content.OfType<TextContentBlock>()).Text);
        Assert.Equal(JsonSerializer.SerializeToElement(response, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }).GetRawText(),
            payload.RootElement.GetProperty("evidence").GetRawText());
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("host", "0/2", 1, false)]
    [InlineData("host", "0/2", 101, false)]
    [InlineData("host", "0/2", 2, true)]
    [InlineData("", "0/2", 2, false)]
    [InlineData(" ", "0/2", 2, false)]
    [InlineData("doc:sample", "0/2", 2, false)]
    [InlineData("TITLE:sample", "0/2", 2, false)]
    [InlineData("host", null, 2, false)]
    [InlineData("host", "", 2, false)]
    [InlineData("host", "0", 2, false)]
    [InlineData("host", "/0/2", 2, false)]
    [InlineData("host", "0/02", 2, false)]
    public async Task InvalidScopeNeverDispatches(string host, string? path, int steps, bool invalidScene)
    {
        var tool = Create((_, _, _) => throw new InvalidOperationException("Must not dispatch."));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => tool.AnimatorCheckPath(invalidScene ? "invalid" : Scene,
            path == null ? null! : [path], host, steps));
        foreach (var scope in new[] { Array.Empty<string>(), Enumerable.Repeat("0/2", 101).ToArray() })
            await Assert.ThrowsAnyAsync<ArgumentException>(() => tool.AnimatorCheckPath(Scene, scope, "host"));
    }

    [Theory]
    [InlineData("old")][InlineData("incomplete")][InlineData("restoration")][InlineData("pathRestoration")]
    [InlineData("scene")][InlineData("steps")][InlineData("scope")][InlineData("time")][InlineData("position")]
    [InlineData("nan")][InlineData("count")][InlineData("method")][InlineData("coverage")][InlineData("initial")]
    [InlineData("samples")][InlineData("pair")][InlineData("cap")][InlineData("duration")]
    [InlineData("missingScope")][InlineData("duplicateScope")][InlineData("missingLists")][InlineData("null")]
    public async Task MissingIncompleteOrMismatchedEvidenceFailsWithEvidence(string fault)
    {
        var response = Evidence();
        switch (fault)
        {
            case "nan": response.Samples[1].XMm = double.NaN; break;
            case "count": response.PathCheck.PairCount = 1; break;
            case "method": response.PathCheck.Method = "bounding boxes"; break;
            case "coverage": response.PathCheck.Coverage = "partial"; break;
            case "initial": response.PathCheck.Samples[1].Intersections[0].InitialIntersection = false; break;
            case "old": response.PathCheck = null!; break;
            case "incomplete": response.PathCheck.Complete = false; break;
            case "restoration": response.Restored = false; break;
            case "pathRestoration": response.PathCheck.Restored = false; break;
            case "scene": response.SceneId = "other"; break;
            case "steps": response.Steps = 24; break;
            case "scope": response.PathCheck.StationaryPaths = ["0/20/0"]; break;
            case "time": response.PathCheck.Samples[1].TimeSeconds = 0; break;
            case "position": response.Samples[1].TimeSeconds = 0; break;
            case "samples": response.PathCheck.Samples.RemoveAt(2); break;
            case "pair": response.PathCheck.Samples[1].Candidates[0].MovingPath = "0/9"; break;
            case "cap": response.PathCheck.PairCount = 10000; break;
            case "duration": response.DurationSeconds = 0; break;
            case "missingScope": response.PathCheck.StationaryPaths = []; break;
            case "duplicateScope": response.PathCheck.StationaryPaths = ["0/2/0", "0/2/0"]; break;
            case "missingLists": response.PathCheck.Samples[1].Candidates = null!; break;
            case "null":
                Assert.True((await Create((_, _, _) => Task.FromResult<AnimatorPlayResponse>(null!))
                    .AnimatorCheckPath(Scene, ["0/2"], "host", 2)).IsError);
                return;
        }
        var result = await Create((_, _, _) => Task.FromResult(response)).AnimatorCheckPath(Scene, ["0/2"], "host", 2);
        Assert.True(result.IsError);
        using var json = JsonDocument.Parse(Assert.Single(result.Content.OfType<TextContentBlock>()).Text);
        Assert.False(json.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(response.Restored, json.RootElement.GetProperty("evidence").GetProperty("restored").GetBoolean());
        Assert.True(json.RootElement.GetProperty("evidence").TryGetProperty("pathCheck", out _));
    }

    [Theory]
    [InlineData(ErrorCodes.CommandFailed)][InlineData(ErrorCodes.HostBusy)][InlineData(ErrorCodes.RequestTimeout)]
    public async Task UnavailableRuntimeAndHostErrorsPropagateWithoutRetry(string code)
    {
        var failure = new HostCallException(code, "Animator path runtime unavailable");
        var calls = 0;
        var tool = Create((_, _, _) => { calls++; return Task.FromException<AnimatorPlayResponse>(failure); });
        Assert.Same(failure, await Assert.ThrowsAsync<HostCallException>(() => tool.AnimatorCheckPath(Scene, ["0/2"], "host", 2)));
        Assert.Equal(1, calls);
        Assert.False(HostBridgeClient.CanRetryBusy(HostCommandNames.AnimatorPlayScene, code));
    }

    [Theory]
    [InlineData(true)][InlineData(false)]
    public async Task CancellationBeforeAndDuringDispatchIsNotRetried(bool before)
    {
        using var cancellation = new CancellationTokenSource();
        if (before) cancellation.Cancel();
        var calls = 0;
        var tool = Create((_, token, _) => { calls++; cancellation.Cancel(); return Task.FromCanceled<AnimatorPlayResponse>(token); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.AnimatorCheckPath(Scene, ["0/2"], "host", 2,
            cancellationToken: cancellation.Token));
        Assert.Equal(before ? 0 : 1, calls);
    }

    [Theory]
    [InlineData("Check Animator path")][InlineData("Проверить препятствия на пути насоса")][InlineData("проверка пересечений при демонтаже")]
    public void DiscoveryAndCapabilitiesHonorGates(string phrase)
    {
        var methods = McpReadOnlyMode.RegisteredToolMethods().ToList();
        var method = typeof(AnimatorPathTools).GetMethod(nameof(AnimatorPathTools.AnimatorCheckPath))!;
        Assert.Equal(ToolEffects.View, method.GetCustomAttribute<ToolCapabilitiesAttribute>()!.Effects);
        var schema = McpServerTool.Create(method, _ => throw new InvalidOperationException()).ProtocolTool.InputSchema;
        Assert.Equal(new[] { "instanceId", "sceneId", "stationaryPaths" }, schema.GetProperty("required").EnumerateArray().Select(p => p.GetString()).Order());
        var fields = schema.GetProperty("properties");
        Assert.Equal((24, 2, 100), (fields.GetProperty("steps").GetProperty("default").GetInt32(),
            fields.GetProperty("steps").GetProperty("minimum").GetInt32(), fields.GetProperty("steps").GetProperty("maximum").GetInt32()));
        foreach (var profile in new[] { "all", "viewpoints", "core", "all,-viewpoints" })
        foreach (var readOnly in new[] { true, false })
        {
            var active = McpToolProfile.Resolve(profile, methods.Select(McpReadOnlyMode.ToolName));
            var hit = Assert.Single(NativeActionTools.Search(phrase, active.ToolNames, new McpReadOnlyMode(readOnly, methods)));
            Assert.Equal((Tool, "viewpoints"), (hit.Tool, hit.Group));
            Assert.Equal(readOnly ? "read_only" : profile is "all" or "viewpoints" ? "available" : "profile_excluded", hit.Status);
        }
    }
}
