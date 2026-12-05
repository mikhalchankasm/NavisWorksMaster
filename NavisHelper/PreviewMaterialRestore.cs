using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using NavisHelper.Core;
using Color = Autodesk.Navisworks.Api.Color;

namespace NavisHelper
{
    /// <summary>
    /// Restores what a panel preview overrode (<see cref="PreviewMaterialRestorePlan"/>). Items without geometry keep
    /// the per-attribute override restore, because resetting a group node may also reset its descendants.
    /// </summary>
    internal static class PreviewMaterialRestore
    {
        private sealed class State
        {
            public ModelItem Item;
            public Color Color;
            public double Transparency;
            public bool ColorChanged, TransparencyChanged, ColorOverride, TransparencyOverride;
        }

        // Each write is attempted on its own, as the per-item restore did, so one failure skips nothing else.
        private sealed class Failures
        {
            public int Count;
            public Exception First;

            public void Run(Action action)
            {
                try { action(); }
                catch (Exception ex) { Count++; if (First == null) First = ex; }
            }
        }

        internal static void Restore(Document doc, ModelItemCollection colorItems, Dictionary<ModelItem, Color> colorTargets,
            ModelItemCollection transparencyItems, Dictionary<ModelItem, double> transparencyTargets, string logContext)
        {
            if (doc == null)
                return;
            var colorSet = new HashSet<ModelItem>((colorItems ?? new ModelItemCollection()).Where(item => item != null));
            var transparencySet = new HashSet<ModelItem>((transparencyItems ?? new ModelItemCollection()).Where(item => item != null));
            var items = colorSet.Concat(transparencySet.Where(item => !colorSet.Contains(item))).ToList();
            var geometryItems = new List<ModelItem>();
            var states = new List<State>();
            var failures = new Failures();
            // Group nodes first: their overrides reach descendants, whose current values are read afterwards.
            foreach (var item in items)
                failures.Run(() =>
                {
                    if (item.HasGeometry)
                        geometryItems.Add(item);
                    else
                        RestoreWithoutGeometry(doc, item, colorSet.Contains(item), colorTargets, transparencySet.Contains(item), transparencyTargets, failures);
                });
            foreach (var item in geometryItems)
                failures.Run(() => states.Add(Capture(item, colorSet.Contains(item), colorTargets, transparencySet.Contains(item), transparencyTargets)));
            if (states.Count > 0)
                ResetAndApply(doc, states, failures);
            if (failures.Count > 0)
                Logger.Warn($"Failed to restore {failures.Count} preview materials; first failure: {failures.First.Message}", logContext);
        }

        private static State Capture(ModelItem item, bool colorChanged, Dictionary<ModelItem, Color> colorTargets,
            bool transparencyChanged, Dictionary<ModelItem, double> transparencyTargets)
        {
            var geometry = item.Geometry;
            var originalColor = geometry.OriginalColor;
            var originalTransparency = geometry.OriginalTransparency;
            Color captured = null;
            var hasColor = colorTargets != null && colorTargets.TryGetValue(item, out captured) && captured != null;
            double capturedTransparency = 0;
            var hasTransparency = transparencyTargets != null && transparencyTargets.TryGetValue(item, out capturedTransparency);
            var color = PreviewMaterialRestorePlan.Target(colorChanged, hasColor, captured, originalColor,
                colorChanged ? null : geometry.PermanentColor);
            var transparency = PreviewMaterialRestorePlan.Target(transparencyChanged, hasTransparency, capturedTransparency,
                originalTransparency, transparencyChanged ? 0 : geometry.PermanentTransparency);
            return new State
            {
                Item = item,
                Color = color,
                Transparency = transparency,
                ColorChanged = colorChanged,
                TransparencyChanged = transparencyChanged,
                ColorOverride = color != null && (originalColor == null ||
                    PreviewMaterialRestorePlan.ColorNeedsOverride(color.R, color.G, color.B, originalColor.R, originalColor.G, originalColor.B)),
                TransparencyOverride = PreviewMaterialRestorePlan.TransparencyNeedsOverride(transparency, originalTransparency),
            };
        }

        // The restore used before for every item: apply the captured value (transparency 0 when missing).
        private static void RestoreWithoutGeometry(Document doc, ModelItem item, bool colorChanged, Dictionary<ModelItem, Color> colorTargets,
            bool transparencyChanged, Dictionary<ModelItem, double> transparencyTargets, Failures failures)
        {
            Color color;
            if (colorChanged && colorTargets != null && colorTargets.TryGetValue(item, out color) && color != null)
                failures.Run(() => doc.Models.OverridePermanentColor(new ModelItemCollection { item }, color));
            double transparency = 0;
            transparencyTargets?.TryGetValue(item, out transparency);
            if (transparencyChanged)
                failures.Run(() => doc.Models.OverridePermanentTransparency(new ModelItemCollection { item }, transparency));
        }

        private static void ResetAndApply(Document doc, List<State> states, Failures failures)
        {
            var reset = new ModelItemCollection();
            reset.AddRange(states.Select(state => state.Item));
            var before = failures.Count;
            failures.Run(() => doc.Models.ResetPermanentMaterials(reset));
            // When nothing was reset, write back explicitly only the attributes the preview changed.
            var resetFailed = failures.Count > before;
            foreach (var state in states)
            {
                if (resetFailed ? state.ColorChanged && state.Color != null : state.ColorOverride)
                    failures.Run(() => doc.Models.OverridePermanentColor(new ModelItemCollection { state.Item }, state.Color));
                if (resetFailed ? state.TransparencyChanged : state.TransparencyOverride)
                    failures.Run(() => doc.Models.OverridePermanentTransparency(new ModelItemCollection { state.Item }, state.Transparency));
            }
        }
    }
}
