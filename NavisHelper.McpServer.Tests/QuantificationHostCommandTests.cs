using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Host;
using NavisHelper.McpServer.Services;
using Newtonsoft.Json;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class QuantificationHostCommandTests
{
    [Fact]
    public void ListItemsIsExplicitlyReadOnlyAndUsesNormalDispatch()
    {
        Assert.Equal("quantification_list_items", HostCommandNames.QuantificationListItems);
        Assert.True(HostCommandEffects.IsKnown(HostCommandNames.QuantificationListItems));
        Assert.False(HostCommandEffects.RequiresApproval(HostCommandNames.QuantificationListItems));
        Assert.Equal(HostRequestGateBypassKind.None,
            HostRequestPolicy.GetRequestGateBypassKind(HostCommandNames.QuantificationListItems));
        Assert.False(HostRequestPolicy.IsRequestGateBypassCommand(HostCommandNames.QuantificationListItems));
        Assert.False(HostRequestPolicy.IsOperationStatusPollCommand(HostCommandNames.QuantificationListItems));
    }

    [Theory]
    [InlineData(null, 4294967296L, false)]
    [InlineData(9007199254740993L, 9007199254740992L, true)]
    [InlineData(long.MaxValue, long.MaxValue - 1, false)]
    public void RequestSerializationPreservesEveryField(long? rowId, long afterRowId, bool includeVariables)
    {
        Assert.Equal(typeof(long?), typeof(QuantificationRequest).GetProperty(nameof(QuantificationRequest.RowId))!.PropertyType);
        Assert.Equal(typeof(long), typeof(QuantificationRequest).GetProperty(nameof(QuantificationRequest.AfterRowId))!.PropertyType);
        Assert.Equal(typeof(int), typeof(QuantificationRequest).GetProperty(nameof(QuantificationRequest.Limit))!.PropertyType);
        var request = new QuantificationRequest
        {
            RowId = rowId,
            AfterRowId = afterRowId,
            Limit = 75,
            NameContains = "Concrete \"B25\" / Бетон",
            Wbs = "01.02.003",
            IncludeVariables = includeVariables
        };

        var json = HostRequestEnvelope.Build("id", "host", HostCommandNames.QuantificationListItems, 1000, request, "session", null);
        var data = HostRequestJsonParser.ParseRequestObject(json)["payload"]!;
        var restored = data.ToObject<QuantificationRequest>(JsonSerializer.Create(HostRequestJsonParser.CreateJsonSettings()));

        Assert.NotNull(restored);
        Assert.Equal(rowId, restored.RowId);
        Assert.Equal(afterRowId, restored.AfterRowId);
        Assert.Equal(request.Limit, restored.Limit);
        Assert.Equal(request.NameContains, restored.NameContains);
        Assert.Equal(request.Wbs, restored.Wbs);
        Assert.Equal(includeVariables, restored.IncludeVariables);
    }

    [Fact]
    public void ResponsePreservesDisplayValuesAndIdsAcrossHostAndClient()
    {
        const long id = 9007199254740993L;
        var result = new QuantificationResponse
        {
            Available = true, HasMore = true, NextAfterRowId = id,
            TotalItemCount = 4, MatchedItemCount = 2, ReturnedItemCount = 1,
            Items = [new() { RowId = id, ParentId = 42, Wbs = "007.02", Name = "Стены",
                Variables = [new() { Name = "Area", DisplayName = "Площадь", Value = "1,25 м²", ActiveUnits = "SquareMeters" }] }]
        };
        var wire = JsonConvert.SerializeObject(result, HostRequestJsonParser.CreateJsonSettings());
        var page = System.Text.Json.JsonSerializer.Deserialize<QuantificationResponse>(wire, HostBridgeClient.RequestJsonOptions)!;
        Assert.True(page.Available && page.HasMore);
        Assert.Equal(id, page.NextAfterRowId);
        var item = Assert.Single(page.Items);
        Assert.Equal(id, item.RowId);
        Assert.Equal(42, item.ParentId);
        Assert.Equal("007.02", item.Wbs);
        var variable = Assert.Single(item.Variables);
        Assert.Equal("1,25 м²", variable.Value);
        Assert.Equal("SquareMeters", variable.ActiveUnits);
    }
}
