using NavisHelper.McpServer.Tools;
using NavisHelper.McpServer.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class AnimatorAuthoringAcceptance
{
    [Theory]
    [InlineData("Создать сцену аниматора")]
    [InlineData("Create Animator scene")]
    public void AuthoringRequiresAWriteEnabledProfile(string phrase)
    {
        var methods = McpReadOnlyMode.RegisteredToolMethods().ToList();
        var active = McpToolProfile.Resolve("viewpoints", methods.Select(McpReadOnlyMode.ToolName).ToList());
        var route = Assert.Single(NativeActionTools.Search(phrase, active.ToolNames, new McpReadOnlyMode(false, methods)));
        Assert.Equal("animator_create_scene", route.Tool);
        Assert.Equal("available", route.Status);
        Assert.Contains("previewToken", route.Parameters);
        var blocked = Assert.Single(NativeActionTools.Search(phrase, active.ToolNames, new McpReadOnlyMode(true, methods)));
        Assert.Equal("read_only", blocked.Status);
        var generic = phrase.StartsWith("Create", StringComparison.Ordinal) ? "Animator" : "Анимация объектов";
        var listing = Assert.Single(NativeActionTools.Search(generic, active.ToolNames, new McpReadOnlyMode(false, methods)));
        Assert.Equal("animator_list_scenes", listing.Tool);
        Assert.Equal("available", listing.Status);
    }
}

public sealed class AnimatorPlaybackDiscoveryAcceptance
{
    [Theory]
    [InlineData("Воспроизвести сцену аниматора")]
    [InlineData("Play Animator scene")]
    public void PlayIsDistinctFromListingAuthoringAndCamera(string phrase)
    {
        var methods = McpReadOnlyMode.RegisteredToolMethods().ToList();
        var active = McpToolProfile.Resolve("viewpoints", methods.Select(McpReadOnlyMode.ToolName).ToList());
        var hit = Assert.Single(NativeActionTools.Search(phrase, active.ToolNames, new McpReadOnlyMode(false, methods)));
        Assert.Equal("animator_play_scene", hit.Tool);
        Assert.Equal("available", hit.Status);
        Assert.Contains("sceneId", hit.Parameters);
        var blocked = Assert.Single(NativeActionTools.Search(phrase, active.ToolNames, new McpReadOnlyMode(true, methods)));
        Assert.Equal("read_only", blocked.Status);
    }
}
