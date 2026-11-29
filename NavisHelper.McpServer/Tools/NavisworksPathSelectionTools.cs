using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class NavisworksPathSelectionTools : NavisworksToolBase
{
    public NavisworksPathSelectionTools(NavisworksToolContext context)
        : base(context)
    {
    }

    [McpServerTool]
    [Description("Resolves up to 5000 exact model-tree paths in one batched top-down prefix-trie walk (optionally under scopeHandle or scopeNodePath) without full-model scanning. Always returns a matchHandle for matched items, and optionally creates or overwrites a static Selection Set when name and apply=true are passed. Defaults to dry-run.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<CreateSelectionSetFromPathsResponse> CreateSelectionSetFromPaths(
        [Description("List of 1 to 5000 exact model-tree paths (' / ' or '/' separated), relative to the optional scope node or from the model root.")] List<string> paths,
        [Description("Optional Selection Set name to create when apply=true. May be omitted on dry-run to only resolve paths into matchHandle.")] string name = "",
        [Description("Optional match handle resolving to one anchor node; paths are matched under this node.")] string scopeHandle = "",
        [Description("Optional exact model-tree path to one anchor node; pass scopeHandle or scopeNodePath, not both.")] string scopeNodePath = "",
        [Description("Optional folder path under Selection Sets, for example Packages/MEP. Missing folders are created when apply=true.")] string folderPath = "",
        [Description("Replace an existing selection set with the same name in the target folder. Default is false.")] bool overwrite = false,
        [Description("Case-insensitive path segment matching. Default is true.")] bool ignoreCase = true,
        [Description("Maximum missing/ambiguous path samples returned. Default 50, max 200.")] int maxIssuesPreview = PathSelectionSetRules.DefaultMaxIssuesPreview,
        [Description("False previews and returns matchHandle only, true saves the Selection Set. Default is false/dry-run.")] bool apply = false,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.CreateSelectionSetFromPathsAsync(new CreateSelectionSetFromPathsRequest
        {
            Paths = paths ?? new List<string>(),
            ScopeHandle = scopeHandle,
            ScopeNodePath = scopeNodePath,
            Name = name,
            FolderPath = folderPath,
            Overwrite = overwrite,
            IgnoreCase = ignoreCase,
            MaxIssuesPreview = maxIssuesPreview,
            Apply = apply,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }
}
