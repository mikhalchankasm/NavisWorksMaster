using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;

namespace NavisHelper.Core
{
    internal sealed class SurroundingsTransparencyPreview
    {
        private PanelDocumentIdentity _identity;
        private ModelItemCollection _affected;
        private List<MaterialOverride> _priorTransparency;
        private HashSet<MaterialOverride> _colorsToRestore;

        internal bool IsActive => _affected != null;

        internal bool Apply(Document document, ModelItemCollection selection, double transparency)
        {
            var inverse = new ModelItemCollection();
            try
            {
                // Use Navisworks' own complement on a copy to keep the user's selection in place.
                inverse.CopyFrom(selection);
                inverse.Invert(document);
                Reset();
                if (inverse.IsEmpty) return false;

                var roots = PanelDocumentIdentity.CaptureRootSet(document);
                if (roots == null || roots.Count == 0)
                    throw new InvalidOperationException("The active model roots could not be captured.");
                var priorTransparency = CaptureMaterials(document, inverse, material => material.Transparency.HasValue);
                _identity = PanelDocumentIdentity.FromRootSet(document, roots);
                _priorTransparency = priorTransparency;
                _affected = inverse;
                inverse = null;
                try
                {
                    document.Models.OverrideTemporaryTransparency(_affected, transparency);
                    RequestRedraw(document);
                    return true;
                }
                catch
                {
                    try { Reset(); }
                    catch (Exception ex) { Logger.Warn("Could not roll back surroundings transparency: " + ex.Message, "SurroundingsTransparency"); }
                    throw;
                }
            }
            finally
            {
                inverse?.Dispose();
            }
        }

        internal bool Matches(Document document, HashSet<ModelItem> roots) =>
            _identity != null && _identity.Matches(document, roots, requireExact: true);

        internal void Reset()
        {
            if (!IsActive) return;
            var document = _identity.Document;
            if (!PanelDocumentIdentity.TryResolveInactiveRoots(document, _identity, out var roots, out var stale))
            {
                if (!stale) throw new InvalidOperationException("The previous model roots could not be verified.");
                ClearState();
                return;
            }

            // Revalidate individual paths only when the document's roots changed.
            using (var liveItems = Matches(document, roots) ? null : new ModelItemCollection())
            {
                liveItems?.CopyFrom(_affected.Where(item => IsLoadedItem(item, roots)));
                var targets = liveItems ?? _affected;
                if (!targets.IsEmpty)
                {
                    // The SDK resets both channels. Preserve colors as they are at reset time,
                    // including colors added or changed since the preview began.
                    var colors = CaptureMaterials(document, targets, material => material.Color != null);
                    if (_colorsToRestore != null)
                    {
                        var present = new HashSet<ModelItem>(colors.Select(material => material.Item));
                        var pending = liveItems == null
                            ? (IEnumerable<MaterialOverride>)_colorsToRestore
                            : ForLoadedRoots(_colorsToRestore, roots);
                        colors.AddRange(pending.Where(material => !present.Contains(material.Item)));
                    }
                    var transparency = liveItems == null ? _priorTransparency : ForLoadedRoots(_priorTransparency, roots);
                    _colorsToRestore = new HashSet<MaterialOverride>(colors);
                    try
                    {
                        document.Models.ResetTemporaryMaterials(targets);
                        foreach (var batch in transparency.GroupBy(material => material.Transparency.Value))
                            document.Models.OverrideTemporaryTransparency(batch.Select(material => material.Item), batch.Key);
                    }
                    finally
                    {
                        RestoreColors(document, targets, colors);
                        _colorsToRestore = null;
                    }
                    RequestRedraw(document);
                }
            }
            ClearState();
        }

        private static bool IsLoadedItem(ModelItem item, HashSet<ModelItem> roots)
        {
            if (!PanelDocumentIdentity.TryIsItemInRootSet(item, roots, out var loaded))
                throw new InvalidOperationException("A previous model item could not be verified.");
            return loaded;
        }

        private static List<MaterialOverride> ForLoadedRoots(IEnumerable<MaterialOverride> materials, HashSet<ModelItem> roots) =>
            materials.Where(material => IsLoadedItem(material.Item, roots)).ToList();

        private void RestoreColors(Document document, ModelItemCollection targets, List<MaterialOverride> colors)
        {
            try
            {
                foreach (var batch in colors.GroupBy(material => (material.Color.R, material.Color.G, material.Color.B)))
                {
                    document.Models.OverrideTemporaryColor(batch.Select(material => material.Item), batch.First().Color);
                    foreach (var restored in batch) _colorsToRestore.Remove(restored);
                }
            }
            catch
            {
                // A native batch can throw after applying some colors. Remember only the
                // ones it actually left absent so a later deliberate clear stays cleared.
                try
                {
                    var present = new HashSet<ModelItem>(CaptureMaterials(document, targets, material => material.Color != null)
                        .Select(material => material.Item));
                    _colorsToRestore.RemoveWhere(material => present.Contains(material.Item));
                }
                catch (Exception ex) { Logger.Warn("Could not verify restored temporary colors: " + ex.Message, "SurroundingsTransparency"); }
                throw;
            }
        }

        private static List<MaterialOverride> CaptureMaterials(Document document, ModelItemCollection affected, Func<MaterialOverride, bool> hasChannel)
        {
            // This native snapshot enumerates existing runtime material overrides, without walking model geometry.
            using (var snapshot = document.SavedViewpoints.CaptureRuntimeOverrides())
            {
                if (snapshot?.ContainsAppearanceOverrides != true) return new List<MaterialOverride>();
                return snapshot.GetAppearanceOverrides().MaterialOverrides.Where(material =>
                    material?.Item != null && hasChannel(material) && (affected.IsSelected(material.Item) || affected.IsContained(material.Item))).ToList();
            }
        }

        private void ClearState()
        {
            _affected?.Dispose();
            _affected = null;
            _identity = null;
            _priorTransparency = null;
            _colorsToRestore = null;
        }

        private static void RequestRedraw(Document document)
        {
            document.ActiveView?.RequestDelayedRedraw(ViewRedrawRequests.All);
        }
    }
}
