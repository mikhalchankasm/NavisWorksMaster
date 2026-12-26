using System.Reflection;
using System.Text.Json;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class AnimatorCreateToolsTests
{
    private const string Command = "animator_create_scene";
    private static List<AnimatorKeyframeInput> Keys() =>
    [
        new() { TimeSeconds = 0, XMm = 0, YMm = 0, ZMm = 0 },
        new() { TimeSeconds = 1, XMm = 100, YMm = 20, ZMm = -30 },
        new() { TimeSeconds = 2, XMm = 0, YMm = 0, ZMm = 0 }
    ];
    private static AnimatorTools Create(Func<AnimatorCreateRequest, CancellationToken, HostTargetOptions, Task<AnimatorCreateResponse>> send) =>
        new(new NavisworksToolContext(null, null, null, null, null), null, send);

    [Fact]
    public void TypedSchemaEffectsAndConsentDefaultsAgree()
    {
        var method = typeof(AnimatorTools).GetMethod(nameof(AnimatorTools.AnimatorCreateScene))!;
        Assert.Equal(Command, HostCommandNames.AnimatorCreateScene);
        Assert.True(HostCommandEffects.RequiresApproval(Command));
        var effects = method.GetCustomAttribute<ToolCapabilitiesAttribute>()!;
        Assert.Equal(ToolEffects.Document, effects.Effects);
        Assert.True(effects.RequiresHost && effects.RequiresDocument);
        var tool = McpServerTool.Create(method, _ => throw new InvalidOperationException());
        McpToolAnnotations.Apply([tool]);
        Assert.False(tool.ProtocolTool.Annotations!.ReadOnlyHint);
        Assert.True(tool.ProtocolTool.Annotations.DestructiveHint);
        Assert.False(tool.ProtocolTool.Annotations.IdempotentHint);
        var schema = tool.ProtocolTool.InputSchema;
        Assert.Equal(new[] { "name", "keyframes" }, schema.GetProperty("required").EnumerateArray().Select(p => p.GetString()));
        var fields = schema.GetProperty("properties");
        Assert.Equal(new[] { "apply", "instanceId", "keyframes", "name", "navisworksVersion", "previewToken" },
            fields.EnumerateObject().Select(p => p.Name).Order());
        Assert.False(fields.GetProperty("apply").GetProperty("default").GetBoolean());
        Assert.Equal("", fields.GetProperty("previewToken").GetProperty("default").GetString());
        var keys = fields.GetProperty("keyframes");
        Assert.Equal("array", keys.GetProperty("type").GetString());
        Assert.Equal(2, keys.GetProperty("minItems").GetInt32());
        Assert.Equal(100, keys.GetProperty("maxItems").GetInt32());
        var item = keys.GetProperty("items");
        var names = new[] { "timeSeconds", "xMm", "yMm", "zMm" };
        Assert.Equal(names, item.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(names, item.GetProperty("required").EnumerateArray().Select(p => p.GetString()).Order());
        Assert.All(item.GetProperty("properties").EnumerateObject(), p => Assert.Equal("number", p.Value.GetProperty("type").GetString()));
    }

    [Theory]
    [InlineData(false, "", "", "", "", "")]
    [InlineData(true, "consent", "host", "2026", "host", "")]
    [InlineData(true, "consent", "doc:sample", "2027", "", "sample")]
    [InlineData(false, "", "title:sample", "2024", "", "sample")]
    public async Task ForwardsConsentKeysTargetAndCancellation(bool apply, string consent, string instance, string version, string host, string title)
    {
        using var cancellation = new CancellationTokenSource();
        var response = new AnimatorCreateResponse { Applied = apply, Verified = apply, Summary = "host result" };
        var keys = Keys();
        var calls = 0;
        var tool = Create((request, token, target) =>
        {
            calls++;
            Assert.Equal("Motion", request.Name);
            Assert.Equal(apply, request.Apply);
            Assert.Equal(consent, request.PreviewToken);
            Assert.Equal(cancellation.Token, token);
            if (instance == "") Assert.Null(target);
            else Assert.Equal((host, title, version), (target.InstanceId, target.DocumentTitle, target.NavisworksVersion));
            Assert.Equal(keys.Select(k => (k.TimeSeconds, k.XMm, k.YMm, k.ZMm)),
                request.Keyframes.Select(k => (k.TimeSeconds!.Value, k.XMm!.Value, k.YMm!.Value, k.ZMm!.Value)));
            var wire = HostRequestEnvelope.Build("id", "host", Command, 1000, request, "session", null);
            using var json = JsonDocument.Parse(wire);
            var payload = json.RootElement.GetProperty("payload");
            Assert.Equal(consent, payload.GetProperty("preview_token").GetString());
            Assert.Equal(new[] { "time_seconds", "x_mm", "y_mm", "z_mm" },
                payload.GetProperty("keyframes")[1].EnumerateObject().Select(p => p.Name).Order());
            var restored = JsonSerializer.Deserialize<AnimatorCreateRequest>(payload.GetRawText(), HostBridgeClient.RequestJsonOptions)!;
            Assert.Equal(100d, restored.Keyframes[1].XMm);
            return Task.FromResult(response);
        });
        Assert.Same(response, await tool.AnimatorCreateScene("Motion", keys, apply, consent, instance, version, cancellation.Token));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("token")]
    [InlineData("name")]
    [InlineData("few")]
    [InlineData("many")]
    [InlineData("null")]
    [InlineData("missing")]
    [InlineData("time")]
    [InlineData("nan")]
    [InlineData("origin")]
    public void InvalidInputsNeverDispatch(string invalid)
    {
        var keys = Keys();
        if (invalid == "few") keys.RemoveRange(1, 2);
        if (invalid == "many") keys = Enumerable.Range(0, 101).Select(i => new AnimatorKeyframeInput
            { TimeSeconds = i, XMm = i, YMm = 0, ZMm = 0 }).ToList();
        if (invalid == "null") keys[1] = null!;
        if (invalid == "time") keys[1].TimeSeconds = 0;
        if (invalid == "nan") keys[1].XMm = double.NaN;
        if (invalid == "origin") keys[0].XMm = 1;
        var calls = 0;
        var tool = Create((_, _, _) => { calls++; return Task.FromResult(new AnimatorCreateResponse()); });
        Assert.NotNull(Record.Exception(() => { _ = tool.AnimatorCreateScene(invalid == "name" ? " " : "Motion",
            invalid == "missing" ? null! : keys, invalid == "token", " "); }));
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"timeSeconds\":0,\"xMm\":0,\"yMm\":0}")]
    [InlineData("{\"time_seconds\":0,\"x_mm\":0,\"y_mm\":0,\"z_mm\":0}")]
    [InlineData("{\"timeSeconds\":0,\"xMm\":0,\"yMm\":0,\"zMm\":null}")]
    public void InputRejectsMissingOrPrivateWireFields(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<AnimatorKeyframeInput>(json));

    [Theory]
    [InlineData("  CREATE   ANIMATOR SCENE! ")]
    [InlineData("Создать сцену аниматора")]
    [InlineData("создай сцену аниматора")]
    [InlineData("анимировать выделение")]
    [InlineData("animate selection")]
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
            if (route.Status != "available") Assert.Null(route.Parameters);
            else Assert.Contains("previewToken", route.Parameters);
        }
    }

    [Fact]
    public async Task HostFailurePropagatesOnce()
    {
        var failure = new HostCallException(ErrorCodes.CommandFailed, "expired preview");
        var calls = 0;
        var tool = Create((_, _, _) => { calls++; return Task.FromException<AnimatorCreateResponse>(failure); });
        Assert.Same(failure, await Assert.ThrowsAsync<HostCallException>(() => tool.AnimatorCreateScene("Motion", Keys(), true, "expired")));
        Assert.Equal(1, calls);
    }
}
