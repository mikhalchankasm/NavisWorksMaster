using System.Reflection;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Resources;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class TimelinerAnimationToolsTests
{
    private static readonly string Scene = "REF:" + new string('A', 64);
    private static readonly string Token = new('a', 32);
    private static readonly NavisworksToolContext Context = new(null, null, null, null, null);

    [Theory]
    [InlineData(nameof(TimelinerTools.TimelinerBindAnimation), "timeliner_bind_animation", true)]
    [InlineData(nameof(TimelinerTools.TimelinerSimulateAnimation), "timeliner_simulate_animation", false)]
    public void SchemaEffectsAndGuardsAgree(string methodName, string command, bool document)
    {
        var effect = document ? ToolEffects.Document : ToolEffects.View;
        var method = typeof(TimelinerTools).GetMethod(methodName)!;
        Assert.Equal("", method.GetParameters().Single(p => p.Name == "instanceId").DefaultValue);
        var capabilities = method.GetCustomAttribute<ToolCapabilitiesAttribute>()!;
        Assert.Equal(effect, capabilities.Effects);
        Assert.True(capabilities.RequiresHost && capabilities.RequiresDocument);
        Assert.True(HostCommandEffects.IsKnown(command));
        Assert.Equal(effect == ToolEffects.Document, HostCommandEffects.RequiresApproval(command));
        Assert.False(new McpReadOnlyMode(true, [method]).IsAllowed(command));
        var tool = McpServerTool.Create(method, _ => throw new InvalidOperationException());
        McpToolAnnotations.Apply([tool]);
        Assert.False(tool.ProtocolTool.Annotations!.ReadOnlyHint);
        Assert.False(tool.ProtocolTool.Annotations.IdempotentHint);
        Assert.Equal(effect == ToolEffects.Document, tool.ProtocolTool.Annotations.DestructiveHint);
        Assert.Equal(new[] { "indexPath", "sceneId" }, tool.ProtocolTool.InputSchema.GetProperty("required")
            .EnumerateArray().Select(p => p.GetString()));
    }

    [Theory]
    [InlineData("host", "2026", "host", "", 2, "success")]
    [InlineData("doc:sample", "2027", "", "sample", 50, "unobserved_motion")]
    [InlineData("title:sample", "2025", "", "sample", 24, "success")]
    [InlineData("", "", "", "", 24, "unobserved_motion")]
    public async Task PreviewApplyReadbackAndSimulationForwardUnchanged(
        string instance, string version, string host, string title, int steps, string status)
    {
        using var cancellation = new CancellationTokenSource();
        var link = new TimelinerAnimationResponse { PreviewToken = Token, PriorSceneName = "scene", ReadbackBehavior = "Scale" };
        var simulation = new TimelinerSimulationResponse { Status = status, GeometryCount = 1, Restored = true };
        var calls = 0;
        void Target(CancellationToken token, HostTargetOptions target)
        {
            Assert.Equal(cancellation.Token, token);
            if (instance == "" && version == "") Assert.Null(target);
            else Assert.Equal((host, title, version), (target.InstanceId, target.DocumentTitle, target.NavisworksVersion));
        }
        var tools = new TimelinerTools(Context, (request, token, target) =>
        {
            Target(token, target);
            Assert.Equal(("0/1", Scene, calls == 1, calls == 1 ? Token : ""),
                (request.IndexPath, request.SceneId, request.Apply, request.PreviewToken));
            using var wire = JsonDocument.Parse(HostRequestEnvelope.Build("id", "host", HostCommandNames.TimelinerBindAnimation,
                1000, request, "session", null));
            var payload = wire.RootElement.GetProperty("payload");
            Assert.Equal("0/1", payload.GetProperty("index_path").GetString());
            Assert.Equal(Scene, payload.GetProperty("scene_id").GetString());
            Assert.Equal(request.Apply, payload.GetProperty("apply").GetBoolean());
            Assert.Equal(request.PreviewToken, payload.GetProperty("preview_token").GetString());
            calls++;
            return Task.FromResult(link);
        }, (request, token, target) =>
        {
            Target(token, target);
            Assert.Equal(("0/1", Scene, steps), (request.IndexPath, request.SceneId, request.Steps));
            return Task.FromResult(simulation);
        });
        Assert.Same(link, await tools.TimelinerBindAnimation("0/1", Scene, instanceId: instance,
            navisworksVersion: version, cancellationToken: cancellation.Token));
        Assert.Same(link, await tools.TimelinerBindAnimation("0/1", Scene, true, Token, instance, version, cancellation.Token));
        Assert.Same(link, await tools.TimelinerBindAnimation("0/1", Scene, instanceId: instance,
            navisworksVersion: version, cancellationToken: cancellation.Token));
        Assert.Same(simulation, await tools.TimelinerSimulateAnimation("0/1", Scene, steps, instanceId: instance,
            navisworksVersion: version, cancellationToken: cancellation.Token));
        Assert.Equal(3, calls);
    }

    [Theory]
    [InlineData(null, "valid", false, "", 24)]
    [InlineData("", "valid", false, "", 24)]
    [InlineData("0//1", "valid", false, "", 24)]
    [InlineData("-1", "valid", false, "", 24)]
    [InlineData("0", null, false, "", 24)]
    [InlineData("0", "", false, "", 24)]
    [InlineData("0", "lower", false, "", 24)]
    [InlineData("0", "newline", false, "", 24)]
    [InlineData("0", "valid", true, "", 24)]
    [InlineData("0", "valid", true, "ABC", 24)]
    [InlineData("0", "valid", true, "uppercase", 24)]
    [InlineData("0", "valid", true, "newline", 24)]
    [InlineData("0", "valid", false, "", 1)]
    [InlineData("0", "valid", false, "", 51)]
    public void MalformedInputsNeverDispatch(string path, string scene, bool apply, string token, int steps)
    {
        scene = scene switch { "valid" => Scene, "lower" => Scene.ToLowerInvariant(), "newline" => Scene + "\n", _ => scene };
        token = token switch { "uppercase" => Token.ToUpperInvariant(), "newline" => Token + "\n", _ => token };
        var tools = new TimelinerTools(Context, (_, _, _) => throw new Xunit.Sdk.XunitException("Dispatched bind"),
            (_, _, _) => throw new Xunit.Sdk.XunitException("Dispatched simulation"));
        if (steps == 24) Assert.ThrowsAny<ArgumentException>(() => { _ = tools.TimelinerBindAnimation(path, scene, apply, token); });
        if (!apply) Assert.ThrowsAny<ArgumentException>(() => { _ = tools.TimelinerSimulateAnimation(path, scene, steps); });
    }

    [Theory]
    [InlineData(ErrorCodes.HostBusy)]
    [InlineData(ErrorCodes.RequestTimeout)]
    [InlineData(ErrorCodes.CommandFailed)]
    [InlineData("cancelled")]
    public async Task ErrorsAndCancellationPropagateOnceWithoutRetry(string code)
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Exception failure = code == "cancelled" ? new OperationCanceledException(cancellation.Token) : new HostCallException(code, "failed");
        var binds = 0; var simulations = 0;
        var tools = new TimelinerTools(Context,
            (_, token, _) => { Assert.Equal(cancellation.Token, token); binds++; return Task.FromException<TimelinerAnimationResponse>(failure); },
            (_, token, _) => { Assert.Equal(cancellation.Token, token); simulations++; return Task.FromException<TimelinerSimulationResponse>(failure); });
        Assert.Same(failure, await Record.ExceptionAsync(() => tools.TimelinerBindAnimation("0", Scene, cancellationToken: cancellation.Token)));
        Assert.Same(failure, await Record.ExceptionAsync(() => tools.TimelinerSimulateAnimation("0", Scene, cancellationToken: cancellation.Token)));
        Assert.Equal((1, 1), (binds, simulations));
        Assert.False(HostBridgeClient.CanRetryBusy(HostCommandNames.TimelinerBindAnimation, code));
        Assert.False(HostBridgeClient.CanRetryBusy(HostCommandNames.TimelinerSimulateAnimation, code));
    }
}

[Collection("MCP stdio")]
public sealed class TimelinerAnimationStdioTests
{
    [Theory]
    [InlineData("all", false)]
    [InlineData("reports,viewpoints", false)]
    [InlineData("reports,viewpoints", true)]
    [InlineData("all,-reports", false)]
    [InlineData("core", false)]
    public async Task PackagedDiscoverySchemasAndRefusalsAgree(string profile, bool readOnly)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var client = await McpCatalogResourceTests.ConnectAsync(profile, readOnly, timeout.Token);
        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        var available = !readOnly && profile is "all" or "reports,viewpoints";
        if (profile == "reports,viewpoints")
        {
            Assert.Contains(tools, t => t.Name == "animator_list_scenes");
            Assert.Contains(tools, t => t.Name == "timeliner_list_tasks");
        }
        foreach (var (command, phrases) in new[] {
            ("timeliner_bind_animation", new[] { "Привязать сцену к задаче", "Bind Animator scene" }),
            ("timeliner_simulate_animation", new[] { "Проверить движение по датам", "Simulate TimeLiner animation" }) })
        {
            Assert.Equal(available, tools.Any(t => t.Name == command));
            if (available)
            {
                var fields = tools.Single(t => t.Name == command).ProtocolTool.InputSchema.GetProperty("properties");
                Assert.Equal("string", fields.GetProperty("instanceId").GetProperty("type").GetString());
                if (command == "timeliner_bind_animation") Assert.False(fields.GetProperty("apply").GetProperty("default").GetBoolean());
                else
                {
                    Assert.Equal(24, fields.GetProperty("steps").GetProperty("default").GetInt32());
                    Assert.Equal(2, fields.GetProperty("steps").GetProperty("minimum").GetInt32());
                    Assert.Equal(50, fields.GetProperty("steps").GetProperty("maximum").GetInt32());
                }
            }
            else
            {
                await Assert.ThrowsAsync<McpProtocolException>(() => client.ReadResourceAsync(
                    McpToolCatalogResources.CatalogUri + "/" + command, cancellationToken: timeout.Token).AsTask());
                var refused = await client.CallToolAsync(command, new Dictionary<string, object?>(), cancellationToken: timeout.Token);
                Assert.True(refused.IsError);
                Assert.Contains(refused.Content.OfType<TextContentBlock>(), c => c.Text.Contains(readOnly ? ErrorCodes.ReadOnlyMode : "Unknown tool"));
            }
            foreach (var phrase in phrases)
            {
                var result = await client.CallToolAsync("find_navisworks_action", new Dictionary<string, object?> { ["query"] = phrase },
                    cancellationToken: timeout.Token);
                Assert.False(result.IsError is true);
                using var json = JsonDocument.Parse(Assert.Single(result.Content.OfType<TextContentBlock>(), c => c.Text.StartsWith('[')).Text);
                var route = Assert.Single(json.RootElement.EnumerateArray());
                Assert.Equal(command, route.GetProperty("tool").GetString());
                Assert.Equal("reports", route.GetProperty("group").GetString());
                Assert.Equal(readOnly ? "read_only" : available ? "available" : "profile_excluded", route.GetProperty("status").GetString());
            }
        }
    }
}
