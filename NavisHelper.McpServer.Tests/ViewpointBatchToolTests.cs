using System.Reflection;
using ModelContextProtocol.Server;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ViewpointBatchToolTests
{
    [Fact]
    public void TheSchema_ListsEveryFieldOfAView_AndSavesNothingByDefault()
    {
        var method = typeof(NavisworksViewpointBatchTools).GetMethod("CreateViewpointsBatch", BindingFlags.Instance | BindingFlags.Public);
        Assert.NotNull(method);
        var schema = McpServerTool.Create(method, _ => throw new InvalidOperationException()).ProtocolTool.InputSchema;
        var properties = schema.GetProperty("properties");

        Assert.False(properties.GetProperty("apply").GetProperty("default").GetBoolean());
        Assert.Equal(new[] { "views" }, schema.GetProperty("required").EnumerateArray().Select(item => item.GetString()));
        var view = properties.GetProperty("views").GetProperty("items").GetProperty("properties");
        foreach (var field in new[] { "name", "folderPath", "position", "target", "direction", "up", "projection", "heightField", "isolateHandles" })
            Assert.True(view.TryGetProperty(field, out _), field);
    }
}
