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

        internal static void Restore(Document doc, ModelItemCollection colorItems, Dictionary<ModelItem, Color> colorTargets,
            ModelItemCollection transparencyItems, Dictionary<ModelItem, double> transparencyTargets, string logContext)
        {
            if (doc == null)
                return;
            var colorSet = new HashSet<ModelItem>((colorItems ?? new ModelItemCollection()).Where(item => item != null));
            var transparencySet = new HashSet<ModelItem>((transparencyItems ?? new ModelItemCollection()).Where(item => item != null));
            var states = new List<State>();
            var failures = 0;
            Exception first = null;
            foreach (var item in colorSet.Concat(transparencySet.Where(item => !colorSet.Contains(item))))
            {
                try
                {
                    if (item.HasGeometry)
                        states.Add(Capture(item, colorSet.Contains(item), colorTargets, transparencySet.Contains(item), transparencyTargets));
                    else
                        RestoreWithoutGeometry(doc, item, colorSet.Contains(item), colorTargets, transparencySet.Contains(item), transparencyTargets);
                }
                catch (Exception ex) { failures++; if (first == null) first = ex; }
            }
            if (states.Count > 0)
                failures += ResetAndApply(doc, states, ref first);
            if (failures > 0)
                Logger.Warn($"Failed to restore {failures} preview materials; first failure: {first.Message}", logContext);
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
            bool transparencyChanged, Dictionary<ModelItem, double> transparencyTargets)
        {
            Color color;
            if (colorChanged && colorTargets != null && colorTargets.TryGetValue(item, out color) && color != null)
                doc.Models.OverridePermanentColor(new ModelItemCollection { item }, color);
            double transparency;
            if (transparencyChanged)
                doc.Models.OverridePermanentTransparency(new ModelItemCollection { item },
                    transparencyTargets != null && transparencyTargets.TryGetValue(item, out transparency) ? transparency : 0);
        }

        private static int ResetAndApply(Document doc, List<State> states, ref Exception first)
        {
            var failures = 0;
            try { doc.Models.ResetPermanentMaterials(ToCollection(states)); }
            catch (Exception ex)
            {
                // Nothing was reset: write back explicitly only the attributes the preview changed.
                failures++; if (first == null) first = ex;
                foreach (var state in states)
                {
                    state.ColorOverride = state.ColorChanged && state.Color != null;
                    state.TransparencyOverride = state.TransparencyChanged;
                }
            }
            foreach (var group in states.Where(state => state.ColorOverride).GroupBy(state => new { state.Color.R, state.Color.G, state.Color.B }))
            {
                try { doc.Models.OverridePermanentColor(ToCollection(group), group.First().Color); }
                catch (Exception ex) { failures++; if (first == null) first = ex; }
            }
            foreach (var group in states.Where(state => state.TransparencyOverride).GroupBy(state => state.Transparency))
            {
                try { doc.Models.OverridePermanentTransparency(ToCollection(group), group.Key); }
                catch (Exception ex) { failures++; if (first == null) first = ex; }
            }
            return failures;
        }

        private static ModelItemCollection ToCollection(IEnumerable<State> states)
        {
            var collection = new ModelItemCollection();
            collection.AddRange(states.Select(state => state.Item));
            return collection;
        }
    }
}
