using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using NavisHelper.Core;
using NavisHelper.Core.Localization;
using Application = Autodesk.Navisworks.Api.Application;

namespace NavisHelper
{
    /// <summary>
    /// Section box + прозрачность контекста для текущего выделения.
    /// Аналог ClashPreviewManager, но без привязки к коллизиям.
    /// </summary>
    public class SelectionPreviewManager
    {
        private ModelItemCollection _prevTransparentItems;
        private Dictionary<ModelItem, double> _origTransparency;
        private Document _selectionAnchorDocument;
        private ModelItemCollection _selectionAnchorItems;
        private BoundingBox3D _selectionAnchorBounds;
        private List<ModelItem> _selectionAnchorRoots;
        private PanelDocumentIdentity _transparencyDocumentIdentity;

        public double CommonOffsetMm { get; set; } = 1000;
        public double OffsetXMm { get; set; }
        public double OffsetYMm { get; set; }
        public double OffsetZMm { get; set; }
        public double ShiftXMm { get; set; }
        public double ShiftYMm { get; set; }
        public double ShiftZMm { get; set; }
        public double ContextTransparency { get; set; } = 0.7;
        public bool UseContextTransparency { get; set; } = false;
        public bool UseSectionBox { get; set; } = true;

        public string LastStatus { get; private set; } = "";
        public bool LastSuccess { get; private set; } = false;
        public BoundingBox3D LastExpandedBox { get; private set; }
        internal PreviewManagerUiOutcome LastUiOutcome { get; private set; } =
            PreviewManagerUiOutcome.None;

        /// <summary>
        /// Section box + прозрачность по текущему выделению.
        /// </summary>
        public void ShowSelection(bool useCurrentSelectionAsAnchor = true)
        {
            ShowSelectionCore(useCurrentSelectionAsAnchor, null);
        }

        internal void ShowTableSelection(ModelItemCollection items)
        {
            if (items == null || items.Count == 0)
                throw new ArgumentException("Table selection must contain at least one object.", nameof(items));
            ShowSelectionCore(true, items);
        }

        private void ShowSelectionCore(bool useCurrentSelectionAsAnchor, ModelItemCollection tableItems)
        {
            LastSuccess = false;
            var doc = Application.ActiveDocument;
            if (doc == null)
            {
                LastStatus = "Нет активного документа";
                LastUiOutcome = new PreviewManagerUiOutcome(
                    PreviewManagerUiOutcomeKind.SelectionNoActiveDocument);
                LastSuccess = false;
                return;
            }

            var currentSelection = tableItems ?? doc.CurrentSelection?.SelectedItems;
            var hasCurrentSelection = currentSelection != null && currentSelection.Count > 0;
            ModelItemCollection selection;
            BoundingBox3D bbox;
            var reusedAnchor = false;

            if (useCurrentSelectionAsAnchor && hasCurrentSelection)
            {
                selection = currentSelection;
                bbox = selection.BoundingBox();
                if (bbox == null)
                {
                    LastStatus = "Не удалось определить габариты";
                    LastUiOutcome = new PreviewManagerUiOutcome(
                        PreviewManagerUiOutcomeKind.SelectionBoundsUnavailable);
                    LastSuccess = false;
                    return;
                }

                _selectionAnchorDocument = doc;
                _selectionAnchorItems = new ModelItemCollection();
                _selectionAnchorItems.CopyFrom(selection);
                _selectionAnchorBounds = bbox;
                _selectionAnchorRoots = GetDistinctModelRoots(selection);
            }
            else if (IsSelectionAnchorValid(doc) &&
                     _selectionAnchorItems != null &&
                     _selectionAnchorItems.Count > 0 &&
                     _selectionAnchorBounds != null)
            {
                selection = _selectionAnchorItems;
                bbox = _selectionAnchorBounds;
                reusedAnchor = true;
            }
            else if (hasCurrentSelection)
            {
                selection = currentSelection;
                bbox = selection.BoundingBox();
                if (bbox == null)
                {
                    LastStatus = "Не удалось определить габариты";
                    LastUiOutcome = new PreviewManagerUiOutcome(
                        PreviewManagerUiOutcomeKind.SelectionBoundsUnavailable);
                    return;
                }

                _selectionAnchorDocument = doc;
                _selectionAnchorItems = new ModelItemCollection();
                _selectionAnchorItems.CopyFrom(selection);
                _selectionAnchorBounds = bbox;
                _selectionAnchorRoots = GetDistinctModelRoots(selection);
            }
            else
            {
                LastStatus = "Нет выделенных объектов и сохранённой области Section Box";
                LastUiOutcome = new PreviewManagerUiOutcome(
                    PreviewManagerUiOutcomeKind.SelectionNoSelectionOrSavedBox);
                LastSuccess = false;
                return;
            }

            // Сброс предыдущих overrides
            if (!ResetOverridesCore(doc, null)) return;

            double commonOffsetMm = Math.Max(0, CommonOffsetMm);
            double offsetXUnits = SectionBoxHelper.MmToDocUnits(commonOffsetMm + Math.Max(0, OffsetXMm));
            double offsetYUnits = SectionBoxHelper.MmToDocUnits(commonOffsetMm + Math.Max(0, OffsetYMm));
            double offsetZUnits = SectionBoxHelper.MmToDocUnits(commonOffsetMm + Math.Max(0, OffsetZMm));
            double shiftXUnits = SectionBoxHelper.MmToDocUnits(ShiftXMm);
            double shiftYUnits = SectionBoxHelper.MmToDocUnits(ShiftYMm);
            double shiftZUnits = SectionBoxHelper.MmToDocUnits(ShiftZMm);

            var center = bbox.Center;
            double padX = Math.Max((bbox.Max.X - bbox.Min.X) / 2.0, 0.1) + offsetXUnits;
            double padY = Math.Max((bbox.Max.Y - bbox.Min.Y) / 2.0, 0.1) + offsetYUnits;
            double padZ = Math.Max((bbox.Max.Z - bbox.Min.Z) / 2.0, 0.1) + offsetZUnits;

            var expandedBox = new BoundingBox3D(
                new Point3D(center.X + shiftXUnits - padX, center.Y + shiftYUnits - padY, center.Z + shiftZUnits - padZ),
                new Point3D(center.X + shiftXUnits + padX, center.Y + shiftYUnits + padY, center.Z + shiftZUnits + padZ));

            // An explicit fit selects a new anchor. Slider refreshes keep the current camera.
            if (useCurrentSelectionAsAnchor)
            {
                using (var vp = doc.CurrentViewpoint.CreateCopy())
                {
                    vp.ZoomBox(expandedBox);
                    doc.CurrentViewpoint.CopyFrom(vp);
                }
            }

            LastExpandedBox = expandedBox;

            // Section box
            if (UseSectionBox)
                SectionBoxHelper.SetSectionBox(expandedBox);

            // Прозрачность контекста
            if (UseContextTransparency)
            {
                try
                {
                    // Selected geometry is forced opaque inside ApplyTransparencyToItems so Reset restores it too.
                    ApplyContextTransparency(doc, selection, expandedBox, CollectSelectedGeometry(selection));
                }
                catch (Exception ex) { Logger.Warn("Failed to apply selection context transparency: " + ex.Message, "SelectionPreview"); }
            }

            LastStatus =
                $"Section box: {selection.Count} объектов{(reusedAnchor ? " (сохранённая область)" : "")}; общее расширение {(int)CommonOffsetMm} мм, " +
                $"добавка X/Y/Z {(int)OffsetXMm}/{(int)OffsetYMm}/{(int)OffsetZMm} мм; смещение " +
                $"{(int)ShiftXMm}/{(int)ShiftYMm}/{(int)ShiftZMm} мм";
            LastUiOutcome = new PreviewManagerUiOutcome(
                reusedAnchor
                    ? PreviewManagerUiOutcomeKind.SelectionAppliedFromSavedAnchor
                    : PreviewManagerUiOutcomeKind.SelectionApplied,
                selection.Count,
                (int)CommonOffsetMm,
                (int)OffsetXMm,
                (int)OffsetYMm,
                (int)OffsetZMm,
                (int)ShiftXMm,
                (int)ShiftYMm,
                (int)ShiftZMm);
            LastSuccess = true;
        }

        /// <summary>Сброс прозрачности.</summary>
        public bool ResetOverrides() { var ok = ResetOverridesCore(Application.ActiveDocument, null); if (!ok) LastSuccess = false; return ok; }

        private bool ResetOverridesCore(Document doc, HashSet<ModelItem> preCapturedRoots)
        {
            doc = doc ?? Application.ActiveDocument;
            var activeDoc = _transparencyDocumentIdentity?.Document;
            if (activeDoc != null && !ReferenceEquals(activeDoc, doc))
            {
                if (PanelDocumentIdentity.TryResolveInactiveRoots(activeDoc, _transparencyDocumentIdentity, out var prevRoots, out var stale))
                {
                    if (!ResetOverridesCore(activeDoc, prevRoots)) return false;
                }
                else if (!stale) return false;
                else ForgetDocumentState(false);
            }
            var hasState = _prevTransparentItems != null || _origTransparency != null || _transparencyDocumentIdentity != null;
            if (doc == null) { ForgetDocumentState(false); return true; }
            HashSet<ModelItem> partialRootSet = null;
            if (hasState)
            {
                if (_transparencyDocumentIdentity == null)
                {
                    ForgetDocumentState(false);
                    return true;
                }
                var rootSet = preCapturedRoots ?? PanelDocumentIdentity.CaptureRootSet(doc);
                if (rootSet == null || !_transparencyDocumentIdentity.TryHasAnyRoot(doc, rootSet, out var hasAny)) return false;
                if (!hasAny) { ForgetDocumentState(false); return true; } if (!_transparencyDocumentIdentity.TryMatches(doc, rootSet,
                    out var allMatch)) return false;
                if (!allMatch) partialRootSet = rootSet;
            }
            var unverified = PanelDocumentIdentity.PartitionForRestore(ref _prevTransparentItems, partialRootSet, _origTransparency, out var unverifiedOrig,
                _transparencyDocumentIdentity);

            if (_prevTransparentItems != null && _prevTransparentItems.Count > 0)
            {
                if (_origTransparency != null && _origTransparency.Count > 0)
                {
                    var transparencyFailureCount = 0;
                    Exception firstTransparencyException = null;
                    foreach (var item in _prevTransparentItems)
                    {
                        try
                        {
                            double orig;
                            if (_origTransparency.TryGetValue(item, out orig))
                                doc.Models.OverridePermanentTransparency(new ModelItemCollection { item }, orig);
                            else
                                doc.Models.OverridePermanentTransparency(new ModelItemCollection { item }, 0);
                        }
                        catch (Exception ex) { transparencyFailureCount++; if (firstTransparencyException == null) firstTransparencyException = ex; }
                    }
                    if (transparencyFailureCount > 0)
                        Logger.Warn(
                            $"Failed to restore {transparencyFailureCount} original transparencies; first failure: {firstTransparencyException.Message}",
                            "SelectionPreview");
                }
                else
                {
                    try
                    {
                        doc.Models.OverridePermanentTransparency(_prevTransparentItems, 0);
                    }
                    catch
                    {
                        if (unverified != null) foreach (var u in unverified) if (!_prevTransparentItems.Contains(u)) _prevTransparentItems.Add(u);
                        throw;
                    }
                }
                _origTransparency = null;
                _prevTransparentItems = null;
            }
            _prevTransparentItems = unverified;
            _origTransparency = unverifiedOrig;
            if (unverified != null) return false;
            _transparencyDocumentIdentity = null;
            return true;
        }

        internal bool RestoreLoadedOverridesBeforeReset(Document doc, HashSet<ModelItem> rootSet, bool onlyIfIdentityChanged = false)
        {
            var anchorStale = _selectionAnchorRoots != null && (doc == null || !ReferenceEquals(_selectionAnchorDocument,
                doc) || rootSet == null || _selectionAnchorRoots.Any(r => !rootSet.Contains(r)));
            if (onlyIfIdentityChanged && _transparencyDocumentIdentity == null)
            {
                if (anchorStale) ForgetDocumentState();
                return true;
            }
            if (_transparencyDocumentIdentity != null && doc != null)
            {
                var ownerDoc = _transparencyDocumentIdentity.Document;
                if (ownerDoc != null && !ReferenceEquals(ownerDoc, doc))
                {
                    if (!ResetOverridesCore(doc, null)) return false;
                    ForgetDocumentState(!onlyIfIdentityChanged || anchorStale);
                    return true;
                }
                if (rootSet == null || !_transparencyDocumentIdentity.TryMatches(doc, rootSet, out var allMatch)) return false;
                if (onlyIfIdentityChanged && allMatch)
                {
                    if (anchorStale)
                    {
                        _selectionAnchorDocument = null;
                        _selectionAnchorItems = null;
                        _selectionAnchorBounds = null;
                        _selectionAnchorRoots = null;
                    }
                    return true;
                }
                if (!_transparencyDocumentIdentity.TryHasAnyRoot(doc, rootSet, out var hasAny) || (hasAny && !ResetOverridesCore(doc, rootSet))) return false;
            }
            ForgetDocumentState(!onlyIfIdentityChanged || anchorStale);
            return true;
        }

        /// <summary>Drops retained native handles without modifying the active document.</summary>
        public void ForgetDocumentState(bool clearAnchor = true)
        {
            _prevTransparentItems = null;
            _origTransparency = null;
            _transparencyDocumentIdentity = null;
            LastExpandedBox = null;
            if (!clearAnchor) return;
            _selectionAnchorDocument = null;
            _selectionAnchorItems = null;
            _selectionAnchorBounds = null;
            _selectionAnchorRoots = null;
        }
        internal void ForgetOrRestoreForDocumentSwitch(Document activeDoc)
        {
            var doc = _transparencyDocumentIdentity?.Document;
            if (doc != null)
            {
                if (PanelDocumentIdentity.TryResolveInactiveRoots(doc, _transparencyDocumentIdentity, out var roots, out var stale))
                {
                    if (!ResetOverridesCore(doc, roots)) return;
                }
                else if (!stale) return;
            }
            ForgetDocumentState();
        }

        /// <summary>Полный сброс: прозрачность + section box.</summary>
        public void ResetView()
        {
            var resetOk = ResetOverrides();
            SectionBoxHelper.Disable();
            LastExpandedBox = null;
            _selectionAnchorDocument = null;
            _selectionAnchorItems = null;
            _selectionAnchorBounds = null;
            _selectionAnchorRoots = null;
            LastStatus = "Section box по выделению сброшен";
            LastUiOutcome = new PreviewManagerUiOutcome(
                PreviewManagerUiOutcomeKind.SelectionReset);
            if (!resetOk) { LastStatus = string.Empty; LastUiOutcome = PreviewManagerUiOutcome.None; } LastSuccess = resetOk;
        }

        private bool IsSelectionAnchorValid(Document document)
        {
            if (!ReferenceEquals(_selectionAnchorDocument, document) ||
                _selectionAnchorRoots == null ||
                _selectionAnchorRoots.Count == 0)
                return false;

            try
            {
                var currentRoots = new List<ModelItem>();
                foreach (Model model in document.Models)
                {
                    if (model?.RootItem != null)
                        currentRoots.Add(model.RootItem);
                }

                return _selectionAnchorRoots.All(
                    anchorRoot => currentRoots.Any(
                        currentRoot => ReferenceEquals(anchorRoot, currentRoot) || Equals(anchorRoot, currentRoot)));
            }
            catch (Exception ex)
            {
                Logger.Warn("Failed to validate saved selection anchor: " + ex.Message, "SelectionPreview");
                return false;
            }
        }

        private static List<ModelItem> GetDistinctModelRoots(ModelItemCollection items)
        {
            var roots = new List<ModelItem>();
            foreach (ModelItem item in items)
            {
                var root = item;
                while (root?.Parent != null)
                    root = root.Parent;

                if (root != null && !roots.Any(existing => ReferenceEquals(existing, root) || Equals(existing, root)))
                    roots.Add(root);
            }

            return roots;
        }

        /// <summary>Прозрачность по родителям выделенных элементов.</summary>
        private void ApplyContextTransparency(Document doc, ModelItemCollection selectedItems,
            BoundingBox3D searchBox, ModelItemCollection selectedGeometry)
        {
            double trans = ContextTransparency;
            if (trans <= 0) return;

            // Множество выделенных (и потомков) — их не трогаем
            var selectedSet = new HashSet<ModelItem>();
            foreach (var item in selectedItems)
                foreach (var d in item.DescendantsAndSelf)
                    selectedSet.Add(d);

            var contextItems = new ModelItemCollection();
            var boundsFailureCount = 0;
            Exception firstBoundsException = null;

            // Поиск через родителей (быстро, как в ClashPreviewManager)
            foreach (var item in selectedItems)
            {
                var ancestor = item.Parent?.Parent ?? item.Parent;
                if (ancestor == null) continue;

                foreach (var desc in ancestor.DescendantsAndSelf)
                {
                    if (selectedSet.Contains(desc)) continue;
                    try
                    {
                        var itemBox = desc.BoundingBox();
                        if (itemBox != null && desc.HasGeometry &&
                            itemBox.Min.X < searchBox.Max.X && itemBox.Max.X > searchBox.Min.X &&
                            itemBox.Min.Y < searchBox.Max.Y && itemBox.Max.Y > searchBox.Min.Y &&
                            itemBox.Min.Z < searchBox.Max.Z && itemBox.Max.Z > searchBox.Min.Z)
                        {
                            contextItems.Add(desc);
                            if (contextItems.Count > 500) break;
                        }
                    }
                    catch (Exception ex) { boundsFailureCount++; if (firstBoundsException == null) firstBoundsException = ex; }
                }
                if (contextItems.Count > 500) break;
            }

            if (boundsFailureCount > 0)
                Logger.Warn($"Failed to inspect {boundsFailureCount} context item bounds; first failure: {firstBoundsException.Message}", "SelectionPreview");
            ApplyTransparencyToItems(doc, contextItems, trans, selectedGeometry);
        }

        /// <summary>
        /// Полное сканирование section box — вызывается отдельной кнопкой.
        /// </summary>
        public int ApplyFullBoxTransparency(BoundingBox3D sectionBox)
        {
            var doc = Application.ActiveDocument;
            double trans = ContextTransparency;
            if (trans <= 0) return 0;

            // Восстанавливаем предыдущую прозрачность
            if (!ResetOverridesCore(doc, null)) return 0;

            // Выделенные — исключаем
            var selectedSet = new HashSet<ModelItem>();
            var selection = doc.CurrentSelection.SelectedItems;
            foreach (var s in selection)
                foreach (var d in s.DescendantsAndSelf)
                    selectedSet.Add(d);

            var contextItems = new ModelItemCollection();
            var boundsFailureCount = 0;
            Exception firstBoundsException = null;

            foreach (var model in doc.Models)
            {
                foreach (var item in model.RootItem.DescendantsAndSelf)
                {
                    if (selectedSet.Contains(item)) continue;
                    if (!item.HasGeometry) continue;

                    try
                    {
                        var itemBox = item.BoundingBox();
                        if (itemBox == null) continue;

                        if (itemBox.Min.X < sectionBox.Max.X && itemBox.Max.X > sectionBox.Min.X &&
                            itemBox.Min.Y < sectionBox.Max.Y && itemBox.Max.Y > sectionBox.Min.Y &&
                            itemBox.Min.Z < sectionBox.Max.Z && itemBox.Max.Z > sectionBox.Min.Z)
                        {
                            contextItems.Add(item);
                            if (contextItems.Count > 5000) break;
                        }
                    }
                    catch (Exception ex) { boundsFailureCount++; if (firstBoundsException == null) firstBoundsException = ex; }
                }
                if (contextItems.Count > 5000) break;
            }

            if (boundsFailureCount > 0)
                Logger.Warn($"Failed to inspect {boundsFailureCount} section-box item bounds; first failure: {firstBoundsException.Message}",
                    "SelectionPreview");
            ApplyTransparencyToItems(doc, contextItems, trans, CollectSelectedGeometry(selection));

            return contextItems.Count;
        }

        /// <summary>
        /// Прозрачность по первому уровню — все потомки первого предка.
        /// </summary>
        public int ApplyTransparencyByFirstLevel()
        {
            var doc = Application.ActiveDocument;
            double trans = ContextTransparency;
            if (trans <= 0) return 0;

            var selection = doc.CurrentSelection.SelectedItems;
            if (selection.Count == 0) return 0;

            // Сбрасываем предыдущую прозрачность
            if (!ResetOverridesCore(doc, null)) return 0;

            var selectedSet = new HashSet<ModelItem>();
            foreach (var s in selection)
                foreach (var d in s.DescendantsAndSelf)
                    selectedSet.Add(d);

            var contextItems = new ModelItemCollection();
            var processedRoots = new HashSet<ModelItem>();

            foreach (var selected in selection)
            {
                var level1 = GetFirstLevelAncestor(selected);
                if (level1 == null || processedRoots.Contains(level1)) continue;
                processedRoots.Add(level1);

                foreach (var desc in level1.DescendantsAndSelf)
                {
                    if (selectedSet.Contains(desc)) continue;
                    if (!desc.HasGeometry) continue;
                    contextItems.Add(desc);
                    if (contextItems.Count > 5000) break;
                }
                if (contextItems.Count > 5000) break;
            }

            ApplyTransparencyToItems(doc, contextItems, trans, CollectSelectedGeometry(selection));

            return contextItems.Count;
        }

        private static ModelItem GetFirstLevelAncestor(ModelItem item)
        {
            if (item == null) return null;
            var current = item;
            while (current.Parent != null && current.Parent.Parent != null)
                current = current.Parent;
            return current;
        }

        /// <summary>Geometry items under the selection; they are kept opaque while the context is transparent.</summary>
        private static ModelItemCollection CollectSelectedGeometry(ModelItemCollection selection)
        {
            var selectedGeometry = new ModelItemCollection();
            foreach (var item in selection)
            {
                foreach (var d in item.DescendantsAndSelf)
                {
                    if (d.HasGeometry)
                        selectedGeometry.Add(d);
                }
            }

            return selectedGeometry;
        }

        private static bool TryTrackOriginalTransparency(Dictionary<ModelItem, double> originals, ModelItem item, ref int failureCount,
            ref Exception firstFailure)
        {
            if (item == null || originals.ContainsKey(item))
                return false;

            try
            {
                originals[item] = item.Geometry.PermanentTransparency;
                return true;
            }
            catch (Exception ex)
            {
                failureCount++;
                if (firstFailure == null)
                    firstFailure = ex;
                return false;
            }
        }

        /// <summary>
        /// Makes <paramref name="items"/> transparent and <paramref name="opaqueItems"/> opaque, recording the original
        /// transparency of both so ResetOverrides restores every item it changed (as ClashPreviewManager.ApplyOwnerTransparency does).
        /// </summary>
        private void ApplyTransparencyToItems(Document doc, ModelItemCollection items, double trans, ModelItemCollection opaqueItems)
        {
            var originals = new Dictionary<ModelItem, double>();
            var opaque = new ModelItemCollection();
            var transparent = new ModelItemCollection();
            var affected = new ModelItemCollection();
            var transparencyFailureCount = 0;
            Exception firstTransparencyException = null;
            // Opaque items first so an item in both lists ends up opaque, as before. An item whose original
            // transparency cannot be read is left untouched: Reset could not restore it.
            if (opaqueItems != null)
            {
                foreach (var item in opaqueItems)
                {
                    if (TryTrackOriginalTransparency(originals, item, ref transparencyFailureCount, ref firstTransparencyException))
                    {
                        opaque.Add(item);
                        affected.Add(item);
                    }
                }
            }
            foreach (var item in items)
            {
                if (TryTrackOriginalTransparency(originals, item, ref transparencyFailureCount, ref firstTransparencyException))
                {
                    transparent.Add(item);
                    affected.Add(item);
                }
            }
            if (transparencyFailureCount > 0)
                Logger.Warn($"Skipped {transparencyFailureCount} items whose original transparency could not be read; first failure: " +
                    firstTransparencyException.Message, "SelectionPreview");
            if (affected.Count == 0) return;
            var transparencyIdentity = PanelDocumentIdentity.Capture(doc, affected);
            if (transparencyIdentity == null || !transparencyIdentity.Matches(doc)) return;

            _origTransparency = originals;
            _transparencyDocumentIdentity = transparencyIdentity;
            // Track before overriding so a failure part-way still leaves every touched item restorable.
            _prevTransparentItems = affected;
            if (transparent.Count > 0)
                doc.Models.OverridePermanentTransparency(transparent, trans);
            if (opaque.Count > 0)
                doc.Models.OverridePermanentTransparency(opaque, 0);

            try { doc.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All); }
            catch (Exception ex) { Logger.Warn("Failed to redraw selection transparency: " + ex.Message, "SelectionPreview"); }
        }
    }
}
