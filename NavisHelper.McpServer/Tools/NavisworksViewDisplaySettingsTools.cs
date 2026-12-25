using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class NavisworksViewDisplaySettingsTools : NavisworksToolBase
{
    public NavisworksViewDisplaySettingsTools(NavisworksToolContext context) : base(context) { }

    [McpServerTool]
    [ToolCapabilities(ToolEffects.None, RequiresHost = true, RequiresDocument = true)]
    [Description("Reads current Navisworks navigation/markup tool, lighting/render style and horizon support without changing the view. " +
        "Includes available primitive ribbon flags. " +
        "Also reads grid systems, levels, elevations, active system, display mode and locked level. " +
        "Full background mode/colors cannot be read through the public SDK; backgroundReadbackAvailable is false, never a cached guess.")]
    public Task<ViewDisplaySettingsState> GetViewDisplaySettings(
        [Description("Optional explicit Navisworks host instance_id.")] string instanceId = "",
        [Description("Optional Navisworks version, when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default) =>
        _hostBridgeClient.GetViewDisplaySettingsAsync(cancellationToken, CreateTarget(instanceId, navisworksVersion));

    [McpServerTool]
    [ToolCapabilities(ToolEffects.View | ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    [Description("Previews or applies scene background, lighting and render style together or independently. " +
        "Set primitive visibility, navigation or markupTool separately. Markup tool selection creates/deletes no markup or tags. " +
        "Set grid display separately using IDs from the getter; global application grid options are preserved. " +
        "Omitted settings are preserved. No camera, selection, geometry or file save changes. " +
        "Background setter completion is not readback; on native failure background may be partially changed and cannot be restored automatically. Inspect the view before retrying.")]
    public Task<ViewDisplaySettingsResponse> SetViewDisplaySettings(
        [Description("Optional background: mode plain with one #RRGGBB color; graduated with colors [top,bottom]; " +
            "horizon with [skyTop,skyBottom,groundTop,groundBottom]. Horizon requires perspective 3D. " +
            "Supply exactly the required number of colors; no alpha.")] ViewBackgroundSettings background = null,
        [Description("Optional lighting: none, scene_lights, headlight, full_lights.")] string lighting = null,
        [Description("Optional render style: full_render, preview, shaded, wireframe, hidden_line.")] string renderStyle = null,
        [Description("Only set primitives in this request. Optional booleans triangles, lines, points, snapPoints, text. Readback is ribbon state.")] PrimitiveVisibility primitives = null,
        [Description("Only set grids in this request: systemId, mode (AboveAndBelow, Above, Below, All, Locked), lockedLevelId. " +
            "Use fresh IDs from get_view_display_settings; Locked requires a level in the chosen system.")] GridDisplaySettings grids = null,
        [Description("False validates/previews only; true applies supplied settings. Default false.")] bool apply = false,
        [Description("Optional explicit Navisworks host instance_id.")] string instanceId = "",
        [Description("Optional Navisworks version, when exactly one host of that version is running.")] string navisworksVersion = "",
        [Description("Set separately: pan, zoom, zoom_window, orbit, free_orbit, constrained_orbit, look_around, look_at, walk, fly. " +
            "Selects a native tool without moving the camera. Apply is verified against Document.Tool.")] string navigation = null,
        [Description("Set separately: text, cloud, ellipse, freehand, line, polyline, arrow, erase, tag. " +
            "Only selects a native review tool; creates/deletes no markup or tags and does not renumber IDs. " +
            "Preview by default; apply is verified against Document.Tool.")] string markupTool = null,
        CancellationToken cancellationToken = default) =>
        _hostBridgeClient.SetViewDisplaySettingsAsync(new ViewDisplaySettingsRequest
        {
            Background = background, Lighting = lighting, RenderStyle = renderStyle, Primitives = primitives, Grids = grids,
            Navigation = navigation, MarkupTool = markupTool, Apply = apply
        },
            cancellationToken, CreateTarget(instanceId, navisworksVersion));
}
