using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.McpServer.Tools;

internal sealed class NavisworksItemAppearanceTools : NavisworksToolBase
{
    public NavisworksItemAppearanceTools(NavisworksToolContext context) : base(context) { }

    [McpServerTool]
    [Description("Reads each item's original and current colour and transparency and whether they are overrides (Override Color/Transparency, model_color_scheme, appearance profiles). Read-only.")]
    [ToolCapabilities(ToolEffects.None, RequiresHost = true, RequiresDocument = true)]
    public Task<ItemAppearanceResponse> ItemAppearance(
        [Description("Match handles from find_items or other queries; pass these or useSelection=true, not both.")] List<string> matchHandles = null,
        [Description("Read the current selection instead of matchHandles. Default false.")] bool useSelection = false,
        [Description("Maximum returned items, clamped to 1-500; counts cover all geometry items. Default 50.")] int maxItems = 50,
        [Description("Optional explicit Navisworks host instance_id.")] string instanceId = "",
        [Description("Optional Navisworks version, when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default) =>
        _hostBridgeClient.ItemAppearanceAsync(new ItemAppearanceRequest
        { MatchHandles = matchHandles, UseSelection = useSelection, MaxItems = maxItems }, cancellationToken, CreateTarget(instanceId, navisworksVersion));

    [McpServerTool]
    [Description("Default mode resets permanent colour and transparency overrides of given items to their original materials, like Reset Appearance in Navisworks, " +
        "as one undo step. Unlike model_color_scheme reset it works on any items. Dry-run by default. " +
        "Dry-run resolves only handles/selection: targetItemCount is exact; geometry itemCount and overriddenItemCount are unknown. " +
        "Apply expands target geometry and checks cancellation/deadline before mutation; native API calls cannot be interrupted. " +
        "resetAllPermanent=true resets all permanent overrides document-wide. " +
        "Alternatively resetAllTemporary=true clears temporary colours and transparency from ALL sources across the document. Omit targets and preview first.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<ResetAppearanceResponse> ResetAppearance(
        [Description("Match handles from find_items or other queries; pass these or useSelection=true, not both.")] List<string> matchHandles = null,
        [Description("Reset the current selection instead of matchHandles. Default false.")] bool useSelection = false,
        [Description("False previews explicit target counts without changing the document or reading descendants/materials. True resets overrides. Default false.")] bool apply = false,
        [Description("Clear all temporary materials document-wide, including saved viewpoint and preview effects. " +
            "Preserves permanent materials. No matchHandles or useSelection=true. Requires apply=true to mutate.")] bool resetAllTemporary = false,
        [Description("Reset permanent colour and transparency document-wide. Exclusive with all other targets. Preview before apply.")] bool resetAllPermanent = false,
        [Description("Optional explicit Navisworks host instance_id.")] string instanceId = "",
        [Description("Optional Navisworks version, when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        // Reject mixed requests before forwarding to older hosts that ignore unknown flags.
        var error = resetAllPermanent ? ItemAppearanceRules.PermanentTargetError(matchHandles, useSelection, resetAllTemporary)
            : resetAllTemporary ? ItemAppearanceRules.TemporaryTargetError(matchHandles, useSelection) : null;
        if (error != null)
            throw new InvalidOperationException(ErrorCodes.SchemaViolation + ": " + error);

        return _hostBridgeClient.ResetAppearanceAsync(new ResetAppearanceRequest
        {
            MatchHandles = matchHandles, UseSelection = useSelection, Apply = apply, ResetAllTemporary = resetAllTemporary,
            ResetAllPermanent = resetAllPermanent,
        }, cancellationToken, CreateTarget(instanceId, navisworksVersion));
    }
}
