using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class SimilarSelectionTests
{
    private sealed record Item(int NativeId, string Name = "same");

    [Theory]
    [InlineData("instances")]
    [InlineData("same_name")]
    [InlineData("same_type")]
    public void DispatchDeduplicatesNativeIdentityAndReportsActualSelection(string mode)
    {
        var calls = new List<string>();
        var seed = new Item(1);
        var candidates = new[] { seed, new Item(1), new Item(2) };
        var result = SimilarSelectionRules.Apply(new SelectItemsRequest { Mode = mode }, new[] { seed },
            _ => { calls.Add("instances"); return candidates; }, _ => "native-value",
            key => { calls.Add(key); return candidates; },
            items => { Assert.Equal(new[] { 1, 2 }, items.Select(i => i.NativeId)); calls.Add("write"); },
            () => { calls.Add("count"); return 7; });
        Assert.Equal(new[] { mode == "instances" ? "instances" : "native-value", "write", "count" }, calls);
        Assert.Equal(mode, result.Mode);
        Assert.Equal(7, result.SelectedItemCount);
        Assert.Equal(7, result.TotalSelectedItemCount);
        Assert.Empty(result.Results);
        Assert.Equal(0, result.SelectedHandleCount);
        Assert.False(result.Partial);
    }

    [Theory]
    [InlineData("instances", true, null)]
    [InlineData("same_name", false, "h")]
    [InlineData("same_type", false, " ")]
    [InlineData("invalid", false, null)]
    [InlineData("replace", false, "h")]
    public void InvalidRequestCannotDiscoverOrWrite(string mode, bool clear, string? handle)
    {
        var request = new SelectItemsRequest { Mode = mode, Clear = clear };
        if (handle != null) request.MatchHandles.Add(handle);
        var exception = Assert.Throws<SimilarSelectionException>(() => SimilarSelectionRules.Apply(request, new[] { new Item(1) },
            _ => throw new Exception("discovery"), _ => throw new Exception("value"), _ => throw new Exception("search"),
            _ => throw new Exception("write"), () => throw new Exception("count")));
        Assert.Equal(ErrorCodes.SchemaViolation, exception.ErrorCode);
    }

    [Theory]
    [InlineData(0, false, "no_selection")]
    [InlineData(257, false, "too_heavy")]
    [InlineData(1, true, "too_heavy")]
    public void EmptySelectionAndOverflowPreserveSelection(int seeds, bool overflow, string code)
    {
        int writes = 0;
        var exception = Assert.Throws<SimilarSelectionException>(() => SimilarSelectionRules.Apply(
            new SelectItemsRequest { Mode = "instances" }, Enumerable.Range(0, seeds).Select(i => new Item(i)),
            item => overflow ? Enumerable.Repeat(item, SimilarSelectionRules.MaxCandidates + 1) : new[] { item },
            _ => "unused", _ => throw new Exception("search"), _ => writes++, () => 0));
        Assert.Equal(code, exception.ErrorCode);
        Assert.Equal(0, writes);
    }

    [Theory]
    [InlineData(0)] // Before discovery.
    [InlineData(1)] // After a native result, before collecting it.
    [InlineData(2)] // Enumeration finishes, immediately before replacement.
    public void CancellationNeverWrites(int cancelAt)
    {
        using var cancellation = new CancellationTokenSource();
        using var deadline = HostRequestDeadline.Begin(10000, () => 0, cancellation.Token);
        if (cancelAt == 0) cancellation.Cancel();
        int writes = 0;
        IEnumerable<Item> Discover(Item seed)
        {
            if (cancelAt == 1) cancellation.Cancel();
            yield return seed;
            if (cancelAt == 2) cancellation.Cancel();
        }
        Assert.Throws<OperationCanceledException>(() => SimilarSelectionRules.Apply(new SelectItemsRequest { Mode = "instances" },
            new[] { new Item(1) }, Discover, _ => "unused", _ => throw new Exception("search"), _ => writes++, () => 0));
        Assert.Equal(0, writes);
    }

    [Fact]
    public void DeadlineAndMissingNativeValueNeverWrite()
    {
        long elapsed = 0;
        using var deadline = HostRequestDeadline.Begin(5, () => elapsed);
        Assert.Throws<OperationCanceledException>(() => SimilarSelectionRules.Apply(new SelectItemsRequest { Mode = "same_name" },
            new[] { new Item(1) }, _ => throw new Exception("instances"), _ => { elapsed = 5; return "value"; },
            _ => throw new Exception("search after deadline"), _ => throw new Exception("write"), () => 0));
        elapsed = 0;
        var exception = Assert.Throws<SimilarSelectionException>(() => SimilarSelectionRules.Apply(new SelectItemsRequest { Mode = "same_type" },
            new[] { new Item(1) }, _ => throw new Exception("instances"), _ => "",
            _ => throw new Exception("search"), _ => throw new Exception("write"), () => 0));
        Assert.Equal(ErrorCodes.SchemaViolation, exception.ErrorCode);
    }

    [Fact]
    public void DiscoveryKeepsExistingToolCountAndSelectionProfile()
    {
        var methods = McpReadOnlyMode.RegisteredToolMethods().ToArray();
        var method = Assert.Single(methods, m => m.Name == "SelectItems");
        var tool = McpServerTool.Create(method, _ => throw new Exception("not invoked"));
        var schema = JsonNode.Parse(tool.ProtocolTool.InputSchema.GetRawText())!;
        Assert.Equal("replace", schema["properties"]!["mode"]!["default"]!.GetValue<string>());
        foreach (var mode in new[] { "instances", "same_name", "same_type" }) Assert.Contains("mode='" + mode + "'", tool.ProtocolTool.Description);
        Assert.Contains("select_items", McpToolProfile.Sets["selection"]);
    }
}
