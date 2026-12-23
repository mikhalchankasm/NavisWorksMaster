using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class ItemHyperlinksTools : NavisworksToolBase
{
    public ItemHyperlinksTools(NavisworksToolContext context)
        : base(context)
    {
    }

    [McpServerTool]
    [Description("List, add or edit links on one model item. Never navigates to links. Preview changes first. Native readback must match before committing.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<ItemHyperlinksResponse> ItemHyperlinks(
        [Description("list, add or edit.")] string operation,
        [Description("A single match handle resolving to one item.")] string matchHandle,
        [Description("New link name for add or edit.")] string name = "",
        [Description("Absolute HTTP, HTTPS or file URI, without credentials.")] string url = "",
        [Description("Zero-based edit index from list.")] int index = -1,
        [Description("Original link name for edit.")] string expectedName = "",
        [Description("Original URL for edit.")] string expectedUrl = "",
        [Description("False previews. True applies the requested change.")] bool apply = false,
        [Description("Optional explicit Navisworks host instance ID.")] string instanceId = "",
        [Description("Optional Navisworks version when exactly one host matches.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.ItemHyperlinksAsync(new ItemHyperlinksRequest
        {
            Operation = operation, MatchHandle = matchHandle, Name = name, Url = url, Index = index,
            ExpectedName = expectedName, ExpectedUrl = expectedUrl,
            Apply = apply,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }
}
