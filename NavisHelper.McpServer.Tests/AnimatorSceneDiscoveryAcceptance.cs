using NavisHelper.Agent.Contracts;
using Xunit;
using NavisHelper.McpServer.Tools;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tests;

public sealed class AnimatorSceneDiscoveryAcceptance
{
    [Theory]
    [InlineData("  ANIMATOR!  ")]
    [InlineData("Сцены   аниматора?")]
    public void DiscoverReadOnlyObjectSceneListing(string label)
    {
        var methods = McpReadOnlyMode.RegisteredToolMethods().ToList();
        var active = McpToolProfile.Resolve("viewpoints", methods.Select(McpReadOnlyMode.ToolName).ToList());
        var route = Assert.Single(NativeActionTools.Search(label, active.ToolNames, new McpReadOnlyMode(true, methods)));
        Assert.Equal("animator_list_scenes", route.Tool);
        Assert.Equal("available", route.Status);
        Assert.Contains("selectionCount", route.Parameters);
        Assert.Contains("sceneId", route.Parameters);
    }
}
