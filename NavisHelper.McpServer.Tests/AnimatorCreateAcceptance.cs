using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public class AnimatorCreateAcceptance
{
    [Fact]
    public void PreviewIsDefaultAndHostRecognisesTheWrite()
    {
        Assert.False(new AnimatorCreateRequest().Apply);
        Assert.True(HostCommandEffects.IsKnown("animator_create_scene"));
        Assert.True(HostCommandEffects.RequiresApproval("animator_create_scene"));
    }

    private static AnimatorCreateRequest Plan() => new() { Name = "Translation", Keyframes =
        [new() { TimeSeconds = 0, XMm = 0, YMm = 0, ZMm = 0 }, new() { TimeSeconds = 2, XMm = 10, YMm = -20, ZMm = 30 }] };

    public static IEnumerable<object[]> InvalidPlans()
    {
        foreach (var edit in new Action<AnimatorCreateRequest>[] {
            r => r.Name = null!, r => r.Name = " ", r => r.Name = "a\nb", r => r.Name = new string('a', 129),
            r => r.Keyframes = null!, r => r.Keyframes.Clear(), r => r.Keyframes.RemoveAt(1), r => r.Keyframes.Add(null!),
            r => r.Keyframes = Enumerable.Repeat(r.Keyframes[1], 101).ToList(),
            r => r.Keyframes[1].TimeSeconds = null, r => r.Keyframes[1].XMm = null,
            r => r.Keyframes[1].YMm = null, r => r.Keyframes[1].ZMm = null,
            r => r.Keyframes[1].TimeSeconds = double.NaN, r => r.Keyframes[1].XMm = double.PositiveInfinity,
            r => r.Keyframes[1].YMm = double.NegativeInfinity, r => r.Keyframes[1].ZMm = double.NaN,
            r => r.Keyframes[1].TimeSeconds = 0, r => r.Keyframes[1].TimeSeconds = -1, r => r.Keyframes[1].TimeSeconds = 3601,
            r => r.Keyframes[0].TimeSeconds = 1, r => r.Keyframes[0].XMm = 1,
            r => r.Keyframes[1].XMm = 1000001, r => r.Keyframes[1].YMm = -1000001, r => r.Keyframes[1].ZMm = 1000001,
            r => r.Keyframes[1].XMm = r.Keyframes[1].YMm = r.Keyframes[1].ZMm = 0 })
        { var request = Plan(); edit(request); yield return new object[] { request }; }
    }
    [Theory, MemberData(nameof(InvalidPlans))]
    public void InvalidPlansCannotReachWrites(AnimatorCreateRequest request)
    {
        Assert.Throws<ArgumentException>(() => AnimatorCreateValidation.Validate(request));
        var slot = new AnimatorCreatePreview(); var good = Plan(); request.Apply = true; request.PreviewToken = slot.Issue(good, () => true);
        Assert.Throws<ArgumentException>(() => slot.Consume(request, () => throw new Exception("Unexpected write")));
    }
    [Theory]
    [InlineData(0, false, false)] [InlineData(101, false, false)] [InlineData(1, true, false)] [InlineData(1, false, true)]
    public void SelectionAndDuplicateGuards(int count, bool root, bool duplicate)
        => Assert.Throws<ArgumentException>(() => AnimatorCreateValidation.Validate(Plan(), count, root, duplicate));

    [Fact]
    public void InclusiveLimitsAndExactWireComponents()
    {
        var request = Plan(); request.Name = new string('a', 128);
        request.Keyframes = Enumerable.Range(0, 100).Select(i => new AnimatorKeyframe
            { TimeSeconds = i * 3600.0 / 99, XMm = i == 0 ? 0 : 1e6, YMm = i == 0 ? 0 : -1e6, ZMm = 0 }).ToList();
        AnimatorCreateValidation.Validate(request, 100);
        var options = NavisHelper.McpServer.Services.HostBridgeClient.RequestJsonOptions;
        var wire = System.Text.Json.JsonSerializer.Serialize(request, options);
        using var json = System.Text.Json.JsonDocument.Parse(wire);
        var first = json.RootElement.GetProperty("keyframes")[0];
        foreach (var key in new[] { "time_seconds", "x_mm", "y_mm", "z_mm" })
            Assert.True(first.TryGetProperty(key, out _), key);
        var client = System.Text.Json.JsonSerializer.SerializeToElement(request.Keyframes[0], System.Text.Json.JsonSerializerOptions.Web);
        foreach (var key in new[] { "timeSeconds", "xMm", "yMm", "zMm" })
            Assert.True(client.TryGetProperty(key, out _), key);
        var restored = Newtonsoft.Json.JsonConvert.DeserializeObject<AnimatorCreateRequest>(wire,
            NavisHelper.Agent.Host.HostRequestJsonParser.CreateJsonSettings())!;
        Assert.Equal(request.Keyframes[99].YMm, restored.Keyframes[99].YMm);
        Assert.Null(System.Text.Json.JsonSerializer.Deserialize<AnimatorKeyframe>("{}", options)!.XMm);
    }
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    [InlineData(6)] [InlineData(7)] [InlineData(8)] [InlineData(9)] [InlineData(10)] [InlineData(11)]
    public void ChangedExpiredReplacedOrStalePreviewsNeverWrite(int change)
    {
        var now = DateTime.UtcNow; bool unchanged = true; var slot = new AnimatorCreatePreview(() => now); var request = Plan();
        request.PreviewToken = slot.Issue(request, () => unchanged); request.Apply = true;
        switch (change) {
            case 0: unchanged = false; break; case 1: now = now.AddMinutes(2); break; case 2: request.Name += " changed"; break;
            case 3: request.Keyframes[1].TimeSeconds = 3; break; case 4: request.Keyframes[1].XMm = 11; break;
            case 5: request.Keyframes[1].YMm = 11; break; case 6: request.Keyframes[1].ZMm = 11; break;
            case 7: request.PreviewToken = "forged"; break; case 8: slot.Issue(Plan(), () => true); break;
            case 9: slot.Clear(); break; case 10: request.Apply = false; break; case 11: request.Keyframes.Reverse(); break;
        }
        Assert.Throws<ArgumentException>(() => slot.Consume(request, () => throw new Exception("Unexpected write")));
        Assert.Throws<ArgumentException>(() => slot.Consume(request, () => throw new Exception("Unexpected retry")));
    }
    [Fact]
    public void UnchangedPlanWritesOnceAndFailedWritesConsumeToken()
    {
        var slot = new AnimatorCreatePreview(); var request = Plan(); int writes = 0;
        request.PreviewToken = slot.Issue(request, () => true); Assert.Equal(0, writes); request.Apply = true;
        slot.Consume(request, () => writes++); Assert.Equal(1, writes);
        Assert.Throws<ArgumentException>(() => slot.Consume(request, () => writes++)); Assert.Equal(1, writes);
        request.PreviewToken = slot.Issue(request, () => true);
        Assert.Throws<InvalidOperationException>(() => slot.Consume(request, () => throw new InvalidOperationException()));
        Assert.Throws<ArgumentException>(() => slot.Consume(request, () => writes++)); Assert.Equal(1, writes);
    }
    [Fact]
    public void NativeWriteIsTransactionalAndVerificationPrecedesCommit()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper/Agent/Host/AnimatorCreateHandler.cs"));
        var operations = new[] { "BeginTransaction(", "InsertItemCopy(", "selection.GetSelectedItems(document)", "key.GetTime()", "key.GetTranslation()", "transaction.Commit()" };
        var positions = operations.Select(s => source.IndexOf(s, StringComparison.Ordinal)).ToArray();
        Assert.All(positions, p => Assert.True(p >= 0)); Assert.Equal(positions.OrderBy(p => p), positions);
        foreach (var forbidden in new[] { "OverridePermanentTransform", "OverrideTemporaryTransform", "CopyFrom(", "SaveFile(", "Play(" })
            Assert.DoesNotContain(forbidden, source);
        Assert.False(HostRequestPolicy.IsRequestGateBypassCommand(HostCommandNames.AnimatorCreateScene));
        var router = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper/Agent/Host/AgentHostService.CommandRouter.cs"));
        Assert.Contains("Register<AnimatorCreateRequest>(HostCommandNames.AnimatorCreateScene, true,", router);
    }
}
