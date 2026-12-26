using System.Reflection;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Resources;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class AnimatorPlayToolsTests
{
    private const string Command = "animator_play_scene";
    private static readonly string SceneId = "REF:" + new string('A', 64);
    private static AnimatorTools Create(Func<AnimatorPlayRequest, CancellationToken, HostTargetOptions, Task<AnimatorPlayResponse>> send) =>
        new(new NavisworksToolContext(null, null, null, null, null), null, play: send);

    [Fact]
    public void TypedSchemaDefaultsAndViewEffectsAgree()
    {
        var method = typeof(AnimatorTools).GetMethod(nameof(AnimatorTools.AnimatorPlayScene))!;
        Assert.Equal(Command, HostCommandNames.AnimatorPlayScene);
        Assert.Equal(typeof(Task<AnimatorPlayResponse>), method.ReturnType);
        Assert.False(HostCommandEffects.RequiresApproval(Command));
        var effects = method.GetCustomAttribute<ToolCapabilitiesAttribute>()!;
        Assert.Equal(ToolEffects.View, effects.Effects);
        Assert.True(effects.RequiresHost && effects.RequiresDocument);
        var tool = McpServerTool.Create(method, _ => throw new InvalidOperationException());
        McpToolAnnotations.Apply([tool]);
        Assert.False(tool.ProtocolTool.Annotations!.ReadOnlyHint);
        Assert.False(tool.ProtocolTool.Annotations.DestructiveHint);
        Assert.False(tool.ProtocolTool.Annotations.IdempotentHint);
        var schema = tool.ProtocolTool.InputSchema;
        Assert.Equal(new[] { "sceneId" }, schema.GetProperty("required").EnumerateArray().Select(p => p.GetString()));
        var fields = schema.GetProperty("properties");
        Assert.Equal(new[] { "instanceId", "navisworksVersion", "sceneId", "steps" }, fields.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("string", fields.GetProperty("sceneId").GetProperty("type").GetString());
        var steps = fields.GetProperty("steps");
        Assert.Equal("integer", steps.GetProperty("type").GetString());
        Assert.Equal(24, steps.GetProperty("default").GetInt32());
        Assert.Equal(2, steps.GetProperty("minimum").GetInt32());
        Assert.Equal(100, steps.GetProperty("maximum").GetInt32());
        Assert.Equal("", fields.GetProperty("instanceId").GetProperty("default").GetString());
        Assert.Equal("", fields.GetProperty("navisworksVersion").GetProperty("default").GetString());
    }

    [Theory]
    [InlineData(24, "", "", "", "")]
    [InlineData(2, "host", "2026", "host", "")]
    [InlineData(100, "doc:sample", "2027", "", "sample")]
    [InlineData(24, "title:sample", "2024", "", "sample")]
    [InlineData(24, "", "2025", "", "")]
    public async Task ForwardsTypedRequestTargetAndCancellation(int steps, string instance, string version, string host, string title)
    {
        using var cancellation = new CancellationTokenSource();
        var response = new AnimatorPlayResponse();
        var calls = 0;
        var tool = Create((request, token, target) =>
        {
            calls++;
            Assert.Equal((SceneId, steps), (request.SceneId, request.Steps));
            Assert.Equal(cancellation.Token, token);
            if (instance == "" && version == "") Assert.Null(target);
            else Assert.Equal((host, title, version), (target.InstanceId, target.DocumentTitle, target.NavisworksVersion));
            using var wire = JsonDocument.Parse(HostRequestEnvelope.Build("id", "host", Command, 1000, request, "session", null));
            var payload = wire.RootElement.GetProperty("payload");
            Assert.Equal(SceneId, payload.GetProperty("scene_id").GetString());
            Assert.Equal(steps, payload.GetProperty("steps").GetInt32());
            return Task.FromResult(response);
        });
        Assert.Same(response, await tool.AnimatorPlayScene(SceneId, steps, instance, version, cancellation.Token));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(null, 24)]
    [InlineData("", 24)]
    [InlineData(" ", 24)]
    [InlineData("prefix", 24)]
    [InlineData("short", 24)]
    [InlineData("long", 24)]
    [InlineData("lower", 24)]
    [InlineData("hex", 24)]
    [InlineData("newline", 24)]
    [InlineData("valid", 1)]
    [InlineData("valid", 101)]
    public void InvalidInputsNeverDispatch(string invalid, int steps)
    {
        var id = invalid switch
        {
            "valid" => SceneId, "prefix" => "ref:" + new string('A', 64), "short" => SceneId[..^1],
            "long" => SceneId + "A", "lower" => "REF:" + new string('a', 64),
            "hex" => "REF:" + new string('G', 64), "newline" => SceneId + "\n", _ => invalid
        };
        var calls = 0;
        var tool = Create((_, _, _) => { calls++; return Task.FromResult(new AnimatorPlayResponse()); });
        Assert.ThrowsAny<ArgumentException>(() => { _ = tool.AnimatorPlayScene(id, steps); });
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(0, true)]
    [InlineData(0, false)]
    public async Task DefaultStepsAndIndependentEndAndRestorationMeasurementsSurvive(double endMm, bool restored)
    {
        var response = new AnimatorPlayResponse { SceneId = SceneId, Steps = 24, DurationSeconds = 2, GeometryCount = 1,
            PeakMm = 100, EndMm = endMm, MovementObserved = true, Restored = restored,
            Samples = [new() { TimeSeconds = 2, XMm = endMm, YMm = 0, ZMm = 0 }] };
        var options = HostBridgeClient.RequestJsonOptions;
        var wire = JsonSerializer.Serialize(response, options);
        var tool = Create((request, _, _) =>
        {
            Assert.Equal(24, request.Steps);
            return Task.FromResult(JsonSerializer.Deserialize<AnimatorPlayResponse>(wire, options)!);
        });
        var measurement = await tool.AnimatorPlayScene(SceneId);
        Assert.Equal(100, measurement.PeakMm);
        Assert.Equal(endMm, measurement.EndMm);
        Assert.Equal(restored, measurement.Restored);
        Assert.Equal(endMm, Assert.Single(measurement.Samples).XMm);
    }

    [Theory]
    [InlineData(ErrorCodes.CommandFailed)]
    [InlineData(ErrorCodes.RequestTimeout)]
    [InlineData(ErrorCodes.HostBusy)]
    public async Task HostErrorsPropagateWithoutRetry(string code)
    {
        var failure = new HostCallException(code, "host playback failed");
        var calls = 0;
        var tool = Create((_, _, _) => { calls++; return Task.FromException<AnimatorPlayResponse>(failure); });
        Assert.Same(failure, await Assert.ThrowsAsync<HostCallException>(() => tool.AnimatorPlayScene(SceneId)));
        Assert.Equal(1, calls);
        Assert.False(HostBridgeClient.CanRetryBusy(Command, code));
    }

    [Fact]
    public async Task CancellationPropagatesWithoutRetry()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var calls = 0;
        var tool = Create((_, token, _) => { calls++; return Task.FromCanceled<AnimatorPlayResponse>(token); });
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.AnimatorPlayScene(SceneId, cancellationToken: cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("  PLAY   ANIMATOR SCENE! ")]
    [InlineData("Воспроизвести сцену аниматора")]
    [InlineData("воспроизведи сцену аниматора")]
    public void DiscoveryHonorsProfilesAndReadOnly(string phrase)
    {
        var methods = McpReadOnlyMode.RegisteredToolMethods().ToList();
        foreach (var spec in new[] { "viewpoints", "all", "core", "all,-viewpoints" })
        foreach (var readOnly in new[] { false, true })
        {
            var active = McpToolProfile.Resolve(spec, methods.Select(McpReadOnlyMode.ToolName));
            var route = Assert.Single(NativeActionTools.Search(phrase, active.ToolNames, new McpReadOnlyMode(readOnly, methods)));
            Assert.Equal(Command, route.Tool);
            Assert.Equal("viewpoints", route.Group);
            Assert.Equal(readOnly ? "read_only" : spec is "all" or "viewpoints" ? "available" : "profile_excluded", route.Status);
            if (route.Status == "available") Assert.Contains("sceneId", route.Parameters);
            else Assert.Null(route.Parameters);
        }
    }
}

[Collection("MCP stdio")]
public sealed class AnimatorPlaybackStdioTests
{
    [Theory]
    [InlineData("all", false)]
    [InlineData("all", true)]
    [InlineData("viewpoints", false)]
    [InlineData("viewpoints", true)]
    [InlineData("core", false)]
    public async Task PackagedSchemaDiscoveryAndAvailabilityAgree(string profile, bool readOnly)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var client = await McpCatalogResourceTests.ConnectAsync(profile, readOnly, timeout.Token);
        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        var available = !readOnly && profile is "all" or "viewpoints";
        Assert.Equal(available, tools.Any(t => t.Name == "animator_play_scene"));
        Assert.Equal(available, tools.Any(t => t.Name == "animator_check_path"));
        if (available)
            Assert.Equal(new[] { "instanceId", "sceneId", "stationaryPaths" }, tools.Single(t => t.Name == "animator_check_path")
                .ProtocolTool.InputSchema.GetProperty("required").EnumerateArray().Select(p => p.GetString()).Order());
        if (readOnly)
        {
            var refusal = await client.CallToolAsync("animator_check_path", new Dictionary<string, object?>
                { ["sceneId"] = "REF:" + new string('A', 64), ["stationaryPaths"] = new[] { "0/2" }, ["instanceId"] = "host" },
                cancellationToken: timeout.Token);
            Assert.True(refusal.IsError);
            Assert.Contains(ErrorCodes.ReadOnlyMode, Assert.Single(refusal.Content.OfType<TextContentBlock>()).Text);
        }
        if (available)
            await client.ReadResourceAsync(McpToolCatalogResources.CatalogUri + "/animator_check_path", cancellationToken: timeout.Token);
        else
            await Assert.ThrowsAsync<McpProtocolException>(() => client.ReadResourceAsync(
                McpToolCatalogResources.CatalogUri + "/animator_check_path", cancellationToken: timeout.Token).AsTask());
        if (available)
        {
            var schema = tools.Single(t => t.Name == "animator_play_scene").ProtocolTool.InputSchema;
            Assert.Equal(new[] { "sceneId" }, schema.GetProperty("required").EnumerateArray().Select(p => p.GetString()));
            Assert.Equal(24, schema.GetProperty("properties").GetProperty("steps").GetProperty("default").GetInt32());
        }
        else
            await Assert.ThrowsAsync<McpProtocolException>(() => client.ReadResourceAsync(
                McpToolCatalogResources.CatalogUri + "/animator_play_scene", cancellationToken: timeout.Token).AsTask());
        foreach (var phrase in new[] { "Play Animator scene", "Воспроизвести сцену аниматора", "Check Animator path", "Проверить препятствия на пути насоса" })
        {
            var result = await client.CallToolAsync("find_navisworks_action", new Dictionary<string, object?> { ["query"] = phrase },
                cancellationToken: timeout.Token);
            Assert.False(result.IsError is true);
            using var json = JsonDocument.Parse(Assert.Single(result.Content.OfType<TextContentBlock>(), c => c.Text.StartsWith('[')).Text);
            var route = Assert.Single(json.RootElement.EnumerateArray());
            Assert.Equal(phrase is "Check Animator path" or "Проверить препятствия на пути насоса" ? "animator_check_path" : "animator_play_scene",
                route.GetProperty("tool").GetString());
            Assert.Equal(readOnly ? "read_only" : available ? "available" : "profile_excluded", route.GetProperty("status").GetString());
        }
    }
}
