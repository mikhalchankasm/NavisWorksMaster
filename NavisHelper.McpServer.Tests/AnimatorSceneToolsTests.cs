using System.Reflection;
using System.Text.Json;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Host;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class AnimatorSceneToolsTests
{
    private const string Command = "animator_list_scenes";

    [Fact]
    public void SchemaDefaultsAndReadOnlyCapabilitiesAgree()
    {
        var method = typeof(AnimatorTools).GetMethod(nameof(AnimatorTools.AnimatorListScenes))!;
        Assert.Equal(Command, HostCommandNames.AnimatorListScenes);
        Assert.Equal(Command, McpReadOnlyMode.ToolName(method));
        Assert.Equal(typeof(Task<AnimatorScenesResponse>), method.ReturnType);
        var capabilities = method.GetCustomAttribute<ToolCapabilitiesAttribute>()!;
        Assert.Equal(ToolEffects.None, capabilities.Effects);
        Assert.True(capabilities.RequiresHost && capabilities.RequiresDocument);
        Assert.True(HostCommandEffects.IsKnown(Command));
        Assert.False(HostCommandEffects.RequiresApproval(Command));
        Assert.False(HostRequestPolicy.IsRequestGateBypassCommand(Command));
        Assert.True(new McpReadOnlyMode(true, [method]).IsAllowed(Command));
        var tool = McpServerTool.Create(method, _ => throw new InvalidOperationException());
        McpToolAnnotations.Apply([tool]);
        Assert.True(tool.ProtocolTool.Annotations!.ReadOnlyHint);
        Assert.False(tool.ProtocolTool.Annotations.DestructiveHint);
        var schema = tool.ProtocolTool.InputSchema;
        var fields = new[] { "offset", "limit", "instanceId", "navisworksVersion" };
        Assert.Equal(fields.Order(), schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
        Assert.True(!schema.TryGetProperty("required", out var required) || required.GetArrayLength() == 0);
        var parameters = method.GetParameters().ToDictionary(p => p.Name!);
        Assert.Equal(0, parameters["offset"].DefaultValue);
        Assert.Equal(50, parameters["limit"].DefaultValue);
        Assert.Equal("", parameters["instanceId"].DefaultValue);
        Assert.Equal("", parameters["navisworksVersion"].DefaultValue);
    }

    [Theory]
    [InlineData("Animator")]
    [InlineData("Сцены аниматора")]
    [InlineData("Покажи сцены аниматора")]
    [InlineData("Анимация объектов")]
    [InlineData("List Animator scenes")]
    [InlineData("Object animation scenes")]
    public void DiscoveryHonorsSingleProfileAndReadOnly(string query)
    {
        var methods = McpReadOnlyMode.RegisteredToolMethods().ToArray();
        var names = methods.Select(McpReadOnlyMode.ToolName).ToArray();
        foreach (var readOnly in new[] { false, true })
        foreach (var profile in new[] { "all", "viewpoints", "core", "sections", "reports", "all,-viewpoints" })
        {
            var active = McpToolProfile.Resolve(profile, names);
            var route = Assert.Single(NativeActionTools.Search(query, active.ToolNames, new McpReadOnlyMode(readOnly, methods)));
            Assert.Equal(Command, route.Tool);
            Assert.Equal("viewpoints", route.Group);
            var available = profile is "all" or "viewpoints";
            Assert.Equal(available ? "available" : "profile_excluded", route.Status);
            if (available) Assert.Contains("nextOffset", route.Parameters);
            else Assert.Null(route.Parameters);
        }
    }

    [Theory]
    [InlineData("Play Animator")]
    [InlineData("Измени сцены аниматора")]
    [InlineData("Camera animation")]
    public void DiscoveryDoesNotInferPlaybackEditsOrCameraScope(string query)
    {
        var methods = McpReadOnlyMode.RegisteredToolMethods().ToArray();
        var active = McpToolProfile.Resolve("all", methods.Select(McpReadOnlyMode.ToolName));
        Assert.DoesNotContain(NativeActionTools.Search(query, active.ToolNames, new McpReadOnlyMode(false, methods)), r => r.Tool == Command);
    }

    [Theory]
    [InlineData(0, 50, "", "", "", "")]
    [InlineData(7, 1, "host", "2026", "host", "")]
    [InlineData(int.MaxValue, 100, "doc:sample", "2027", "", "sample")]
    [InlineData(2, 50, "title:sample", "2024", "", "sample")]
    public async Task DispatchPreservesPagingTargetAndCancellation(int offset, int limit, string instance, string version, string host, string title)
    {
        using var cancellation = new CancellationTokenSource();
        var response = new AnimatorScenesResponse();
        var calls = 0;
        var tools = Create((request, token, target) =>
        {
            calls++;
            Assert.Equal(offset, request.Offset);
            Assert.Equal(limit, request.Limit);
            Assert.Equal(cancellation.Token, token);
            if (instance == "") Assert.Null(target);
            else
            {
                Assert.Equal(host, target.InstanceId);
                Assert.Equal(title, target.DocumentTitle);
                Assert.Equal(version, target.NavisworksVersion);
            }
            return Task.FromResult(response);
        });
        Assert.Same(response, await tools.AnimatorListScenes(offset, limit, instance, version, cancellation.Token));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(-1, 50)]
    [InlineData(0, 0)]
    [InlineData(0, 101)]
    public void InvalidPagingNeverDispatches(int offset, int limit)
    {
        var tools = Create((_, _, _) => throw new Xunit.Sdk.XunitException("Unexpected dispatch"));
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = tools.AnimatorListScenes(offset, limit); });
    }

    [Fact]
    public async Task DefaultRequestSurvivesHostEnvelopeSerialization()
    {
        var tools = Create((request, token, target) =>
        {
            Assert.Equal(default, token);
            Assert.Null(target);
            var json = HostRequestEnvelope.Build("id", "host", HostCommandNames.AnimatorListScenes, 1000, request, "session", null);
            var envelope = HostRequestJsonParser.ParseRequestObject(json);
            var restored = envelope["payload"]!.ToObject<AnimatorScenesRequest>(
                Newtonsoft.Json.JsonSerializer.Create(HostRequestJsonParser.CreateJsonSettings()))!;
            Assert.Equal(0, restored.Offset);
            Assert.Equal(50, restored.Limit);
            return Task.FromResult(new AnimatorScenesResponse());
        });
        await tools.AnimatorListScenes();
    }

    [Theory]
    [InlineData("ok", 7, true, 6)]
    [InlineData("empty", 0, false, null)]
    [InlineData("unavailable", 0, false, null)]
    public async Task HostStatesKindsAndDuplicateNamesSurviveWithoutReclassification(string status, int total, bool more, int? next)
    {
        var rows = status == "ok"
            ? "[{\"name\":\"Same\",\"index\":0,\"kind\":\"object\"},{\"name\":\"Same\",\"index\":1,\"kind\":\"mixed\"}," +
              "{\"kind\":\"camera\"},{\"kind\":\"section\"},{\"kind\":\"unknown\"},{\"kind\":\"future_kind\"}]" : "[]";
        var response = JsonSerializer.Deserialize<AnimatorScenesResponse>("{\"scenes\":" + rows + "}", HostBridgeClient.RequestJsonOptions)!;
        response.Status = status;
        response.Message = "Host explanation";
        response.Total = total;
        response.HasMore = more;
        response.NextOffset = next;
        var settings = HostRequestJsonParser.CreateJsonSettings();
        var wire = Newtonsoft.Json.JsonConvert.SerializeObject(response, settings);
        var restored = JsonSerializer.Deserialize<AnimatorScenesResponse>(wire, HostBridgeClient.RequestJsonOptions)!;
        Assert.Equal(status, restored.Status);
        Assert.Equal(response.Message, restored.Message);
        Assert.Equal(total, restored.Total);
        Assert.Equal(more, restored.HasMore);
        Assert.Equal(next, restored.NextOffset);
        Assert.Equal(status == "ok" ? 6 : 0, restored.Scenes.Count);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(restored, HostBridgeClient.RequestJsonOptions));
        if (status == "ok")
        {
            var scenes = json.RootElement.GetProperty("scenes");
            Assert.Equal(new[] { "object", "mixed", "camera", "section", "unknown", "future_kind" },
                scenes.EnumerateArray().Select(s => s.GetProperty("kind").GetString()));
            Assert.Equal("Same", scenes[0].GetProperty("name").GetString());
            Assert.Equal("Same", scenes[1].GetProperty("name").GetString());
            Assert.NotEqual(scenes[0].GetProperty("index").GetInt32(), scenes[1].GetProperty("index").GetInt32());
        }
        Assert.Same(restored, await Create((_, _, _) => Task.FromResult(restored)).AnimatorListScenes());
    }

    [Fact]
    public async Task HostErrorsAreNotConvertedToEmptyScenes()
    {
        var failure = new InvalidOperationException("Unavailable transport");
        var tools = Create((_, _, _) => Task.FromException<AnimatorScenesResponse>(failure));
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => tools.AnimatorListScenes()));
    }

    private static AnimatorTools Create(Func<AnimatorScenesRequest, CancellationToken, HostTargetOptions, Task<AnimatorScenesResponse>> list) =>
        new(new NavisworksToolContext(null, null, null, null, null), list);
}
