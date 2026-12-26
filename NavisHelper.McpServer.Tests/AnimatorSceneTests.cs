using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Host;
using NavisHelper.McpServer.Services;
using Newtonsoft.Json;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class AnimatorSceneTests
{
    [Fact]
    public void ObjectIdentityNeedsASelectionTrack()
    {
        Assert.Equal("object", AnimatorSceneClassifier.Classify(1, 0, 0, 0));
        Assert.Equal("camera", AnimatorSceneClassifier.Classify(0, 1, 0, 0));
        Assert.Equal("unknown", AnimatorSceneClassifier.Classify(0, 0, 0, 1));
        Assert.Equal("animator_list_scenes", HostCommandNames.AnimatorListScenes);
    }

    [Theory]
    [InlineData(2, 0, 0, 0, "object")]
    [InlineData(0, 2, 0, 0, "camera")]
    [InlineData(0, 0, 2, 0, "section")]
    [InlineData(1, 1, 0, 0, "mixed")]
    [InlineData(1, 0, 1, 0, "mixed")]
    [InlineData(0, 1, 1, 0, "mixed")]
    [InlineData(1, 1, 1, 0, "mixed")]
    [InlineData(0, 0, 0, 0, "unknown")]
    [InlineData(1, 1, 1, 1, "unknown")]
    public void ClassificationRequiresCompleteEvidence(int selection, int camera, int section, int unknown, string expected)
        => Assert.Equal(expected, AnimatorSceneClassifier.Classify(selection, camera, section, unknown));

    [Theory]
    [InlineData(-1, 0, 0, 0)]
    [InlineData(0, -1, 0, 0)]
    [InlineData(0, 0, -1, 0)]
    [InlineData(0, 0, 0, -1)]
    public void NegativeCountsAreInvalid(int selection, int camera, int section, int unknown)
        => Assert.Throws<ArgumentOutOfRangeException>(() => AnimatorSceneClassifier.Classify(selection, camera, section, unknown));

    [Theory]
    [InlineData(-1, 50)]
    [InlineData(0, 0)]
    [InlineData(0, -1)]
    [InlineData(0, 101)]
    public void InvalidLimitsDoNotReadTheDocument(int offset, int limit)
        => Assert.Throws<ArgumentOutOfRangeException>(() => AnimatorSceneQuery.List(new() { Offset = offset, Limit = limit }, () => throw new Exception()));

    [Fact]
    public void DefaultsNullAndEmptyAreDistinctFromUnavailableAndUnclassified()
    {
        var request = new AnimatorScenesRequest();
        Assert.Equal((0, 50), (request.Offset, request.Limit));
        Assert.Throws<ArgumentNullException>(() => AnimatorSceneQuery.List(null!, () => throw new Exception()));
        var empty = AnimatorSceneQuery.List(request, () => []);
        Assert.Equal(("empty", 0, false, (int?)null), (empty.Status, empty.Total, empty.HasMore, empty.NextOffset));
        var unavailable = AnimatorSceneQuery.List(request, () => throw new NotSupportedException("private data"));
        Assert.Equal("unavailable", unavailable.Status);
        Assert.DoesNotContain("private data", unavailable.Message);
        Assert.Equal("unavailable", AnimatorSceneQuery.List(request, () => throw new ArgumentException("Invalid saved item")).Status);
        Assert.Empty(unavailable.Scenes);
        var unknown = AnimatorSceneQuery.List(request, () => [Row(0)]);
        Assert.Equal("ok", unknown.Status);
        Assert.Equal("unknown", Assert.Single(unknown.Scenes).Kind);
        Assert.NotNull(unknown.Scenes[0].Warning);
    }

    [Theory]
    [InlineData(0, 2, 2, true)]
    [InlineData(2, 1, 1, false)]
    [InlineData(3, 100, 0, false)]
    [InlineData(int.MaxValue, 100, 0, false)]
    public void PaginationPreservesNamesakesPositionsAndKinds(int offset, int limit, int count, bool more)
    {
        var page = AnimatorSceneQuery.List(new() { Offset = offset, Limit = limit },
            () => [Row(0, 1), Row(1, camera: 1), Row(2, 1, 1)]);
        Assert.Equal(("ok", 3, count, more), (page.Status, page.Total, page.Scenes.Count, page.HasMore));
        Assert.Equal(more ? (int?)(offset + count) : null, page.NextOffset);
        Assert.Equal(count, page.Scenes.Select(r => r.SceneId).Distinct().Count());
        Assert.Equal(Enumerable.Range(offset, count), page.Scenes.Select(r => r.Index));
        Assert.All(page.Scenes, r => Assert.Equal("same name", r.Name));
        if (offset == 0) Assert.Equal(new[] { "object", "camera" }, page.Scenes.Select(r => r.Kind));
    }

    [Fact]
    public void SnapshotFailureBoundsAndCancellationNeverReturnAPartialPage()
    {
        var request = new AnimatorScenesRequest { Limit = 1 };
        Assert.Equal("unavailable", AnimatorSceneQuery.List(request, () => [Row(0), null!]).Status);
        Assert.Equal("unavailable", AnimatorSceneQuery.List(request, () => Enumerable.Range(0, 1001).Select(i => Row(i)).ToList()).Status);
        Assert.Equal("unavailable", AnimatorSceneQuery.List(request, () => throw new InvalidOperationException()).Status);
        Assert.Throws<OperationCanceledException>(() => AnimatorSceneQuery.List(request, () => throw new OperationCanceledException()));
        using var deadline = HostRequestDeadline.Begin(1, () => 1);
        Assert.Throws<OperationCanceledException>(() => AnimatorSceneQuery.List(request, () => [Row(0)]));
    }

    [Fact]
    public void NamesAndPagesAreBoundedAndWireFormatSurvivesBothSerializers()
    {
        var request = new AnimatorScenesRequest { Offset = 2, Limit = 100 };
        var envelope = HostRequestEnvelope.Build("id", "host", HostCommandNames.AnimatorListScenes, 1000, request, "session", null);
        var payload = HostRequestJsonParser.ParseRequestObject(envelope)["payload"]!;
        var restored = payload.ToObject<AnimatorScenesRequest>(JsonSerializer.Create(HostRequestJsonParser.CreateJsonSettings()))!;
        Assert.Equal((2, 100), (restored.Offset, restored.Limit));
        var page = AnimatorSceneQuery.List(new() { Limit = 100 }, () => Enumerable.Range(0, 101).Select(i =>
        { var row = Row(i, 1); row.Name = new string('\u0001', 511) + "😀Камера"; return row; }).ToList());
        var wire = JsonConvert.SerializeObject(page, HostRequestJsonParser.CreateJsonSettings());
        var result = System.Text.Json.JsonSerializer.Deserialize<AnimatorScenesResponse>(wire, HostBridgeClient.RequestJsonOptions)!;
        Assert.Equal(("ok", 101, true, (int?)100), (result.Status, result.Total, result.HasMore, result.NextOffset));
        Assert.Equal(100, result.Scenes.Count);
        Assert.All(result.Scenes, r => { Assert.Equal(511, r.Name.Length); Assert.NotNull(r.Warning); Assert.Equal("object", r.Kind); });
        Assert.Equal(page.Scenes[0].SceneId, result.Scenes[0].SceneId);
        Assert.Equal(1, result.Scenes[0].SelectionCount);
        Assert.InRange(wire.Length, 1, 1024 * 1024 - 1);
    }

    [Fact]
    public void HostCommandUsesNormalDocumentDispatchWithoutApproval()
    {
        Assert.True(HostCommandEffects.IsKnown(HostCommandNames.AnimatorListScenes));
        Assert.False(HostCommandEffects.RequiresApproval(HostCommandNames.AnimatorListScenes));
        Assert.False(HostRequestPolicy.IsRequestGateBypassCommand(HostCommandNames.AnimatorListScenes));
        var router = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper/Agent/Host/AgentHostService.CommandRouter.cs"));
        Assert.Contains("Register<AnimatorScenesRequest>(HostCommandNames.AnimatorListScenes, true,", router);
        Assert.Contains("DeserializePayload<AnimatorScenesRequest>, AnimatorSceneReader.List", router);
    }

    [Fact]
    public void TracksUseItemEqualityAndNearestSceneWhileOpaqueGroupsAndCyclesStaySafe()
    {
        var parents = new Dictionary<string, string> { ["selection"] = "folder", ["folder"] = new string('a', 1), ["selection2"] = "opaque",
            ["camA"] = "a", ["camB"] = "b", ["b"] = "a", ["section"] = "c", ["opaque"] = "c" };
        var children = new Dictionary<string, IEnumerable<string>> { ["a"] = ["folder", "camA", "b"],
            ["folder"] = ["selection"], ["b"] = ["camB"], ["c"] = ["opaque", "section"], ["opaque"] = ["selection2"] };
        AnimatorScenesResponse Read() => AnimatorSceneQuery.List(new(), () => AnimatorSceneSnapshot.Read<string>(["a", "b", "c"],
            [["selection", "selection2"], ["camA", "camB"], ["section"]], [Row(0), Row(1), Row(2)],
            item => parents.GetValueOrDefault(item), item => children.GetValueOrDefault(item), item => item == "folder"));
        var result = Read();
        Assert.Equal("ok", result.Status);
        Assert.Equal(new[] { "mixed", "camera", "unknown" }, result.Scenes.Select(r => r.Kind));
        Assert.Equal((1, 1), (result.Scenes[0].SelectionCount, result.Scenes[0].CameraCount));
        Assert.Equal((0, 1), (result.Scenes[1].SelectionCount, result.Scenes[1].CameraCount));
        Assert.Equal((1, 1, 1), (result.Scenes[2].SelectionCount, result.Scenes[2].SectionCount, result.Scenes[2].UnknownCount));
        parents["folder"] = "selection";
        Assert.Equal("unavailable", Read().Status);
        parents["folder"] = "a";
        children["folder"] = ["folder"];
        Assert.Equal("unavailable", Read().Status);
    }

    private static AnimatorSceneRow Row(int index, int selection = 0, int camera = 0)
        => new() { SceneId = "REF:fixture:" + index, Name = "same name", SelectionCount = selection, CameraCount = camera };
}
