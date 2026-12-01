using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class NavisworksDocumentTools : NavisworksToolBase
{
    public NavisworksDocumentTools(NavisworksToolContext context)
        : base(context)
    {
    }

    [McpServerTool]
    [Description("Saves the active Navisworks document to its current path. This writes model changes immediately and runs on the Navisworks UI thread.")]
    [ToolCapabilities(ToolEffects.Document | ToolEffects.Files, RequiresHost = true, RequiresDocument = true)]
    public Task<SaveDocumentResponse> SaveDocument(
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.SaveDocumentAsync(new SaveDocumentRequest(), cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Saves the active Navisworks document to a specified .nwd or .nwf path. Existing files are protected unless overwrite=true. Use .nwd to produce a self-contained deliverable with geometry.")]
    [ToolCapabilities(ToolEffects.Document | ToolEffects.Files, RequiresHost = true, RequiresDocument = true)]
    public Task<SaveDocumentResponse> SaveDocumentAs(
        [Description("Absolute target path with a .nwd or .nwf extension.")] string path,
        [Description("Allow replacing an existing target file. Default is false.")] bool overwrite = false,
        [Description("Embed textures in the NWD, like Publish > Embed Textures; the file is written with Publish and stays resavable. Needs a .nwd path. Default false.")] bool embedTextures = false,
        [Description("Optional NWD format year, e.g. 2018; empty keeps the current format. Needs a .nwd path.")] string fileVersion = "",
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.SaveDocumentAsAsync(new SaveDocumentAsRequest
        {
            Path = path,
            Overwrite = overwrite,
            EmbedTextures = embedTextures,
            FileVersion = fileVersion,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Refreshes the active Navisworks document from disk (equivalent to Home > Project > Refresh / F5), reloading linked source files modified since they were opened. Runs on the Navisworks UI thread and reports whether any files were updated.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<RefreshDocumentResponse> RefreshDocument(
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.RefreshDocumentAsync(new RefreshDocumentRequest(), cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

}
