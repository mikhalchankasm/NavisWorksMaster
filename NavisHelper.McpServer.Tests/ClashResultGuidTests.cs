using System.Text.Json;
using ModelContextProtocol;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using Xunit;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashResultGuidTests
{
    private const string NativeGuid = "abcd1234-5678-4abc-9def-1234567890ab";

    [Fact]
    public void NativeGuidUsesDFormatAndUnavailableOrEmptyIdentityIsUnknown()
    {
        Assert.Equal(NativeGuid, ClashResultGuidHelper.Read(() => Guid.Parse(NativeGuid.ToUpperInvariant())));
        Assert.Null(ClashResultGuidHelper.Read(() => Guid.Empty));
        Assert.Null(ClashResultGuidHelper.Read(() => throw new InvalidOperationException("Native GUID unavailable")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GuidSurvivesPagingAndSerializationWithItsGroupedRow(bool mcp)
    {
        var rows = new List<ClashResultSummary>
        {
            new() { ResultHandle = "clash-result:1:1", Name = "Earlier row" },
            new()
            {
                ResultHandle = "clash-result:2:3", TestHandle = "clash-test:2", Name = "Grouped result",
                GroupPath = "Outer / Inner", GroupHandle = "clash-group:2:1",
                ResultGuid = ClashResultGuidHelper.Read(() => Guid.Parse(NativeGuid))
            },
            new() { ResultHandle = "clash-result:2:4", Name = "Unknown identity" }
        };
        var page = ClashResultPagingHelper.CreateLimitPage(offset: 1, limit: 1, totalCount: rows.Count);
        var response = new ClashListResultsResponse
        {
            ResultOffset = page.Offset, NextResultOffset = page.NextOffset, HasMoreResults = page.HasMore,
            Results = rows.Skip(page.Offset).Take(page.ReturnedCount).ToList(), ReturnedResultCount = page.ReturnedCount
        };
        var options = Options(mcp);
        var json = JsonSerializer.Serialize(response, options);
        using var wire = JsonDocument.Parse(json);
        var row = wire.RootElement.GetProperty("results")[0];
        Assert.Equal(NativeGuid, row.GetProperty(mcp ? "resultGuid" : "result_guid").GetString());
        var decoded = JsonSerializer.Deserialize<ClashListResultsResponse>(json, options)!;
        var returned = Assert.Single(decoded.Results);
        Assert.Equal(NativeGuid, returned.ResultGuid);
        Assert.Equal(rows[1].ResultHandle, returned.ResultHandle);
        Assert.Equal(rows[1].TestHandle, returned.TestHandle);
        Assert.Equal(rows[1].GroupPath, returned.GroupPath);
        Assert.Equal(rows[1].GroupHandle, returned.GroupHandle);
        Assert.Equal(2, decoded.NextResultOffset);
        Assert.True(decoded.HasMoreResults);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void IsolationReturnsGuidInDryRunAndApply(bool mcp, bool apply)
    {
        var response = new ClashIsolateResultResponse
        {
            Apply = apply, Applied = apply, ResultHandle = "clash-result:2:3", TestHandle = "clash-test:2",
            GroupPath = "Outer / Inner", ResultGuid = ClashResultGuidHelper.Read(() => Guid.Parse(NativeGuid))
        };
        var options = Options(mcp);
        var json = JsonSerializer.Serialize(response, options);
        using var wire = JsonDocument.Parse(json);
        Assert.Equal(NativeGuid, wire.RootElement.GetProperty(mcp ? "resultGuid" : "result_guid").GetString());
        var decoded = JsonSerializer.Deserialize<ClashIsolateResultResponse>(json, options)!;
        Assert.Equal(NativeGuid, decoded.ResultGuid);
        Assert.Equal(response.ResultHandle, decoded.ResultHandle);
        Assert.Equal(response.GroupPath, decoded.GroupPath);
        Assert.Equal(apply, decoded.Apply);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnknownGuidIsOmittedFromListingAndIsolation(bool mcp)
    {
        foreach (var guid in new[] { ClashResultGuidHelper.Read(() => Guid.Empty),
            ClashResultGuidHelper.Read(() => throw new InvalidOperationException()) })
        {
            object[] responses = { new ClashResultSummary { ResultGuid = guid }, new ClashIsolateResultResponse { ResultGuid = guid } };
            foreach (var response in responses)
            {
                using var wire = JsonDocument.Parse(JsonSerializer.Serialize(response, response.GetType(), Options(mcp)));
                Assert.False(wire.RootElement.TryGetProperty(mcp ? "resultGuid" : "result_guid", out _));
                // The host writes Newtonsoft snake_case before the bridge reads the typed response.
                var hostWire = JObject.Parse(JsonConvert.SerializeObject(response, new JsonSerializerSettings
                {
                    NullValueHandling = NullValueHandling.Ignore,
                    ContractResolver = new DefaultContractResolver { NamingStrategy = new SnakeCaseNamingStrategy() }
                }));
                Assert.Null(hostWire.Property("result_guid"));
            }
        }
    }

    [Fact]
    public void DedupeRetainsFirstRowsNativeGuidAndPositionalHandle()
    {
        var first = new ClashResultSummary { TestIndex = 1, ResultHandle = "clash-result:1:1", ResultGuid = NativeGuid };
        var duplicate = new ClashResultSummary
        {
            TestIndex = 1, ResultHandle = "clash-result:1:2", ResultGuid = "11111111-2222-4333-8444-555555555555"
        };
        var deduped = ClashResultDeduper.Dedupe(new[] { first, duplicate });
        Assert.Same(first, Assert.Single(deduped.Kept));
        Assert.Equal(1, deduped.FoldedCount);
        Assert.Equal(NativeGuid, deduped.Kept[0].ResultGuid);
        Assert.Equal("clash-result:1:1", deduped.Kept[0].ResultHandle);
    }

    [Fact]
    public void NativeReadIsWiredIntoRecursiveSummaryBuilderAndBeforeIsolationDryRun()
    {
        // SDK-dependent traversal and apply behavior still require curator L3.
        var services = Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services");
        var builder = File.ReadAllText(Path.Combine(services, "ClashReportService.DataSupport.cs"));
        Assert.Contains("ResultGuid = ClashResultGuidHelper.Read(() => result.Guid)", builder, StringComparison.Ordinal);
        Assert.Contains("EnumerateClashResultSummaries(group.Children,", builder, StringComparison.Ordinal);
        var isolation = File.ReadAllText(Path.Combine(services, "ClashIsolationService.cs"));
        var read = isolation.IndexOf("ResultGuid = ClashResultGuidHelper.Read(() => result.Guid)", StringComparison.Ordinal);
        Assert.InRange(read, 0, isolation.IndexOf("if (!response.Apply)", StringComparison.Ordinal) - 1);
    }

    private static JsonSerializerOptions Options(bool mcp) =>
        mcp ? McpJsonUtilities.DefaultOptions : HostBridgeClient.RequestJsonOptions;
}
