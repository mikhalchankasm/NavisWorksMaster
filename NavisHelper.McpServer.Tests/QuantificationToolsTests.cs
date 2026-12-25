using System.Reflection;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Host;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class QuantificationToolsTests
{
    private const string Command = HostCommandNames.QuantificationListItems;

    [Fact]
    public void SchemaDefaultsCapabilitiesAndProfilesAgree()
    {
        var method = typeof(QuantificationTools).GetMethod(nameof(QuantificationTools.QuantificationListItems))!;
        Assert.Equal(typeof(Task<QuantificationResponse>), method.ReturnType);
        Assert.Equal("quantification_list_items", McpReadOnlyMode.ToolName(method));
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
        var fields = new[] { "afterRowId", "limit", "nameContains", "wbs", "rowId", "includeVariables", "instanceId", "navisworksVersion" };
        Assert.Equal(fields.Order(), schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
        Assert.True(!schema.TryGetProperty("required", out var required) || required.GetArrayLength() == 0);
        var parameters = method.GetParameters().ToDictionary(p => p.Name!);
        Assert.Equal(typeof(long), parameters["afterRowId"].ParameterType);
        Assert.Equal(typeof(long?), parameters["rowId"].ParameterType);
        Assert.Equal(0L, parameters["afterRowId"].DefaultValue);
        Assert.Equal(50, parameters["limit"].DefaultValue);
        Assert.Null(parameters["rowId"].DefaultValue);
        Assert.Equal(false, parameters["includeVariables"].DefaultValue);
        foreach (var name in new[] { "nameContains", "wbs", "instanceId", "navisworksVersion" })
            Assert.Equal("", parameters[name].DefaultValue);
        var names = McpReadOnlyMode.RegisteredToolMethods().Select(McpReadOnlyMode.ToolName).ToArray();
        Assert.Contains(Command, McpToolProfile.Resolve("reports", names).ToolNames);
        Assert.DoesNotContain(Command, McpToolProfile.Resolve("core", names).ToolNames);
        Assert.DoesNotContain(Command, McpToolProfile.Resolve("all,-reports", names).ToolNames);
    }

    [Theory]
    [InlineData("Quantification")]
    [InlineData("Quantification Workbook")]
    [InlineData("Ведомость объёмов")]
    [InlineData("Покажи позиции Quantification")]
    [InlineData("Список позиций Quantification")]
    [InlineData("Позиции Quantification")]
    [InlineData("Покажи ведомость объемов")]
    [InlineData("Ведомость объёмов работ")]
    [InlineData("Книга Quantification")]
    [InlineData("Покажи переменные позиции Quantification")]
    [InlineData("Show takeoff variables")]
    [InlineData("List takeoff items")]
    [InlineData("List Quantification items")]
    [InlineData("Show Quantification items")]
    public void NativeActionDiscoveryHonorsProfilesAndReadOnly(string query)
    {
        var methods = McpReadOnlyMode.RegisteredToolMethods().ToArray();
        var names = methods.Select(McpReadOnlyMode.ToolName).ToArray();
        foreach (var readOnly in new[] { false, true })
        foreach (var profile in new[] { "all", "reports", "core", "all,-reports" })
        {
            var active = McpToolProfile.Resolve(profile, names);
            var route = Assert.Single(NativeActionTools.Search(query, active.ToolNames, new McpReadOnlyMode(readOnly, methods)));
            Assert.Equal(Command, route.Tool);
            Assert.Equal("reports", route.Group);
            var available = profile is "all" or "reports";
            Assert.Equal(available ? "available" : "profile_excluded", route.Status);
            if (available)
            {
                Assert.Contains("limit=50 (1..100)", route.Parameters);
                Assert.Contains("nextAfterRowId", route.Parameters);
            }
            else Assert.Null(route.Parameters);
        }
    }

    [Theory]
    [InlineData("quantities")]
    [InlineData("объемы")]
    [InlineData("export Quantification")]
    [InlineData("Quantification CSV")]
    [InlineData("экспорт ведомости объемов")]
    public void NativeActionDiscoveryDoesNotInferQuantificationScopeOrExport(string query)
    {
        var methods = McpReadOnlyMode.RegisteredToolMethods().ToArray();
        var active = McpToolProfile.Resolve("all", methods.Select(McpReadOnlyMode.ToolName));
        Assert.DoesNotContain(NativeActionTools.Search(query, active.ToolNames, new McpReadOnlyMode(false, methods)), r => r.Tool == Command);
    }

    [Fact]
    public void FiltersAndPagingSurviveProtocolSerializers()
    {
        var request = new QuantificationRequest
        {
            AfterRowId = 4_000_000_000L, Limit = 100, NameContains = "Секция", Wbs = "1.2",
            RowId = 4_000_000_001L, IncludeVariables = true,
        };
        var settings = HostRequestJsonParser.CreateJsonSettings();
        var envelope = HostRequestEnvelope.Build("id", "instance", Command, 1000, request, "session", null);
        var decoded = HostRequestJsonParser.ParseRequestObject(envelope)["payload"]!
            .ToObject<QuantificationRequest>(Newtonsoft.Json.JsonSerializer.Create(settings))!;
        Assert.Equal(request.AfterRowId, decoded.AfterRowId);
        Assert.Equal(request.RowId, decoded.RowId);
        Assert.Equal(100, decoded.Limit);
        Assert.Equal(request.NameContains, decoded.NameContains);
        Assert.Equal(request.Wbs, decoded.Wbs);
        Assert.True(decoded.IncludeVariables);
        var response = new QuantificationResponse
        {
            Available = true, Reason = "", TotalItemCount = 3, MatchedItemCount = 2, ReturnedItemCount = 1,
            Items = [new() { RowId = request.RowId!.Value }], HasMore = true, NextAfterRowId = request.RowId,
        };
        var wire = Newtonsoft.Json.JsonConvert.SerializeObject(response, settings);
        var page = System.Text.Json.JsonSerializer.Deserialize<QuantificationResponse>(wire, HostBridgeClient.RequestJsonOptions)!;
        Assert.True(page.Available && page.HasMore);
        Assert.Equal(response.Reason, page.Reason);
        Assert.Equal(response.TotalItemCount, page.TotalItemCount);
        Assert.Equal(response.MatchedItemCount, page.MatchedItemCount);
        Assert.Equal(response.ReturnedItemCount, page.ReturnedItemCount);
        Assert.Equal(response.NextAfterRowId, page.NextAfterRowId);
        Assert.Single(page.Items);
        response = new QuantificationResponse { Available = false, Reason = "Quantification module unavailable" };
        wire = Newtonsoft.Json.JsonConvert.SerializeObject(response, settings);
        page = System.Text.Json.JsonSerializer.Deserialize<QuantificationResponse>(wire, HostBridgeClient.RequestJsonOptions)!;
        Assert.False(page.Available);
        Assert.Equal(response.Reason, page.Reason);
    }
}
