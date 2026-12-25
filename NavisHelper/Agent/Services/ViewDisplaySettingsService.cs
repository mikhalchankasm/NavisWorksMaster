using System;
using System.Globalization;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.Agent.Services
{
    internal static class PrimitiveVisibilityService
    {
        private static readonly string[] Commands =
        {
            "RoamerGUI_OM_PRIMITIVE_TRIANGLES", "RoamerGUI_OM_PRIMITIVE_LINES", "RoamerGUI_OM_PRIMITIVE_POINTS",
            "RoamerGUI_OM_PRIMITIVE_SNAP_POINTS", "RoamerGUI_OM_PRIMITIVE_TEXT"
        };

        public static bool? Read(int index)
        {
            try
            {
                var item = Autodesk.Windows.ComponentManager.Ribbon?.FindItem(Commands[index], true) as Autodesk.Windows.RibbonCommandItem;
                if (item == null || item.Id != Commands[index] || !item.IsEnabled) return null;
                return item.IsChecked;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static void Toggle(int index)
        {
            Autodesk.Navisworks.Api.Interop.LcRmFrameworkInterface.ExecuteCommand(Commands[index],
                Autodesk.Navisworks.Api.Interop.LcUCIPExecutionContext.eTOOLBAR);
        }
    }

    internal sealed class ViewDisplaySettingsService
    {
        private const string BackgroundWarning = "The public SDK does not expose full background mode/color readback. " +
            "Background setter completion is not visual verification; inspect the view. No previous background is inferred or cached.";

        public ViewDisplaySettingsState Read(Document document) => Read(document, null);

        private static ViewDisplaySettingsState Read(Document document, GridDisplayState verifiedGrids)
        {
            EnsureView(document);
            using (var view = document.CurrentViewpoint.CreateCopy())
            {
                var state = new ViewDisplaySettingsState
                {
                    Primitives = PrimitiveVisibility.Read(PrimitiveVisibilityService.Read),
                    Lighting = LightingName(view.Lighting),
                    RenderStyle = RenderName(view.RenderStyle),
                    SupportsHorizon = document.ActiveSheetType == SheetType.Sheet3D && view.Projection == ViewpointProjection.Perspective,
                    BackgroundReadbackAvailable = false,
                    DocumentModified = document.IsModified,
                };
                state.NavigationTool = document.Tool.Value.ToString();
                state.Navigation = NavigationModes.FromTool(state.NavigationTool);
                state.MarkupTool = MarkupToolModes.FromTool(state.NavigationTool);
                state.Warnings.Add(BackgroundWarning);
                try
                {
                    state.Grids = verifiedGrids ?? GridDisplaySettingsService.Read(document);
                    if (!state.Grids.Available) state.Warnings.Add("The document has no grid systems.");
                }
                catch (Exception exception) when (!(exception is OperationCanceledException))
                {
                    state.Warnings.Add("Grid state unavailable: " + exception.Message);
                }
                return state;
            }
        }

        public ViewDisplaySettingsResponse Set(Document document, ViewDisplaySettingsRequest request)
        {
            var before = Read(document);
            ViewDisplaySettingsRequest plan;
            try { plan = ViewDisplaySettingsValidation.Validate(request, before.SupportsHorizon); }
            catch (ArgumentException exception) { throw new AgentCommandException(ErrorCodes.SchemaViolation, exception.Message); }
            var response = new ViewDisplaySettingsResponse { Apply = plan.Apply == true, Requested = plan, Before = before };
            response.Warnings.Add(BackgroundWarning);
            if (plan.Grids != null)
            {
                GridDisplayState verified = null;
                if (before.Grids == null) throw new AgentCommandException(ErrorCodes.CommandFailed, "Grid state is unavailable.");
                try
                {
                    plan.Grids = plan.Grids.Execute(response.Apply, before.Grids, resolved =>
                    {
                        try { verified = GridDisplaySettingsService.Apply(document, resolved); }
                        catch (Exception exception) when (!(exception is OperationCanceledException))
                        {
                            throw new AgentCommandException(ErrorCodes.CommandFailed, exception.Message +
                                " Grid changes may be partial; read the current grids before retrying.");
                        }
                    });
                }
                catch (ArgumentException exception) { throw new AgentCommandException(ErrorCodes.SchemaViolation, exception.Message); }
                if (response.Apply)
                {
                    response.Applied = true;
                    try
                    {
                        document.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All);
                        response.After = Read(document, verified);
                    }
                    catch (Exception exception)
                    {
                        response.Warnings.Add("Grid settings applied; post-apply redraw/readback failed: " + exception.Message);
                    }
                }
                return response;
            }
            if (plan.Navigation != null || plan.MarkupTool != null)
            {
                var markup = plan.MarkupTool != null;
                Action<string, bool, Func<string>, Action<string>, Func<bool>, string> execute = NavigationModes.Execute;
                if (markup) execute = MarkupToolModes.Execute;
                var writeAttempted = false;
                try
                {
                    execute(markup ? plan.MarkupTool : plan.Navigation, response.Apply, () =>
                    {
                        response.After = Read(document);
                        return response.After.NavigationTool;
                    }, tool =>
                    {
                        writeAttempted = true;
                        document.Tool.Value = (Tool)Enum.Parse(typeof(Tool), tool);
                    }, () => HostRequestDeadline.Current?.ShouldStop == true, before.NavigationTool);
                    if (response.Apply)
                    {
                        if (markup) response.MarkupToolVerified = true;
                        else response.NavigationVerified = true;
                        response.Applied = true;
                    }
                }
                catch (Exception ex) when (writeAttempted || !(ex is OperationCanceledException))
                {
                    throw new AgentCommandException(ErrorCodes.CommandFailed,
                        ex.Message + (markup ? " Read the current markup tool before retrying." : " Read the current navigation tool before retrying."));
                }
                return response;
            }
            if (plan.Primitives != null)
            {
                try
                {
                    plan.Primitives.Execute(response.Apply, PrimitiveVisibilityService.Read, PrimitiveVisibilityService.Toggle,
                        () => HostRequestDeadline.Current?.ShouldStop == true);
                    if (response.Apply)
                    {
                        response.After = Read(document);
                        response.Applied = plan.Primitives.Matches(response.After.Primitives);
                        if (!response.Applied) response.Warnings.Add("Final primitive control readback differs from the request.");
                    }
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    throw new AgentCommandException(ErrorCodes.CommandFailed, ex.Message +
                        (response.Apply ? " Changes may be partial. Read the current view before retrying." : " No changes applied."));
                }
                return response;
            }
            if (!response.Apply)
                return response;

            using (var original = document.CurrentViewpoint.CreateCopy())
            using (var candidate = original.CreateCopy())
            {
                bool viewAttempted = false, backgroundAttempted = false;
                try
                {
                    if (plan.Lighting != null) candidate.Lighting = ParseLighting(plan.Lighting);
                    if (plan.RenderStyle != null) candidate.RenderStyle = ParseRender(plan.RenderStyle);
                    if (plan.Lighting != null || plan.RenderStyle != null)
                    {
                        viewAttempted = true;
                        document.CurrentViewpoint.CopyFrom(candidate);
                    }
                    var after = Read(document);
                    if ((plan.Lighting != null && after.Lighting != plan.Lighting) ||
                        (plan.RenderStyle != null && after.RenderStyle != plan.RenderStyle))
                        throw new InvalidOperationException("Navisworks did not retain the requested lighting/render style.");
                    // Apply background last: the public SDK cannot snapshot it for reliable rollback.
                    if (plan.Background != null)
                    {
                        var colors = Array.ConvertAll(plan.Background.Colors, ToColor);
                        backgroundAttempted = true;
                        if (plan.Background.Mode == "plain") document.SetPlainBackground(colors[0]);
                        else if (plan.Background.Mode == "graduated") document.SetGraduatedBackground(colors[0], colors[1]);
                        else document.SetHorizonBackground(colors[0], colors[1], colors[2], colors[3]);
                        response.BackgroundSetterCompleted = true;
                    }
                }
                catch (Exception exception)
                {
                    var recovery = "Lighting/render state was not changed.";
                    if (viewAttempted)
                    {
                        try
                        {
                            document.CurrentViewpoint.CopyFrom(original);
                            document.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All);
                            recovery = "Original viewpoint restored.";
                        }
                        catch (Exception restore) { recovery = "Viewpoint restoration failed: " + restore.Message; }
                    }
                    throw new AgentCommandException(ErrorCodes.CommandFailed,
                        "Display settings apply failed. " + recovery +
                        (backgroundAttempted ? " Background state is unknown and was not restored; inspect the view before retrying." : " Background was not touched.") +
                        " Cause: " + exception.Message);
                }
                // Mutation completed. A redraw/readback failure must not undo only the
                // viewpoint after the non-restorable background setter succeeded.
                response.Applied = true;
                try
                {
                    document.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All);
                    response.After = Read(document);
                }
                catch (Exception exception)
                {
                    response.Warnings.Add("Settings applied; post-apply redraw/readback failed: " + exception.Message);
                }
                return response;
            }
        }

        private static void EnsureView(Document document)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            if (document.ActiveView == null || document.CurrentViewpoint == null)
                throw new AgentCommandException(ErrorCodes.NoActiveView, "There is no active view.");
        }

        private static Color ToColor(string hex)
        {
            int rgb = int.Parse(hex.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return new Color(((rgb >> 16) & 255) / 255.0, ((rgb >> 8) & 255) / 255.0, (rgb & 255) / 255.0);
        }

        private static string LightingName(ViewpointLighting value)
        {
            switch (value)
            {
                case ViewpointLighting.None: return "none";
                case ViewpointLighting.SceneLights: return "scene_lights";
                case ViewpointLighting.Headlight: return "headlight";
                case ViewpointLighting.FullLights: return "full_lights";
                default: return "unknown";
            }
        }

        private static string RenderName(ViewpointRenderStyle value)
        {
            switch (value)
            {
                case ViewpointRenderStyle.FullRender: return "full_render";
                case ViewpointRenderStyle.Preview: return "preview";
                case ViewpointRenderStyle.Shaded: return "shaded";
                case ViewpointRenderStyle.Wireframe: return "wireframe";
                case ViewpointRenderStyle.HiddenLine: return "hidden_line";
                default: return "unknown";
            }
        }

        private static ViewpointLighting ParseLighting(string value)
        {
            switch (value)
            {
                case "none": return ViewpointLighting.None;
                case "scene_lights": return ViewpointLighting.SceneLights;
                case "headlight": return ViewpointLighting.Headlight;
                case "full_lights": return ViewpointLighting.FullLights;
                default: throw new ArgumentException("Unknown lighting.");
            }
        }

        private static ViewpointRenderStyle ParseRender(string value)
        {
            switch (value)
            {
                case "full_render": return ViewpointRenderStyle.FullRender;
                case "preview": return ViewpointRenderStyle.Preview;
                case "shaded": return ViewpointRenderStyle.Shaded;
                case "wireframe": return ViewpointRenderStyle.Wireframe;
                case "hidden_line": return ViewpointRenderStyle.HiddenLine;
                default: throw new ArgumentException("Unknown render style.");
            }
        }
    }
}
