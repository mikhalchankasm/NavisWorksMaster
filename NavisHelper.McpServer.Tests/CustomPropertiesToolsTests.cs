using System.Reflection;
using System.Text.Json;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class CustomPropertiesToolsTests
{
    private static CustomPropertiesInputRow Row() => new()
    { Key = "001", Tab = " QA ", Property = "Code", Value = "" };

    [Fact]
    public void PreservesTextAndUsesSnakeCaseOnlyOnBridge()
    {
        var rows = JsonSerializer.Deserialize<List<CustomPropertiesInputRow>>(
            """[{"key":"001","tab":" QA ","property":"Code","value":""}]""")!;
        rows.Add(Row());
        rows[1].Tab = "Review";
        rows[1].Value = " 0002 ";
        var request = NavisworksCustomPropertiesTools.CreateRequest(rows, " Item ", " Code ", true);
        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(request, HostBridgeClient.RequestJsonOptions));
        var root = wire.RootElement;
        Assert.Equal(" Item ", root.GetProperty("key_category").GetString());
        Assert.Equal(" Code ", root.GetProperty("key_property").GetString());
        Assert.True(root.GetProperty("apply").GetBoolean());
        Assert.False(root.TryGetProperty("keyCategory", out _));
        Assert.Equal("001", root.GetProperty("rows")[0].GetProperty("key").GetString());
        Assert.Equal(" QA ", root.GetProperty("rows")[0].GetProperty("tab").GetString());
        Assert.Equal("", root.GetProperty("rows")[0].GetProperty("value").GetString());
        Assert.Equal("Review", request.Rows[1].Tab);
        Assert.Equal(" 0002 ", request.Rows[1].Value);
        Assert.Equal("custom_properties_set", HostCommandNames.CustomPropertiesSet);
    }

    [Fact]
    public void DefaultDisplayNameMatchOmitsBothSelectorsOnTheWire()
    {
        var request = NavisworksCustomPropertiesTools.CreateRequest(new() { Row() }, "", "", false);
        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(request, HostBridgeClient.RequestJsonOptions));
        Assert.False(wire.RootElement.TryGetProperty("key_category", out _));
        Assert.False(wire.RootElement.TryGetProperty("key_property", out _));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(10000, true)]
    [InlineData(10001, false)]
    public void EnforcesRowBounds(int count, bool valid)
    {
        var rows = Enumerable.Range(0, count).Select(_ => Row()).ToList();
        if (valid)
            Assert.Equal(count, NavisworksCustomPropertiesTools.CreateRequest(rows, "", "", false).Rows.Count);
        else
            Assert.Throws<HostCallException>(() => NavisworksCustomPropertiesTools.CreateRequest(rows, "", "", false));
    }

    [Theory]
    [InlineData("key", null)]
    [InlineData("key", " ")]
    [InlineData("tab", "")]
    [InlineData("property", "\t")]
    [InlineData("value", null)]
    public void InvalidRowsFailBeforeHostDiscovery(string field, string value)
    {
        var row = Row();
        typeof(CustomPropertiesInputRow).GetProperty(field, BindingFlags.Public | BindingFlags.Instance |
            BindingFlags.IgnoreCase)!.SetValue(row, value);
        var tool = new NavisworksCustomPropertiesTools(new NavisworksToolContext(null, null, null, null, null));
        var error = Assert.Throws<HostCallException>(() => { _ = tool.CustomPropertiesSet(new() { row }); });
        Assert.Equal(ErrorCodes.SchemaViolation, error.ErrorCode);
    }

    [Theory]
    [InlineData(null, "", "")]
    [InlineData("null", "", "")]
    [InlineData("valid", "Item", "")]
    [InlineData("valid", "", "Code")]
    [InlineData("valid", " ", "Code")]
    public void RejectsAbsentRowsAndIncompleteKeySelectors(string input, string category, string property)
    {
        var rows = input == null ? null : new List<CustomPropertiesInputRow> { input == "null" ? null : Row() };
        Assert.Throws<HostCallException>(() => NavisworksCustomPropertiesTools.CreateRequest(rows, category, property, false));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"tab\":\"QA\",\"property\":\"Code\",\"value\":\"\"}")]
    [InlineData("{\"key\":\"001\",\"property\":\"Code\",\"value\":\"\"}")]
    [InlineData("{\"key\":\"001\",\"tab\":\"QA\",\"value\":\"\"}")]
    [InlineData("{\"key\":\"001\",\"tab\":\"QA\",\"property\":\"Code\"}")]
    [InlineData("{\"key\":1,\"tab\":\"QA\",\"property\":\"Code\",\"value\":\"\"}")]
    [InlineData("{\"key\":\"001\",\"tab\":\"QA\",\"property\":\"Code\",\"value\":false}")]
    [InlineData("{\"key\":\"001\",\"tab\":\"QA\",\"property\":\"Code\",\"value\":\"\",\"extra\":1}")]
    public void JsonRejectsMissingNonTextAndUnknownFields(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CustomPropertiesInputRow>(json));

    [Fact]
    public void SchemaRoutingProfileAndReadOnlyPolicyAreExplicit()
    {
        var methods = McpReadOnlyMode.RegisteredToolMethods().ToList();
        var method = methods.Single(candidate => candidate.Name == "CustomPropertiesSet");
        var capabilities = method.GetCustomAttribute<ToolCapabilitiesAttribute>()!;
        Assert.Equal(ToolEffects.Document, capabilities.Effects);
        Assert.True(capabilities.RequiresHost && capabilities.RequiresDocument);
        var tool = McpServerTool.Create(method, _ => throw new InvalidOperationException("not invoked"));
        var schema = tool.ProtocolTool.InputSchema;
        Assert.Contains(schema.GetProperty("required").EnumerateArray(), node => node.GetString() == "rows");
        var properties = schema.GetProperty("properties");
        Assert.False(properties.GetProperty("apply").GetProperty("default").GetBoolean());
        Assert.True(properties.TryGetProperty("keyCategory", out _));
        Assert.True(properties.TryGetProperty("keyProperty", out _));
        Assert.True(properties.TryGetProperty("instanceId", out _));
        Assert.True(properties.TryGetProperty("navisworksVersion", out _));
        var rowSchema = properties.GetProperty("rows").GetProperty("items");
        Assert.Equal(new[] { "key", "property", "tab", "value" },
            rowSchema.GetProperty("required").EnumerateArray().Select(node => node.GetString()).OrderBy(name => name));
        Assert.All(rowSchema.GetProperty("properties").EnumerateObject(),
            field => Assert.Equal("string", field.Value.GetProperty("type").GetString()));
        var names = methods.Select(McpReadOnlyMode.ToolName);
        Assert.Contains("custom_properties_set", McpToolProfile.Resolve("reports", names).ToolNames);
        Assert.DoesNotContain("custom_properties_set", McpToolProfile.Resolve("core", names).ToolNames);
        Assert.False(new McpReadOnlyMode(true, methods).IsAllowed("custom_properties_set"));
        Assert.True(new McpReadOnlyMode(false, methods).IsAllowed("custom_properties_set"));
    }
}
