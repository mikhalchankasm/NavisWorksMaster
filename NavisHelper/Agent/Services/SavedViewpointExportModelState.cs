using System;
using System.Collections.Generic;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    /// <summary>
    /// Captures and restores document visibility and material overrides around Saved Viewpoint
    /// activation during export, disposing walk-owned native wrappers per TECH-W13 rules.
    /// </summary>
    internal sealed class SavedViewpointExportModelState : IDisposable
    {
        private readonly SavedViewpointExportModelStateGate _gate = new SavedViewpointExportModelStateGate();

        public bool PlannedCaptureVisibility
        {
            get { return _gate.PlannedCaptureVisibility; }
            set { _gate.PlannedCaptureVisibility = value; }
        }

        public bool PlannedCaptureAppearance
        {
            get { return _gate.PlannedCaptureAppearance; }
            set { _gate.PlannedCaptureAppearance = value; }
        }

        public bool VisibilityTouched { get { return _gate.VisibilityTouched; } }
        public bool AppearanceTouched { get { return _gate.AppearanceTouched; } }
        public List<ModelItem> HiddenItems = new List<ModelItem>();
        public List<ModelItem> RequiredItems = new List<ModelItem>();
        public List<Tuple<ModelItem, Color>> PermanentColors = new List<Tuple<ModelItem, Color>>();
        public List<Tuple<ModelItem, double>> PermanentTransparencies = new List<Tuple<ModelItem, double>>();
        public List<Tuple<ModelItem, Color>> TemporaryColors = new List<Tuple<ModelItem, Color>>();
        public List<Tuple<ModelItem, double>> TemporaryTransparencies = new List<Tuple<ModelItem, double>>();
        public List<ModelItem> OwnedWalkItems = new List<ModelItem>();
        public List<Color> OwnedColors = new List<Color>();

        private struct ModelWalkEntry
        {
            public readonly ModelItem Item;
            public readonly bool OwnedByWalk;
            public ModelWalkEntry(ModelItem item, bool ownedByWalk) { Item = item; OwnedByWalk = ownedByWalk; }
        }

        private delegate bool ModelItemWalkVisitor(ModelItem item, bool ownedByWalk, out bool keepItem);

        public void Dispose()
        {
            DisposeAll(OwnedColors);
            DisposeAll(OwnedWalkItems);
            HiddenItems.Clear();
            RequiredItems.Clear();
            PermanentColors.Clear();
            PermanentTransparencies.Clear();
            TemporaryColors.Clear();
            TemporaryTransparencies.Clear();
        }

        public bool PrepareForActivation(Document document, SavedViewpoint saved, Action<string> throwIfCancelled)
        {
            if (document == null || saved == null || document.Models == null)
                return true;
            if (!saved.ContainsVisibilityOverrides && !saved.ContainsAppearanceOverrides)
                return true;

            return _gate.PrepareForActivation(
                saved.ContainsVisibilityOverrides,
                saved.ContainsAppearanceOverrides,
                (captureVisibility, captureAppearance) =>
                    Capture(document, captureVisibility, captureAppearance, throwIfCancelled));
        }

        public void Restore(Document document)
        {
            if (document == null || document.Models == null)
                return;

            if (_gate.ShouldRestoreVisibility)
            {
                RestoreFlagSet(
                    () => document.Models.ResetAllHidden(),
                    HiddenItems,
                    items => document.Models.SetHidden(items, true));
                RestoreFlagSet(
                    () => document.Models.ResetAllRequired(),
                    RequiredItems,
                    items => document.Models.SetRequired(items, true));
            }

            if (_gate.ShouldRestoreAppearance)
            {
                TrySafe(() => document.Models.ResetAllTemporaryMaterials());
                TrySafe(() => document.Models.ResetAllPermanentMaterials());
                TrySafe(() => ApplyGrouped(
                    PermanentColors,
                    ColorKey,
                    (items, color) => document.Models.OverridePermanentColor(items, color)));
                TrySafe(() => ApplyGrouped(
                    PermanentTransparencies,
                    SavedViewpointMaterialOverrideClassifier.NormalizeDoubleBits,
                    (items, transp) => document.Models.OverridePermanentTransparency(items, transp)));
                TrySafe(() => ApplyGrouped(
                    TemporaryColors,
                    ColorKey,
                    (items, color) => document.Models.OverrideTemporaryColor(items, color)));
                TrySafe(() => ApplyGrouped(
                    TemporaryTransparencies,
                    SavedViewpointMaterialOverrideClassifier.NormalizeDoubleBits,
                    (items, transp) => document.Models.OverrideTemporaryTransparency(items, transp)));
            }
        }

        public static void TryDispose(IDisposable disposable)
        {
            if (disposable == null)
                return;
            try { disposable.Dispose(); }
            catch (Exception ex) { Logger.Warn("SavedViewpointExportModelState: failed to dispose wrapper: " + ex.Message); }
        }

        private ExportCaptureOutcome Capture(
            Document document,
            bool captureVisibility,
            bool captureAppearance,
            Action<string> throwIfCancelled)
        {
            // CaptureRuntimeOverrides() omits permanent materials and required items, whereas activating a
            // SavedViewpoint with overrides resets hidden/required flags and permanent/temporary materials.
            // Walk once lazily, disposing every unkept walk-owned wrapper per TECH-W13 rules.
            var hiddenItems = captureVisibility ? new List<ModelItem>() : null;
            var requiredItems = captureVisibility ? new List<ModelItem>() : null;
            var permanentColors = captureAppearance ? new List<Tuple<ModelItem, Color>>() : null;
            var permanentTransparencies = captureAppearance ? new List<Tuple<ModelItem, double>>() : null;
            var temporaryColors = captureAppearance ? new List<Tuple<ModelItem, Color>>() : null;
            var temporaryTransparencies = captureAppearance ? new List<Tuple<ModelItem, double>>() : null;
            var ownedWalkItems = new List<ModelItem>();
            var ownedColors = new List<Color>();
            var appearanceFailed = false;
            var completed = false;

            try
            {
                WalkModelItems(
                    document,
                    "capturing model override state",
                    throwIfCancelled,
                    (ModelItem item, bool ownedByWalk, out bool keepItem) =>
                    {
                        keepItem = false;
                        var kept = false;
                        if (captureVisibility)
                        {
                            if (item.IsHidden)
                            {
                                hiddenItems.Add(item);
                                kept = true;
                            }
                            if (item.IsRequired)
                            {
                                requiredItems.Add(item);
                                kept = true;
                            }
                        }

                        if (captureAppearance && !appearanceFailed)
                        {
                            bool keptForMaterial;
                            if (!CaptureGeometryMaterialState(
                                item,
                                permanentColors,
                                permanentTransparencies,
                                temporaryColors,
                                temporaryTransparencies,
                                ownedColors,
                                out keptForMaterial))
                            {
                                appearanceFailed = true;
                                if (!captureVisibility)
                                    return false;
                            }
                            else if (keptForMaterial)
                            {
                                kept = true;
                            }
                        }

                        if (kept)
                        {
                            if (ownedByWalk)
                                ownedWalkItems.Add(item);
                            keepItem = true;
                        }

                        return true;
                    });
                completed = true;
            }
            catch (AgentCommandException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Logger.Warn("SavedViewpointExportModelState: failed to capture model override state: " + ex.Message);
                return new ExportCaptureOutcome(false, false);
            }
            finally
            {
                if (!completed)
                {
                    DisposeAll(ownedColors);
                    DisposeAll(ownedWalkItems);
                }
            }

            var capturedVisibility = false;
            var capturedAppearance = false;
            if (captureVisibility)
            {
                HiddenItems = hiddenItems;
                RequiredItems = requiredItems;
                capturedVisibility = true;
            }

            if (captureAppearance && !appearanceFailed)
            {
                PermanentColors = permanentColors;
                PermanentTransparencies = permanentTransparencies;
                TemporaryColors = temporaryColors;
                TemporaryTransparencies = temporaryTransparencies;
                OwnedColors.AddRange(ownedColors);
                capturedAppearance = true;
            }
            else
            {
                DisposeAll(ownedColors);
            }

            if (capturedVisibility || capturedAppearance)
                OwnedWalkItems.AddRange(ownedWalkItems);
            else
                DisposeAll(ownedWalkItems);

            return new ExportCaptureOutcome(capturedVisibility, capturedAppearance);
        }

        private static void WalkModelItems(
            Document document,
            string stage,
            Action<string> throwIfCancelled,
            ModelItemWalkVisitor visitor)
        {
            if (document == null || document.Models == null)
                return;

            var visited = 0;
            var stack = new Stack<ModelWalkEntry>();
            var childrenBuffer = new List<ModelItem>();
            try
            {
                foreach (Model model in document.Models)
                {
                    if (model != null && model.RootItem != null)
                        stack.Push(new ModelWalkEntry(model.RootItem, ownedByWalk: false));
                }

                while (stack.Count > 0)
                {
                    visited++;
                    if ((visited & 4095) == 0 && throwIfCancelled != null)
                        throwIfCancelled(stage);

                    var entry = stack.Pop();
                    var item = entry.Item;
                    var keepItem = false;
                    var continueWalk = true;
                    try
                    {
                        continueWalk = visitor(item, entry.OwnedByWalk, out keepItem);
                        if (continueWalk)
                        {
                            childrenBuffer.Clear();
                            var children = item.Children;
                            if (children != null)
                            {
                                try
                                {
                                    foreach (ModelItem child in children)
                                    {
                                        if (child != null)
                                            childrenBuffer.Add(child);
                                    }
                                }
                                finally
                                {
                                    TryDispose(children as IDisposable);
                                }

                                for (var i = childrenBuffer.Count - 1; i >= 0; i--)
                                {
                                    stack.Push(new ModelWalkEntry(childrenBuffer[i], ownedByWalk: true));
                                    childrenBuffer[i] = null;
                                }
                                childrenBuffer.Clear();
                            }
                        }
                    }
                    finally
                    {
                        if (entry.OwnedByWalk && !keepItem)
                            TryDispose(item);
                    }

                    if (!continueWalk)
                        return;
                }
            }
            finally
            {
                DisposeAll(childrenBuffer);
                while (stack.Count > 0)
                {
                    var remaining = stack.Pop();
                    if (remaining.OwnedByWalk)
                        TryDispose(remaining.Item);
                }
            }
        }

        private static bool CaptureGeometryMaterialState(
            ModelItem item,
            List<Tuple<ModelItem, Color>> permanentColors,
            List<Tuple<ModelItem, double>> permanentTransparencies,
            List<Tuple<ModelItem, Color>> temporaryColors,
            List<Tuple<ModelItem, double>> temporaryTransparencies,
            List<Color> ownedColors,
            out bool keptItem)
        {
            keptItem = false;
            ModelGeometry geom = null;
            Color originalColor = null;
            Color permanentColor = null;
            Color activeColor = null;
            var classification = new MaterialOverrideClassification();
            var classified = false;
            try
            {
                if (!item.HasGeometry)
                    return true;

                geom = item.Geometry;
                if (geom == null)
                    return true;

                var originalTransp = geom.OriginalTransparency;
                var permanentTransp = geom.PermanentTransparency;
                var activeTransp = geom.ActiveTransparency;
                originalColor = geom.OriginalColor;
                permanentColor = geom.PermanentColor;
                activeColor = geom.ActiveColor;

                classification = SavedViewpointMaterialOverrideClassifier.Classify(
                    originalTransp,
                    permanentTransp,
                    activeTransp,
                    ToRgb(originalColor),
                    ToRgb(permanentColor),
                    ToRgb(activeColor),
                    ReferenceEquals(originalColor, permanentColor),
                    ReferenceEquals(originalColor, activeColor),
                    ReferenceEquals(permanentColor, activeColor));
                classified = true;

                if (classification.KeepPermanentTransparency)
                    permanentTransparencies.Add(Tuple.Create(item, permanentTransp));
                if (classification.KeepTemporaryTransparency)
                    temporaryTransparencies.Add(Tuple.Create(item, activeTransp));
                if (classification.KeepPermanentColor)
                {
                    permanentColors.Add(Tuple.Create(item, permanentColor));
                    ownedColors.Add(permanentColor);
                }
                if (classification.KeepTemporaryColor)
                {
                    temporaryColors.Add(Tuple.Create(item, activeColor));
                    ownedColors.Add(activeColor);
                }
                keptItem = classification.KeepItem;
                return true;
            }
            catch (Exception ex)
            {
                Logger.Warn("SavedViewpointExportModelState: failed to inspect item material state: " + ex.Message);
                return false;
            }
            finally
            {
                if (classified)
                {
                    if (classification.DisposeOriginalColor)
                        TryDispose(originalColor);
                    if (classification.DisposePermanentColor)
                        TryDispose(permanentColor);
                    if (classification.DisposeActiveColor)
                        TryDispose(activeColor);
                }
                else
                {
                    TryDispose(originalColor);
                    if (!ReferenceEquals(permanentColor, originalColor))
                        TryDispose(permanentColor);
                    if (!ReferenceEquals(activeColor, originalColor) && !ReferenceEquals(activeColor, permanentColor))
                        TryDispose(activeColor);
                }

                TryDispose(geom);
            }
        }

        private static ExportRgbColor? ToRgb(Color color)
        {
            return color == null ? (ExportRgbColor?)null : new ExportRgbColor(color.R, color.G, color.B);
        }

        private static Tuple<long, long, long> ColorKey(Color color) =>
            SavedViewpointMaterialOverrideClassifier.ColorKey(color.R, color.G, color.B);

        private static void ApplyGrouped<TKey, TValue>(
            List<Tuple<ModelItem, TValue>> entries,
            Func<TValue, TKey> keySelector,
            Action<ModelItemCollection, TValue> apply)
        {
            if (entries == null || entries.Count == 0)
                return;

            var buckets = new Dictionary<TKey, Tuple<TValue, ModelItemCollection>>();
            try
            {
                foreach (var entry in entries)
                {
                    if (entry.Item1 == null || object.ReferenceEquals(entry.Item2, null))
                        continue;
                    var key = keySelector(entry.Item2);
                    Tuple<TValue, ModelItemCollection> bucket;
                    if (!buckets.TryGetValue(key, out bucket))
                    {
                        bucket = Tuple.Create(entry.Item2, new ModelItemCollection());
                        buckets[key] = bucket;
                    }
                    bucket.Item2.Add(entry.Item1);
                }

                foreach (var bucket in buckets.Values)
                {
                    var items = bucket.Item2;
                    var value = bucket.Item1;
                    TrySafe(() => apply(items, value));
                }
            }
            finally
            {
                foreach (var bucket in buckets.Values)
                    TryDispose(bucket.Item2);
            }
        }

        private static void RestoreFlagSet(Action resetAll, List<ModelItem> items, Action<ModelItemCollection> apply)
        {
            TrySafe(resetAll);
            if (items.Count == 0)
                return;
            TrySafe(() =>
            {
                using (var collection = new ModelItemCollection())
                {
                    collection.AddRange(items);
                    apply(collection);
                }
            });
        }

        private static void DisposeAll<T>(List<T> items) where T : IDisposable
        {
            for (var i = 0; i < items.Count; i++)
                TryDispose(items[i]);
            items.Clear();
        }

        private static void TrySafe(Action action)
        {
            try { action(); }
            catch (Exception ex) { Logger.Warn("SavedViewpointExportModelState: " + ex.Message); }
        }
    }
}
