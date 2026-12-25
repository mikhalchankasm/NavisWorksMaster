using System;
using System.Collections.Generic;
using System.Globalization;

namespace NavisHelper.Agent.Contracts
{
    public sealed class ViewBackgroundSettings
    {
        public string Mode { get; set; }
        public string[] Colors { get; set; }
    }

    public sealed class ViewDisplaySettingsRequest
    {
        public GridDisplaySettings Grids { get; set; }
        public PrimitiveVisibility Primitives { get; set; }
        public ViewBackgroundSettings Background { get; set; }
        public string Lighting { get; set; }
        public string RenderStyle { get; set; }
        public bool? Apply { get; set; }
        public string Navigation { get; set; }
        public string MarkupTool { get; set; }
    }

    public sealed class ViewDisplaySettingsState
    {
        public GridDisplayState Grids { get; set; }
        public PrimitiveVisibility Primitives { get; set; }
        public string Lighting { get; set; }
        public string RenderStyle { get; set; }
        public bool SupportsHorizon { get; set; }
        public bool BackgroundReadbackAvailable { get; set; }
        public bool DocumentModified { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
        public string Navigation { get; set; }
        public string NavigationTool { get; set; }
        public string MarkupTool { get; set; }
    }

    public sealed class ViewDisplaySettingsResponse
    {
        public bool Apply { get; set; }
        public bool Applied { get; set; }
        public ViewDisplaySettingsRequest Requested { get; set; }
        public ViewDisplaySettingsState Before { get; set; }
        public ViewDisplaySettingsState After { get; set; }
        public bool BackgroundSetterCompleted { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
        public bool NavigationVerified { get; set; }
        public bool MarkupToolVerified { get; set; }
    }

    public sealed class PrimitiveVisibility
    {
        public bool? Triangles { get; set; }
        public bool? Lines { get; set; }
        public bool? Points { get; set; }
        public bool? SnapPoints { get; set; }
        public bool? Text { get; set; }

        public PrimitiveVisibility Copy() => (PrimitiveVisibility)MemberwiseClone();

        private bool?[] Flags() => new[] { Triangles, Lines, Points, SnapPoints, Text };
        public bool HasTarget() => Array.Exists(Flags(), value => value.HasValue);

        public static PrimitiveVisibility Read(Func<int, bool?> read) => new PrimitiveVisibility
        {
            Triangles = read(0), Lines = read(1), Points = read(2), SnapPoints = read(3), Text = read(4)
        };

        public void Execute(bool apply, Func<int, bool?> read, Action<int> toggle, Func<bool> stop)
        {
            var desired = Flags();
            for (int i = 0; i < desired.Length; i++)
            {
                if (stop()) throw new OperationCanceledException();
                if (desired[i].HasValue && !read(i).HasValue)
                    throw new InvalidOperationException("Requested primitive control is unavailable.");
            }
            if (!apply) return;
            for (int i = 0; i < desired.Length; i++)
            {
                if (!desired[i].HasValue) continue;
                if (stop()) throw new OperationCanceledException();
                var current = read(i);
                if (!current.HasValue) throw new InvalidOperationException("Primitive control became unavailable.");
                if (current == desired[i]) continue;
                if (stop()) throw new OperationCanceledException();
                toggle(i);
                if (read(i) != desired[i])
                    throw new InvalidOperationException("Native primitive control did not confirm the requested state.");
            }
        }

        public bool Matches(PrimitiveVisibility actual)
        {
            var desired = Flags();
            var observed = actual.Flags();
            for (int i = 0; i < desired.Length; i++)
                if (desired[i].HasValue && desired[i] != observed[i]) return false;
            return true;
        }
    }

    public static class ViewDisplaySettingsValidation
    {
        public static ViewDisplaySettingsRequest Validate(ViewDisplaySettingsRequest request, bool supportsHorizon)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            var result = new ViewDisplaySettingsRequest
            {
                Apply = request.Apply == true,
                Lighting = Normalize(request.Lighting, "lighting", "none", "scene_lights", "headlight", "full_lights"),
                RenderStyle = Normalize(request.RenderStyle, "renderStyle", "full_render", "preview", "shaded", "wireframe", "hidden_line"),
                Navigation = NavigationModes.Normalize(request.Navigation),
                MarkupTool = MarkupToolModes.Normalize(request.MarkupTool),
            };
            if (result.MarkupTool != null)
            {
                if (request.Navigation != null || request.Grids != null || request.Primitives != null ||
                    request.Background != null || request.Lighting != null || request.RenderStyle != null)
                    throw new ArgumentException("Set markupTool in a separate request.");
                return result;
            }
            if (request.Grids != null)
            {
                if (request.Navigation != null || request.Primitives != null || request.Background != null || request.Lighting != null || request.RenderStyle != null)
                    throw new ArgumentException("Set grids in a separate request.");
                result.Grids = new GridDisplaySettings
                { SystemId = request.Grids.SystemId, Mode = request.Grids.Mode, LockedLevelId = request.Grids.LockedLevelId };
                return result;
            }
            if (result.Navigation != null)
            {
                if (request.Primitives != null || request.Background != null || request.Lighting != null || request.RenderStyle != null)
                    throw new ArgumentException("Set navigation in a separate request.");
                return result;
            }
            if (request.Primitives != null)
            {
                if (request.Background != null || request.Lighting != null || request.RenderStyle != null)
                    throw new ArgumentException("Set primitives in a separate request.");
                if (!request.Primitives.HasTarget())
                    throw new ArgumentException("Specify at least one primitive visibility flag.");
                result.Primitives = request.Primitives.Copy();
                return result;
            }
            if (request.Background != null)
            {
                var mode = Normalize(request.Background.Mode, "background.mode", "plain", "graduated", "horizon");
                if (mode == null)
                    throw new ArgumentException("background.mode is required.");
                if (mode == "horizon" && !supportsHorizon)
                    throw new ArgumentException("Horizon background requires a perspective 3D view.");
                int count = mode == "plain" ? 1 : mode == "graduated" ? 2 : 4;
                if (request.Background.Colors == null || request.Background.Colors.Length != count)
                    throw new ArgumentException("background.colors must contain exactly " + count + " #RRGGBB colors for " + mode + ".");
                var colors = new string[count];
                for (int i = 0; i < count; i++)
                {
                    var color = request.Background.Colors[i];
                    uint rgb;
                    if (color == null || color.Length != 7 || color[0] != '#' ||
                        !uint.TryParse(color.Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out rgb))
                        throw new ArgumentException("Each background color must be exactly #RRGGBB (no alpha).");
                    colors[i] = color.ToUpperInvariant();
                }
                result.Background = new ViewBackgroundSettings { Mode = mode, Colors = colors };
            }
            if (result.Background == null && result.Lighting == null && result.RenderStyle == null)
                throw new ArgumentException("Supply at least one of background, lighting, renderStyle, primitives, grids, navigation or markupTool.");
            return result;
        }

        private static string Normalize(string value, string field, params string[] allowed)
        {
            if (value == null)
                return null;
            var normalized = value.Trim().ToLowerInvariant();
            if (Array.IndexOf(allowed, normalized) < 0)
                throw new ArgumentException(field + " must be one of: " + string.Join(", ", allowed) + ".");
            return normalized;
        }
    }

    public sealed class GridDisplayState
    {
        public List<GridSystemState> Systems { get; set; } = new List<GridSystemState>();
        public bool Available => Systems.Count > 0;
        public string ActiveSystemId { get; set; }
        public string Mode { get; set; }
        public string LockedLevelId { get; set; }
        public string ElevationUnits { get; set; }
    }

    public sealed class GridSystemState
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public string LockedLevelId { get; set; }
        public List<GridLevelState> Levels { get; set; } = new List<GridLevelState>();
    }

    public sealed class GridLevelState
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public double Elevation { get; set; }
    }

    public sealed class GridDisplaySettings
    {
        public string SystemId { get; set; }
        public string Mode { get; set; }
        public string LockedLevelId { get; set; }

        // Resolve the entire plan before invoking any SDK setter, including on preview.
        public GridDisplaySettings Execute(bool apply, GridDisplayState state, Action<GridDisplaySettings> write)
        {
            if (state == null || !state.Available) throw new ArgumentException("The document has no grid systems.");
            if (SystemId == null && Mode == null && LockedLevelId == null)
                throw new ArgumentException("Specify a grid system, display mode or locked level.");
            var system = state.Systems.Find(item => item.Id == (SystemId ?? state.ActiveSystemId));
            if (system == null) throw new ArgumentException("Unknown grid system ID; read the current grids first.");
            var mode = Mode == null ? state.Mode : Mode.Trim();
            var modes = new[] { "AboveAndBelow", "Above", "Below", "All", "Locked" };
            int index = Array.FindIndex(modes, value => string.Equals(value, mode, StringComparison.OrdinalIgnoreCase));
            if (index < 0) throw new ArgumentException("Grid mode must be AboveAndBelow, Above, Below, All or Locked.");
            var level = LockedLevelId ?? system.LockedLevelId;
            if (level != null && !system.Levels.Exists(item => item.Id == level))
                throw new ArgumentException("Locked level does not belong to the chosen grid system.");
            if (modes[index] == "Locked" && level == null)
                throw new ArgumentException("Locked mode requires a level in the chosen grid system.");
            var plan = new GridDisplaySettings { SystemId = system.Id, Mode = modes[index], LockedLevelId = level };
            if (apply) write(plan);
            return plan;
        }
    }

    public static class MarkupToolModes
    {
        public static string Normalize(string mode)
        {
            if (mode == null) return null;
            var normalized = mode.Trim().ToLowerInvariant();
            NativeTool(normalized);
            return normalized;
        }

        public static string NativeTool(string mode)
        {
            string tool;
            if (mode == null || !Tools.TryGetValue(mode, out tool))
                throw new ArgumentException("Unknown markup tool. Use: " + string.Join(", ", Tools.Keys) + ".");
            return tool;
        }

        public static string FromTool(string tool)
        {
            foreach (var pair in Tools)
                if (pair.Value == tool) return pair.Key;
            return null;
        }

        public static void Execute(string mode, bool apply, Func<string> read, Action<string> write, Func<bool> stop, string initialTool = null)
        {
            var tool = NativeTool(mode);
            if (stop()) throw new OperationCanceledException();
            if (!apply) return;
            if ((initialTool ?? read()) != tool)
            {
                if (stop()) throw new OperationCanceledException();
                write(tool);
            }
            var observed = read();
            if (stop()) throw new InvalidOperationException("Markup tool verification interrupted.");
            if (observed != tool)
                throw new InvalidOperationException("Native markup tool readback differs from the requested mode.");
        }

        private static readonly Dictionary<string, string> Tools = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "text", "RedlineText" }, { "cloud", "RedlineCloud" }, { "ellipse", "RedlineEllipse" },
            { "freehand", "RedlineFreehand" }, { "line", "RedlineLine" }, { "polyline", "RedlineLineString" },
            { "arrow", "RedlineArrow" }, { "erase", "RedlineErase" }, { "tag", "RedlineTag" }
        };
    }

    public static class NavigationModes
    {
        public static string Normalize(string mode)
        {
            if (mode == null) return null;
            var normalized = mode.Trim().ToLowerInvariant();
            NativeTool(normalized);
            return normalized;
        }

        public static string NativeTool(string mode)
        {
            string tool;
            if (mode == null || !Tools.TryGetValue(mode, out tool))
                throw new ArgumentException("Unknown navigation mode. Use: " + string.Join(", ", Tools.Keys) + ".");
            return tool;
        }

        public static string FromTool(string tool)
        {
            foreach (var pair in Tools)
                if (pair.Value == tool) return pair.Key;
            return null;
        }

        public static void Execute(string mode, bool apply, Func<string> read, Action<string> write, Func<bool> stop, string initialTool = null)
        {
            var tool = NativeTool(mode);
            if (stop()) throw new OperationCanceledException();
            if (!apply) return;
            if ((initialTool ?? read()) != tool)
            {
                if (stop()) throw new OperationCanceledException();
                write(tool);
            }
            var observed = read();
            if (stop()) throw new InvalidOperationException("Navigation verification interrupted.");
            if (observed != tool)
                throw new InvalidOperationException("Native navigation tool readback differs from the requested mode.");
        }

        private static readonly Dictionary<string, string> Tools = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "pan", "CommonPan" }, { "zoom", "CommonZoom" }, { "zoom_window", "CommonZoomWindow" },
            { "orbit", "CommonOrbit" }, { "free_orbit", "CommonFreeOrbit" }, { "constrained_orbit", "CommonConstrainedOrbit" },
            { "look_around", "CommonLookAround" }, { "look_at", "CommonLookAt" }, { "walk", "CommonWalk" }, { "fly", "NavigateFly" }
        };
    }
}
