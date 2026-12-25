using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class NavisworksViewpointCameraTools : NavisworksToolBase
{
    public NavisworksViewpointCameraTools(NavisworksToolContext context)
        : base(context)
    {
    }

    [McpServerTool]
    [ToolCapabilities(ToolEffects.View | ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    [Description("Previews and optionally sets the active Navisworks camera from exact document-coordinate values or a preset " +
        "without scanning the model or changing selection or visibility. capture_view/restore_view checkpoint camera and section clipping in this host only. " +
        "For exact supply exactly one of target or direction. " +
        "Optional orthographic zoomTo uses a bounded point cube or explicit bounding box. " +
        "Optional saveName stores the resulting current viewpoint through the existing Saved Viewpoints workflow. Check projectionMatches and orientationMatches after apply.")]
    public Task<ViewpointSetCameraResponse> ViewpointSetCamera(
        [Description("Required for exact camera position in current document units and document-global coordinates.")] Point3Info position = null,
        [Description("Required for exact camera up vector. It must be finite, non-zero, and non-parallel to the view direction.")] Point3Info up = null,
        [Description("Required for exact and projection: perspective, orthographic, or ortho. Omit for other operations.")] string projection = null,
        [Description("Exact look-at point in document coordinates. Supply exactly one of target or direction for exact.")] Point3Info target = null,
        [Description("Camera direction vector. Supply exactly one of direction or target for exact. Its magnitude becomes focal distance.")] Point3Info direction = null,
        [Description("Optional exact camera HeightField. For perspective this is the vertical field-of-view angle in radians (0 < value < pi). " +
            "For orthographic it is the vertical extent in document units. When supplied, it takes precedence over zoomTo framing.")] double? heightField = null,
        [Description("Optional orthographic framing target. For exact supply exactly one of point plus positive pointHalfSize, or boundingBox with strict min/max. " +
            "The point or box center must equal target. All values use document units. Perspective calls must use heightField instead. " +
            "For top use boundingBox only (fit_selection center minus/plus halfExtents), or omit for current focus.")] ViewpointCameraZoomTo zoomTo = null,
        [Description("Optional Saved Viewpoint name. Existing-name conflicts follow create_viewpoint semantics and reject apply before the camera changes.")] string saveName = "",
        [Description("Optional Saved Viewpoints folder path. Missing folders are created only with apply=true. Requires saveName.")] string saveFolderPath = "",
        [Description("True captures current runtime appearance and visibility overrides into the saved viewpoint when saveName is set. Default is false.")] bool saveAppearanceOverrides = false,
        [Description("True temporarily highlights the current selection with highlightColor inside the saved viewpoint (when saveName is set) " +
            "and restores the live model afterward. Default is false.")] bool highlightSelection = false,
        [Description("Optional RGB highlight color [r, g, b] in 0..1 used when highlightSelection=true. Default is [1, 0, 0] (red).")] List<double> highlightColor = null,
        [Description("False validates and previews the exact camera plan or preset operation; true applies it. Default is false.")] bool apply = false,
        [Description("Optional explicit Navisworks host instance_id from list_navisworks_hosts.")] string instanceId = "",
        [Description("Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running.")] string navisworksVersion = "",
        [Description("exact (default), projection, top, align_x, align_y, align_z, straighten, capture_view, restore_view. " +
            "Presets reject exact camera fields. Checkpoints reject camera/save inputs. capture only on apply. Restore previews then consumes the token on apply. " +
            "Axis alignment looks along the negative axis; top is orthographic -Z with +Y up.")] string operation = "exact",
        [Description("Opaque token from capture_view apply; required for restore_view, in the same host, document/model content and active view. " +
            "A new capture replaces the one slot. Check cameraMatches and clippingMatches after restore.")] string checkpointId = null,
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.ViewpointSetCameraAsync(
            new ViewpointSetCameraRequest
            {
                Operation = operation,
                CheckpointId = checkpointId,
                Position = position,
                Target = target,
                Direction = direction,
                Up = up,
                Projection = projection,
                HeightField = heightField,
                ZoomTo = zoomTo,
                SaveName = saveName,
                SaveFolderPath = saveFolderPath,
                SaveAppearanceOverrides = saveAppearanceOverrides,
                HighlightSelection = highlightSelection,
                HighlightColor = highlightColor,
                Apply = apply,
            },
            cancellationToken,
            CreateTarget(instanceId, navisworksVersion));
    }
}
