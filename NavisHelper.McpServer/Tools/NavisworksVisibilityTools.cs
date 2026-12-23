using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class NavisworksVisibilityTools : NavisworksToolBase
{
    public NavisworksVisibilityTools(NavisworksToolContext context)
        : base(context)
    {
    }

    [McpServerTool]
    [Description("Reset permanent item transforms or restore original hyperlinks. Preview scope first. Apply targets the current selection or entire document.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<ResetItemOverridesResponse> ResetItemOverrides(
        [Description("transforms or hyperlinks. Does not reset materials or visibility.")] string operation,
        [Description("selection or document. Both are explicit.")] string scope,
        [Description("False previews. True applies the requested change.")] bool apply = false,
        [Description("Optional explicit Navisworks host instance ID.")] string instanceId = "",
        [Description("Optional Navisworks version when exactly one host matches.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.ResetItemOverridesAsync(new ResetItemOverridesRequest
        {
            Operation = operation, Scope = scope,
            Apply = apply,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Hides every item except the current Navisworks selection. Dry-run returns affected root/source-file scope summaries before applying.")]
    [ToolCapabilities(ToolEffects.View, RequiresHost = true, RequiresDocument = true)]
    public Task<HideUnselectedResponse> HideUnselected(
        [Description("False previews the action, true applies it. Default is false/dry-run.")] bool apply = false,
        [Description("Maximum affected item preview rows to return. Default is 10, maximum is 50.")] int previewLimit = 10,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.HideUnselectedAsync(new HideUnselectedRequest
        {
            Apply = apply,
            PreviewLimit = previewLimit,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Hides the current Navisworks selection. Default scope='self' hides selected nodes directly (fast and preserves nested visibility); pass scope='subtree' to walk descendants (capped at 50000 items). Dry-run returns affected root/source-file scope summaries before applying. The selection is kept, so unhide_selected can show it again.")]
    [ToolCapabilities(ToolEffects.View, RequiresHost = true, RequiresDocument = true)]
    public Task<HideSelectedResponse> HideSelected(
        [Description("False previews the action, true applies it. Default is false/dry-run.")] bool apply = false,
        [Description("Maximum affected item preview rows to return. Default is 10, maximum is 50.")] int previewLimit = 10,
        [Description("Traversal scope: 'self' (default, hides only the selected nodes) or 'subtree' (walks descendants, capped at 50000 items).")] string scope = "self",
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.HideSelectedAsync(new HideSelectedRequest
        {
            Apply = apply,
            PreviewLimit = previewLimit,
            Scope = scope,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Shows the current Navisworks selection if it is hidden. Default scope='self' unhides only the selected nodes and preserves manually hidden descendants; pass scope='subtree' to also unhide descendants (capped at 50000 items). Dry-run returns affected root/source-file scope summaries before applying.")]
    [ToolCapabilities(ToolEffects.View, RequiresHost = true, RequiresDocument = true)]
    public Task<UnhideSelectedResponse> UnhideSelected(
        [Description("False previews the action, true applies it. Default is false/dry-run.")] bool apply = false,
        [Description("Maximum affected item preview rows to return. Default is 10, maximum is 50.")] int previewLimit = 10,
        [Description("Traversal scope: 'self' (default, unhides only the selected nodes) or 'subtree' (also unhides hidden descendants, capped at 50000 items).")] string scope = "self",
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.UnhideSelectedAsync(new UnhideSelectedRequest
        {
            Apply = apply,
            PreviewLimit = previewLimit,
            Scope = scope,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Makes the current Navisworks selection actually visible by unhiding selected items and any hidden ancestors needed for visibility. Dry-run returns affected root/source-file scope summaries before applying.")]
    [ToolCapabilities(ToolEffects.View, RequiresHost = true, RequiresDocument = true)]
    public Task<RevealSelectedResponse> RevealSelected(
        [Description("False previews the action, true applies it. Default is false/dry-run.")] bool apply = false,
        [Description("Maximum affected item preview rows to return. Default is 10, maximum is 50.")] int previewLimit = 10,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.RevealSelectedAsync(new RevealSelectedRequest
        {
            Apply = apply,
            PreviewLimit = previewLimit,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Shows all hidden items and then hides everything except the current Navisworks selection. Dry-run returns root/source-file scope summaries for the re-hide portion; review previouslyHiddenItemCount separately before applying.")]
    [ToolCapabilities(ToolEffects.View, RequiresHost = true, RequiresDocument = true)]
    public Task<IsolateSelectedResponse> IsolateSelected(
        [Description("False previews the action, true applies it. Default is false/dry-run.")] bool apply = false,
        [Description("Maximum affected item preview rows to return. Default is 10, maximum is 50.")] int previewLimit = 10,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.IsolateSelectedAsync(new IsolateSelectedRequest
        {
            Apply = apply,
            PreviewLimit = previewLimit,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Set or clear Required for all instances of selected items during navigation, or reset all Required flags in the document. Preserves hidden state. Dry-run by default.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<RequiredItemsResponse> RequiredItems(
        [Description("set or clear targets the current selection. reset_all affects the entire document regardless of selection.")] string operation,
        [Description("False previews scope. True applies the operation to the current state.")] bool apply = false,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version when exactly one host matches.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.RequiredItemsAsync(new RequiredItemsRequest
        {
            Operation = operation,
            Apply = apply,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

    [McpServerTool]
    [Description("Shows all currently hidden Navisworks items, rechecking newly exposed nested nodes in up to 8 passes and 10 seconds. " +
        "Stops on no progress, cancellation or budget; native calls cannot be interrupted. Preserves selection. " +
        "Dry-run returns affected root/source-file scope summaries before applying. Check revealedItemCount, remainingHiddenCount and warnings after apply.")]
    [ToolCapabilities(ToolEffects.View, RequiresHost = true, RequiresDocument = true)]
    public Task<ShowAllResponse> ShowAll(
        [Description("False previews the action, true applies it. Default is false/dry-run.")] bool apply = false,
        [Description("Maximum affected item preview rows to return. Default is 10, maximum is 50.")] int previewLimit = 10,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.ShowAllAsync(new ShowAllRequest
        {
            Apply = apply,
            PreviewLimit = previewLimit,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }

}
