using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using NavisHelper.Core;
using NavisHelper.Core.Localization;
using Application = Autodesk.Navisworks.Api.Application;
using Color = Autodesk.Navisworks.Api.Color;

namespace NavisHelper
{
    /// <summary>
    /// Управление превью коллизий: подсветка, zoom, section box.
    /// </summary>
    public class ClashPreviewManager
    {
        public const string BoxModePoint = "point";
        public const string BoxModeItems = "items";
        private const int TransparencyBatchSize = 1000;
        private const int MaxPreviewGeometryItemsPerSide = 2000;

        private ModelItemCollection _prevColoredItems;
        private ModelItemCollection _prevTransparentItems;
        private Dictionary<ModelItem, Color> _origColors;
        private Dictionary<ModelItem, double> _origTransparency;
        private Viewpoint _originalViewpoint;
        private Document _pairIsolationDocument;
        private ModelItemCollection _pairIsolationHiddenBranches;
        private ModelItemCollection _pairIsolationRevealedPathItems;
        private PanelDocumentIdentity _documentIdentity;
        private PanelDocumentIdentity _transparencyDocumentIdentity;
        private PanelDocumentIdentity _cameraDocumentIdentity, _pairIsolationIdentity;

        /// <summary>null = без подсветки.</summary>
        public Color ColorA { get; set; } = new Color(1.0, 0.15, 0.15);
        /// <summary>null = без подсветки.</summary>
        public Color ColorB { get; set; } = new Color(0.15, 0.4, 1.0);
        public double OffsetMm { get; set; } = 1000;
        public string BoxMode { get; set; } = BoxModePoint;
        public double ContextTransparency { get; set; } = 0.7;
        public bool UseContextTransparency { get; set; } = false;
        public bool UseSectionBox { get; set; } = true;
        public bool UseFixedIsoView { get; set; } = false;
        public bool UsePairIsolation { get; set; } = false;

        public string LastStatus { get; private set; } = "";
        public bool LastSuccess { get; private set; } = false;
        public string LastFullBoxTransparencyStatus { get; private set; } = "";
        public int LastPairIsolationHiddenBranchCount { get; private set; }
        public long LastPairIsolationElapsedMilliseconds { get; private set; }
        public string LastPairIsolationStatus { get; private set; } = "";
        internal PreviewManagerUiOutcome LastUiOutcome { get; private set; } =
            PreviewManagerUiOutcome.None;
        internal PreviewManagerUiOutcome LastPairIsolationUiOutcome { get; private set; } =
            PreviewManagerUiOutcome.None;
        internal PreviewManagerUiOutcome LastTransparencyUiOutcome { get; private set; } =
            PreviewManagerUiOutcome.None;

        /// <summary>Показать коллизию: подсветка + zoom + section box.</summary>
        public void ShowClashResult(ClashResult cr)
        {
            var doc = Application.ActiveDocument;
            var preCapturedRoots = DiscardStaleDocumentStateIfChanged(doc);

            var items1 = new ModelItemCollection();
            var items2 = new ModelItemCollection();
            AddClashSideItems(items1, cr.Item1, cr.Selection1);
            AddClashSideItems(items2, cr.Item2, cr.Selection2);

            if ((items1 == null || items1.Count == 0) && (items2 == null || items2.Count == 0))
            {
                if (!EnsurePairIsolationCleared(preCapturedRoots)) return; LastExpandedBox = null; LastClashCenter = null;
                LastStatus = $"Нет элементов: {cr.DisplayName}";
                LastUiOutcome = new PreviewManagerUiOutcome(
                    PreviewManagerUiOutcomeKind.ClashResultNoItems,
                    cr.DisplayName);
                LastSuccess = false;
                return;
            }

            var allItems = new ModelItemCollection(); AddUniqueItems(allItems, items1); AddUniqueItems(allItems, items2);
            var incomingIdentity = CaptureLivePreviewIdentity(doc, allItems, preCapturedRoots); if (incomingIdentity == null) return;
            if (!EnsurePairIsolationCleared(preCapturedRoots)) return;
            LastExpandedBox = null; LastClashCenter = null;
            // Сброс предыдущих overrides
            if (!EnsureOverridesReset(doc, preCapturedRoots)) return;
            _documentIdentity = incomingIdentity; CaptureOriginalViewpointIfNeeded(doc, preCapturedRoots, incomingIdentity);

            // Сохраняем оригинальные цвета (включая потомков с геометрией)
            _origColors = new Dictionary<ModelItem, Color>();
            var colorFailureCount = 0;
            Exception firstColorException = null;
            foreach (var item in allItems)
            {
                try
                {
                    if (item.HasGeometry)
                        _origColors[item] = item.Geometry.PermanentColor;
                }
                catch (Exception ex) { colorFailureCount++; if (firstColorException == null) firstColorException = ex; }
            }
            if (colorFailureCount > 0)
                Logger.Warn($"Failed to capture {colorFailureCount} original colors; first failure: {firstColorException.Message}", "ClashPreview");

            // Подсветка (null = без подсветки)
            if (ColorA != null && items1 != null && items1.Count > 0)
                doc.Models.OverridePermanentColor(items1, ColorA);
            if (ColorB != null && items2 != null && items2.Count > 0)
                doc.Models.OverridePermanentColor(items2, ColorB);

            _prevColoredItems = allItems;
            ApplyPairIsolation(doc, allItems);

            // Не выделяем — selection перекрашивает поверх наших цветов
            doc.CurrentSelection.Clear();

            // Offset
            double offsetUnits = SectionBoxHelper.MmToDocUnits(OffsetMm);

            // Zoom + section box
            var bbox = allItems.BoundingBox();
            BoundingBox3D expandedBox = null;
            var clashCenter = cr.Center ?? (bbox != null ? bbox.Center : null);
            if (bbox != null)
            {
                expandedBox = BuildClashBox(cr, bbox, offsetUnits, BoxMode);

                if (UseFixedIsoView)
                {
                    ViewpointCameraHelper.ApplyIso1ViewToBox(doc, expandedBox, clashCenter);
                }
                else
                {
                    var vp = doc.CurrentViewpoint.CreateCopy();
                    vp.ZoomBox(expandedBox);
                    SetViewpointFocalPoint(vp, clashCenter);
                    doc.CurrentViewpoint.CopyFrom(vp);
                }

                LastExpandedBox = expandedBox;
                if (UseSectionBox)
                    SectionBoxHelper.SetSectionBox(expandedBox);
            }

            // Прозрачность контекста
            if (UseContextTransparency && bbox != null)
            {
                try
                {
                    // Сохраняем оригинальную прозрачность clash items
                    var transparencyFailureCount = 0;
                    Exception firstTransparencyException = null;
                    foreach (var item in allItems)
                    {
                        try
                        {
                            if (item.HasGeometry && (_origTransparency == null || !_origTransparency.ContainsKey(item)))
                            {
                                if (_origTransparency == null) _origTransparency = new Dictionary<ModelItem, double>();
                                _origTransparency[item] = item.Geometry.PermanentTransparency;
                            }
                        }
                        catch (Exception ex) { transparencyFailureCount++; if (firstTransparencyException == null) firstTransparencyException = ex; }
                    }
                    if (transparencyFailureCount > 0)
                        Logger.Warn(
                            $"Failed to capture {transparencyFailureCount} original transparencies; first failure: {firstTransparencyException.Message}",
                            "ClashPreview");

                    ApplyContextTransparency(doc, allItems);
                    // Гарантируем что элементы коллизии НЕ прозрачны
                    doc.Models.OverridePermanentTransparency(allItems, 0);

                    // Добавляем clash items в _prevTransparentItems для корректного reset
                    if (_prevTransparentItems == null) _prevTransparentItems = new ModelItemCollection();
                    foreach (var item in allItems)
                        if (!_prevTransparentItems.Contains(item))
                            _prevTransparentItems.Add(item);
                    CaptureTransparencyIdentity(incomingIdentity);
                }
                catch (Exception ex) { Logger.Warn("Failed to apply Clash context transparency: " + ex.Message, "ClashPreview"); }
            }

            // Точка коллизии — используем центр bbox (гарантированно видимые координаты)
            string markerInfo = "";
            try
            {
                // cr.Center — точка пересечения (Autodesk ClashMarkers sample использует именно её)
                LastClashCenter = clashCenter;
                if (LastClashCenter != null)
                {
                    if (ClashMarkerTool.IsActive)
                    {
                        // Обновляем позицию, сохраняя текущий размер
                        ClashMarkerTool.MarkerPoint = LastClashCenter;
                        try
                        {
                            Application.ActiveDocument.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All);
                        }
                        catch (Exception ex)
                        {
                            Logger.Warn("Failed to redraw Clash marker: " + ex.Message, "ClashPreview");
                        }
                    }
                    markerInfo = $"\n  Clash point: {LastClashCenter.X:F3}, {LastClashCenter.Y:F3}, {LastClashCenter.Z:F3}";
                }
            }
            catch (Exception ex) { Logger.Warn("Failed to update Clash marker: " + ex.Message, "ClashPreview"); }

            var name1 = items1.Count > 0 ? items1.First().DisplayName : "?";
            var name2 = items2.Count > 0 ? items2.First().DisplayName : "?";
            LastStatus = $"{cr.DisplayName}\n  A: {name1}\n  B: {name2}{markerInfo}";
            LastUiOutcome = new PreviewManagerUiOutcome(
                PreviewManagerUiOutcomeKind.ClashResultShown,
                cr.DisplayName,
                name1,
                name2,
                LastClashCenter);
            LastSuccess = true;
        }

        /// <summary>Показать группу коллизий как один user-facing конфликт.</summary>
        public void ShowClashResults(IEnumerable<ClashResult> results, string groupName, ModelItem groupItem = null, bool? groupItemIsA = null)
        {
            var doc = Application.ActiveDocument;
            var preCapturedRoots = DiscardStaleDocumentStateIfChanged(doc);

            var list = results == null ? new List<ClashResult>() : results.Where(result => result != null).ToList();
            if (list.Count == 0)
            {
                if (!EnsurePairIsolationCleared(preCapturedRoots)) return; LastExpandedBox = null; LastClashCenter = null;
                LastStatus = "Нет коллизий в группе";
                LastUiOutcome = new PreviewManagerUiOutcome(
                    PreviewManagerUiOutcomeKind.ClashGroupEmpty);
                LastSuccess = false;
                return;
            }

            if (list.Count == 1)
            {
                ShowClashResult(list[0]);
                return;
            }

            var items1 = new ModelItemCollection();
            var items2 = new ModelItemCollection();

            if (groupItem != null && groupItemIsA.HasValue)
            {
                if (groupItemIsA.Value)
                {
                    AddGeometryItems(items1, groupItem);
                    foreach (var result in list)
                        AddClashSideItems(items2, result.Item2, result.Selection2);
                }
                else
                {
                    foreach (var result in list)
                        AddClashSideItems(items1, result.Item1, result.Selection1);
                    AddGeometryItems(items2, groupItem);
                }
            }
            else
            {
                foreach (var result in list)
                {
                    AddClashSideItems(items1, result.Item1, result.Selection1);
                    AddClashSideItems(items2, result.Item2, result.Selection2);
                }
            }

            if (items1.Count == 0 && items2.Count == 0)
            {
                if (!EnsurePairIsolationCleared(preCapturedRoots)) return; LastExpandedBox = null; LastClashCenter = null;
                LastStatus = $"Нет элементов: {groupName}";
                LastUiOutcome = new PreviewManagerUiOutcome(
                    string.IsNullOrWhiteSpace(groupName)
                        ? PreviewManagerUiOutcomeKind.ClashGroupNoItemsUnnamed
                        : PreviewManagerUiOutcomeKind.ClashGroupNoItems,
                    groupName);
                LastSuccess = false;
                return;
            }

            var allItems = new ModelItemCollection(); AddUniqueItems(allItems, items1); AddUniqueItems(allItems, items2);
            var incomingIdentity = CaptureLivePreviewIdentity(doc, allItems, preCapturedRoots); if (incomingIdentity == null) return;
            if (!EnsurePairIsolationCleared(preCapturedRoots)) return;
            LastExpandedBox = null; LastClashCenter = null;
            if (!EnsureOverridesReset(doc, preCapturedRoots)) return;
            _documentIdentity = incomingIdentity; CaptureOriginalViewpointIfNeeded(doc, preCapturedRoots, incomingIdentity);

            _origColors = new Dictionary<ModelItem, Color>();
            var colorFailureCount = 0;
            Exception firstColorException = null;
            foreach (var item in allItems)
            {
                try
                {
                    if (item.HasGeometry)
                        _origColors[item] = item.Geometry.PermanentColor;
                }
                catch (Exception ex) { colorFailureCount++; if (firstColorException == null) firstColorException = ex; }
            }
            if (colorFailureCount > 0)
                Logger.Warn($"Failed to capture {colorFailureCount} original colors; first failure: {firstColorException.Message}", "ClashPreview");

            if (ColorA != null && items1.Count > 0)
                doc.Models.OverridePermanentColor(items1, ColorA);
            if (ColorB != null && items2.Count > 0)
                doc.Models.OverridePermanentColor(items2, ColorB);

            _prevColoredItems = allItems;
            ApplyPairIsolation(doc, allItems);
            doc.CurrentSelection.Clear();

            double offsetUnits = SectionBoxHelper.MmToDocUnits(OffsetMm);
            var bbox = allItems.BoundingBox();
            var clusterCenter = GetClusterCenter(list, bbox);
            var expandedBox = BuildClusterBox(list, bbox, clusterCenter, offsetUnits, BoxMode);
            if (expandedBox != null)
            {
                if (UseFixedIsoView)
                {
                    ViewpointCameraHelper.ApplyIso1ViewToBox(doc, expandedBox, clusterCenter);
                }
                else
                {
                    var vp = doc.CurrentViewpoint.CreateCopy();
                    vp.ZoomBox(expandedBox);
                    SetViewpointFocalPoint(vp, clusterCenter);
                    doc.CurrentViewpoint.CopyFrom(vp);
                }

                LastExpandedBox = expandedBox;
                if (UseSectionBox)
                    SectionBoxHelper.SetSectionBox(expandedBox);
            }

            if (UseContextTransparency && expandedBox != null)
            {
                try
                {
                    var transparencyFailureCount = 0;
                    Exception firstTransparencyException = null;
                    foreach (var item in allItems)
                    {
                        try
                        {
                            if (item.HasGeometry && (_origTransparency == null || !_origTransparency.ContainsKey(item)))
                            {
                                if (_origTransparency == null) _origTransparency = new Dictionary<ModelItem, double>();
                                _origTransparency[item] = item.Geometry.PermanentTransparency;
                            }
                        }
                        catch (Exception ex) { transparencyFailureCount++; if (firstTransparencyException == null) firstTransparencyException = ex; }
                    }
                    if (transparencyFailureCount > 0)
                        Logger.Warn(
                            $"Failed to capture {transparencyFailureCount} original transparencies; first failure: {firstTransparencyException.Message}",
                            "ClashPreview");

                    ApplyContextTransparency(doc, allItems);
                    doc.Models.OverridePermanentTransparency(allItems, 0);

                    if (_prevTransparentItems == null) _prevTransparentItems = new ModelItemCollection();
                    foreach (var item in allItems)
                        if (!_prevTransparentItems.Contains(item))
                            _prevTransparentItems.Add(item);
                    CaptureTransparencyIdentity(incomingIdentity);
                }
                catch (Exception ex) { Logger.Warn("Failed to apply Clash group context transparency: " + ex.Message, "ClashPreview"); }
            }

            try
            {
                LastClashCenter = clusterCenter;
                if (LastClashCenter != null && ClashMarkerTool.IsActive)
                {
                    ClashMarkerTool.MarkerPoint = LastClashCenter;
                    try
                    {
                        Application.ActiveDocument.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All);
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn("Failed to redraw Clash group marker: " + ex.Message, "ClashPreview");
                    }
                }
            }
            catch (Exception ex) { Logger.Warn("Failed to update Clash group marker: " + ex.Message, "ClashPreview"); }

            var displayName = string.IsNullOrWhiteSpace(groupName) ? "Группа коллизий" : groupName;
            LastStatus = $"{displayName}\n  Коллизий: {list.Count}\n  A: {items1.Count}\n  B: {items2.Count}";
            LastUiOutcome = string.IsNullOrWhiteSpace(groupName)
                ? new PreviewManagerUiOutcome(
                    PreviewManagerUiOutcomeKind.ClashGroupShownUnnamed,
                    list.Count,
                    items1.Count,
                    items2.Count)
                : new PreviewManagerUiOutcome(
                    PreviewManagerUiOutcomeKind.ClashGroupShown,
                    displayName,
                    list.Count,
                    items1.Count,
                    items2.Count);
            LastSuccess = true;
        }

        private static void SetViewpointFocalPoint(Viewpoint viewpoint, Point3D point)
        {
            if (viewpoint == null || point == null)
                return;

            var failureCount = 0;
            Exception firstException = null;
            try { viewpoint.RightOffsetAtFocalDistance = 0; } catch (Exception ex) { failureCount++; if (firstException == null) firstException = ex; }
            try { viewpoint.UpOffsetAtFocalDistance = 0; } catch (Exception ex) { failureCount++; if (firstException == null) firstException = ex; }
            try { viewpoint.RightOffsetFactor = 0; } catch (Exception ex) { failureCount++; if (firstException == null) firstException = ex; }
            try { viewpoint.UpOffsetFactor = 0; } catch (Exception ex) { failureCount++; if (firstException == null) firstException = ex; }

            try { viewpoint.PointAt(point); } catch (Exception ex) { failureCount++; if (firstException == null) firstException = ex; }

            try
            {
                var p = viewpoint.Position;
                var dx = p.X - point.X;
                var dy = p.Y - point.Y;
                var dz = p.Z - point.Z;
                viewpoint.FocalDistance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            }
            catch (Exception ex) { failureCount++; if (firstException == null) firstException = ex; }
            if (failureCount > 0)
                Logger.Warn($"Failed {failureCount} viewpoint focal-point updates; first failure: {firstException.Message}", "ClashPreview");
        }

        /// <summary>Сброс overrides — только затронутые элементы, не вся модель.</summary>
        public bool ResetOverrides()
        {
            var ok = ResetOverridesCore(Application.ActiveDocument, null);
            if (!ok)
            {
                LastSuccess = false;
                LastStatus = string.Empty;
                LastUiOutcome = PreviewManagerUiOutcome.None;
            }
            return ok;
        }

        private bool ResetOverridesCore(Document doc, HashSet<ModelItem> preCapturedRoots)
        {
            if (!RestoreOverridesForDocumentIdentity(doc, true)) return false;
            if (!TryGetLiveRestoreRootSet(doc, out var rootSet, out var lookupFailed, preCapturedRoots))
            {
                if (!lookupFailed) ForgetDocumentState(false, true);
                return !lookupFailed;
            }
            var prevColored = _prevColoredItems;
            ModelItemCollection unverifiedColored = null, unverifiedTransparent = null;
            Dictionary<ModelItem, Color> unverifiedColors = null;
            Dictionary<ModelItem, double> unverifiedTransparencies = null;
            try
            {
                unverifiedColored = PanelDocumentIdentity.PartitionForRestore(ref _prevColoredItems, rootSet, _origColors, out unverifiedColors,
                    _documentIdentity);
                unverifiedTransparent = PanelDocumentIdentity.PartitionForRestore(
                    ref _prevTransparentItems,
                    rootSet,
                    _origTransparency,
                    out unverifiedTransparencies,
                    _transparencyDocumentIdentity);
            }
            catch
            {
                _prevColoredItems = prevColored; throw;
            }

            // Восстанавливаем оригинальные цвета
            if (_prevColoredItems != null && _prevColoredItems.Count > 0)
            {
                var colorFailureCount = 0;
                Exception firstColorException = null;
                foreach (var item in _prevColoredItems)
                {
                    try
                    {
                        Color orig;
                        if (_origColors != null && _origColors.TryGetValue(item, out orig))
                            doc.Models.OverridePermanentColor(new ModelItemCollection { item }, orig);
                        else
                        {
                            // Fallback: берём текущий цвет геометрии
                            if (item.HasGeometry && item.Geometry.OriginalColor != null)
                                doc.Models.OverridePermanentColor(new ModelItemCollection { item }, item.Geometry.OriginalColor);
                        }
                    }
                    catch (Exception ex) { colorFailureCount++; if (firstColorException == null) firstColorException = ex; }
                }
                if (colorFailureCount > 0)
                    Logger.Warn($"Failed to restore {colorFailureCount} original colors; first failure: {firstColorException.Message}", "ClashPreview");
                _origColors = null;
                _prevColoredItems = null;
            }

            // Восстанавливаем оригинальную прозрачность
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
                            "ClashPreview");
                }
                else
                {
                    try
                    {
                        doc.Models.OverridePermanentTransparency(_prevTransparentItems, 0);
                    }
                    catch
                    {
                        if (unverifiedColored != null)
                        {
                            _prevColoredItems = unverifiedColored;
                            _origColors = unverifiedColors;
                        }
                        if (unverifiedTransparent !=
                            null) foreach (var u in unverifiedTransparent) if (!_prevTransparentItems.Contains(u)) _prevTransparentItems.Add(u);
                        throw;
                    }
                }
                _origTransparency = null;
                _prevTransparentItems = null;
            }
            _prevColoredItems = unverifiedColored;
            _origColors = unverifiedColors;
            _prevTransparentItems = unverifiedTransparent;
            _origTransparency = unverifiedTransparencies;
            ClearDocumentIdentityIfIdle();
            return _prevColoredItems == null && _prevTransparentItems == null;
        }

        /// <summary>Полный сброс: overrides + selection + section (камера сбрасывается опционально).</summary>
        public void ResetView(bool restoreCamera = true)
        {
            var doc = Application.ActiveDocument;
            if (!restoreCamera) { _originalViewpoint = null; _cameraDocumentIdentity = null; }
            var inactiveIsoFailed = _pairIsolationDocument != null && !ReferenceEquals(_pairIsolationDocument, doc) && !ClearPairIsolationCore(restoreCamera,
                null);
            var inactiveOvOk = RestoreOverridesForDocumentIdentity(doc, true);
            var preCapturedRoots = doc != null && HasAnyDocumentState() ? PanelDocumentIdentity.CaptureRootSet(doc) : null;
            if (!TryGetLiveRestoreRootSet(doc, out _, out var lookupFailed, preCapturedRoots))
            {
                if (!lookupFailed) ForgetDocumentState(!inactiveIsoFailed, inactiveOvOk);
                if (lookupFailed || inactiveIsoFailed || !inactiveOvOk)
                {
                    LastSuccess = false;
                    LastStatus = string.Empty;
                    LastUiOutcome = PreviewManagerUiOutcome.None;
                }
                LastClashCenter = null;
                LastExpandedBox = null;
                ClearMarkers();
                if (doc?.CurrentSelection != null) doc.CurrentSelection.Clear();
                SectionBoxHelper.Disable();
                return;
            }
            var isoOk = !inactiveIsoFailed && ClearPairIsolationCore(true, preCapturedRoots);
            var restored = ResetOverridesCore(doc, preCapturedRoots) && inactiveOvOk;
            ClearMarkers();
            if (doc != null && doc.CurrentSelection != null) doc.CurrentSelection.Clear();
            SectionBoxHelper.Disable();
            var camSet = preCapturedRoots ?? (_originalViewpoint != null && doc != null ? PanelDocumentIdentity.CaptureRootSet(doc) : null);
            var camOk = false;
            var canCheckCam = _originalViewpoint == null || (_cameraDocumentIdentity != null && camSet != null &&
                _cameraDocumentIdentity.TryHasAnyRoot(doc, camSet, out camOk));
            if (!isoOk || !restored) LastSuccess = false;
            if (restoreCamera && _originalViewpoint != null && canCheckCam && camOk && doc != null && doc.CurrentViewpoint != null)
            {
                try
                {
                    doc.CurrentViewpoint.CopyFrom(_originalViewpoint);
                }
                catch (Exception ex)
                {
                    Logger.Error("Failed to restore original Clash viewpoint: " + ex.Message, "ClashPreview");
                }
            }
            if (canCheckCam) { _originalViewpoint = null; _cameraDocumentIdentity = null; }
            LastClashCenter = null;
            LastExpandedBox = null;
            ClearDocumentIdentityIfIdle();
        }

        /// <summary>
        /// Restores only branches temporarily hidden by Clash pair isolation.
        /// Visibility that existed before isolation is left unchanged.
        /// </summary>
        public bool ClearPairIsolation(bool requestRedraw = true) => ClearPairIsolationCore(requestRedraw, null);

        private bool ClearPairIsolationCore(bool requestRedraw, HashSet<ModelItem> preCapturedRoots)
        {
            var isolationDocument = _pairIsolationDocument;
            if (isolationDocument == null) { ResetPairIsolationTracking(); ClearDocumentIdentityIfIdle(); return true; }
            HashSet<ModelItem> rootSet;
            if (!ReferenceEquals(isolationDocument, Application.ActiveDocument))
            {
                if (!PanelDocumentIdentity.TryResolveInactiveRoots(isolationDocument, _pairIsolationIdentity, out rootSet, out var stale))
                {
                    if (!stale) return false;
                    ResetPairIsolationTracking();
                    ClearDocumentIdentityIfIdle();
                    return true;
                }
            }
            else if (!TryGetLiveRestoreRootSet(Application.ActiveDocument, out rootSet, out var lookupFailed, preCapturedRoots))
            {
                if (lookupFailed && ReferenceEquals(isolationDocument, Application.ActiveDocument)) return false;
                ForgetDocumentState(true, RestoreOverridesForDocumentIdentity(Application.ActiveDocument, true));
                return true;
            }
            var hiddenBranches = _pairIsolationHiddenBranches; var revealedPathItems = _pairIsolationRevealedPathItems;
            var unverifiedHidden = PanelDocumentIdentity.PartitionForRestore<object>(ref hiddenBranches, rootSet, null, out _, _pairIsolationIdentity);
            var unverifiedRevealed = PanelDocumentIdentity.PartitionForRestore<object>(ref revealedPathItems, rootSet, null, out _, _pairIsolationIdentity);

            if ((hiddenBranches == null || hiddenBranches.Count == 0) &&
                (revealedPathItems == null || revealedPathItems.Count == 0))
                return FinishPairIsolationRestore(unverifiedHidden, unverifiedRevealed);

            try
            {
                if (hiddenBranches != null && hiddenBranches.Count > 0)
                    isolationDocument.Models.SetHidden(hiddenBranches, false);
                if (revealedPathItems != null && revealedPathItems.Count > 0)
                    isolationDocument.Models.SetHidden(revealedPathItems, true);
                if (requestRedraw)
                {
                    try { isolationDocument.ActiveView?.RequestDelayedRedraw(ViewRedrawRequests.All); }
                    catch (Exception ex) { Logger.Error("Failed to redraw after Clash pair isolation restore: " + ex.Message, "ClashPreview"); }
                }
                return FinishPairIsolationRestore(unverifiedHidden, unverifiedRevealed);
            }
            catch (Exception ex)
            {
                // Keep the handles so a later reset can retry the restore.
                Logger.Error("Failed to restore Clash pair isolation: " + ex.Message, "ClashPreview");
                LastPairIsolationStatus = "не удалось восстановить видимость: " + ex.Message;
                LastPairIsolationUiOutcome = new PreviewManagerUiOutcome(
                    PreviewManagerUiOutcomeKind.PairIsolationRestoreFailed,
                    ex.Message);
                return false;
            }
        }

        private void ApplyPairIsolation(Document document, ModelItemCollection pairItems)
        {
            LastPairIsolationStatus = "";
            LastPairIsolationUiOutcome = PreviewManagerUiOutcome.None;
            if (!UsePairIsolation || document == null || pairItems == null || pairItems.Count == 0)
                return;

            var timer = Stopwatch.StartNew();
            var pairSet = new HashSet<ModelItem>();
            var pathSet = new HashSet<ModelItem>();
            var knownRoots = new Dictionary<ModelItem, ModelItem>();
            foreach (var item in pairItems)
            {
                if (item == null)
                    continue;

                pairSet.Add(item);
                var chain = new List<ModelItem> { item }; var topRoot = item;
                var current = item.Parent;
                while (current != null) { pathSet.Add(current); chain.Add(current); topRoot = current; current = current.Parent; }
                foreach (var n in chain) knownRoots[n] = topRoot;
            }

            var roots = document.Models.CreateCollectionFromRootItems();
            var hasActiveRoot = roots.Cast<ModelItem>().Any(root => pairSet.Contains(root) || pathSet.Contains(root));
            if (!hasActiveRoot)
            {
                timer.Stop();
                LastPairIsolationElapsedMilliseconds = timer.ElapsedMilliseconds;
                LastPairIsolationStatus = "изоляция пропущена: объекты A/B не принадлежат активной модели";
                LastPairIsolationUiOutcome = new PreviewManagerUiOutcome(
                    PreviewManagerUiOutcomeKind.PairIsolationSkippedInactiveModel);
                return;
            }

            var revealedPathItems = new ModelItemCollection();
            var detachedVisibilityItemCount = 0;
            var visibilityFailureCount = 0;
            Exception firstVisibilityException = null;
            foreach (var item in pairSet.Concat(pathSet).Distinct())
            {
                try
                {
                    if (item.IsHidden)
                        revealedPathItems.Add(item);
                }
                catch (InvalidOperationException)
                {
                    // Clash selections can contain detached proxy ModelItems. They are usable
                    // for result geometry but have no document visibility state to restore.
                    detachedVisibilityItemCount++;
                }
                catch (Exception ex)
                {
                    visibilityFailureCount++; if (firstVisibilityException == null) firstVisibilityException = ex;
                }
            }
            var hiddenBranches = new ModelItemCollection();
            foreach (ModelItem root in roots)
            {
                var prev = hiddenBranches.Count;
                CollectPairIsolationFrontier(root, pairSet, pathSet, hiddenBranches, ref visibilityFailureCount, ref firstVisibilityException);
                for (var i = prev; i < hiddenBranches.Count; i++) knownRoots[hiddenBranches[i]] = root;
            }
            if (visibilityFailureCount > 0)
                Logger.Error($"Failed to inspect {visibilityFailureCount} Clash pair visibility states; first failure: {firstVisibilityException.Message}",
                    "ClashPreview");

            // Store restore handles before the first visibility mutation. If an API call fails,
            // ClearPairIsolation can roll back the partial operation or retry later.
            _pairIsolationDocument = document;
            _pairIsolationHiddenBranches = hiddenBranches;
            _pairIsolationRevealedPathItems = revealedPathItems;
            var isolationIdentity = PanelDocumentIdentity.FromRootSet(document, new HashSet<ModelItem>(roots.Cast<ModelItem>()), knownRoots);
            _pairIsolationIdentity = isolationIdentity;
            try
            {
                if (revealedPathItems.Count > 0)
                    document.Models.SetHidden(revealedPathItems, false);
                if (hiddenBranches.Count > 0)
                    document.Models.SetHidden(hiddenBranches, true);

                timer.Stop();
                LastPairIsolationHiddenBranchCount = hiddenBranches.Count;
                LastPairIsolationElapsedMilliseconds = timer.ElapsedMilliseconds;
                LastPairIsolationStatus = "скрыто ветвей " + hiddenBranches.Count.ToString();
                if (detachedVisibilityItemCount > 0)
                {
                    LastPairIsolationStatus += "; пропущено proxy items без состояния видимости " +
                                               detachedVisibilityItemCount.ToString();
                }
                LastPairIsolationUiOutcome = new PreviewManagerUiOutcome(
                    PreviewManagerUiOutcomeKind.PairIsolationApplied,
                    hiddenBranches.Count,
                    detachedVisibilityItemCount);
                try { document.ActiveView?.RequestDelayedRedraw(ViewRedrawRequests.All); }
                catch (Exception ex) { Logger.Warn("Failed to redraw Clash pair isolation: " + ex.Message, "ClashPreview"); }
            }
            catch
            {
                ClearPairIsolation(false);
                throw;
            }
        }

        private void ResetPairIsolationTracking()
        {
            _pairIsolationDocument = null;
            _pairIsolationHiddenBranches = null;
            _pairIsolationRevealedPathItems = null;
            LastPairIsolationHiddenBranchCount = 0;
            LastPairIsolationElapsedMilliseconds = 0;
            LastPairIsolationStatus = "";
            LastPairIsolationUiOutcome = PreviewManagerUiOutcome.None;
        }

        private static void CollectPairIsolationFrontier(
            ModelItem item,
            ISet<ModelItem> pairItems,
            ISet<ModelItem> pairPaths,
            ModelItemCollection hiddenBranches, ref int visibilityFailureCount, ref Exception firstVisibilityException)
        {
            if (item == null || hiddenBranches == null)
                return;

            // A selected clash item keeps its complete subtree visible.
            if (pairItems.Contains(item))
                return;

            // A node outside both selected paths can hide its whole subtree in one API operation.
            if (!pairPaths.Contains(item))
            {
                try
                {
                    if (!item.IsHidden)
                        hiddenBranches.Add(item);
                }
                catch (Exception ex)
                {
                    // Unknown visibility must not be changed because it cannot be restored safely.
                    visibilityFailureCount++; if (firstVisibilityException == null) firstVisibilityException = ex;
                }
                return;
            }

            if (item.Children == null)
                return;

            foreach (ModelItem child in item.Children)
                CollectPairIsolationFrontier(child, pairItems, pairPaths, hiddenBranches, ref visibilityFailureCount, ref firstVisibilityException);
        }

        private void CaptureOriginalViewpointIfNeeded(Document doc, HashSet<ModelItem> preCapturedRoots = null, PanelDocumentIdentity fallback = null)
        {
            if (doc == null || doc.CurrentViewpoint == null) return;
            var camRoots = preCapturedRoots;
            if (_originalViewpoint != null)
            {
                if (camRoots == null) camRoots = PanelDocumentIdentity.CaptureRootSet(doc);
                if (_cameraDocumentIdentity != null && camRoots != null && _cameraDocumentIdentity.TryHasAnyRoot(doc, camRoots, out var camAlive) && !camAlive)
                {
                    _originalViewpoint = null;
                    _cameraDocumentIdentity = null;
                }
                else return;
            }

            try
            {
                _originalViewpoint = doc.CurrentViewpoint.CreateCopy();
                if (_cameraDocumentIdentity == null) _cameraDocumentIdentity = (camRoots != null && camRoots.Count > 0 ? PanelDocumentIdentity.FromRootSet(doc,
                    camRoots) : PanelDocumentIdentity.Capture(doc)) ?? fallback;
            }
            catch (Exception ex)
            {
                Logger.Warn("Failed to capture original Clash viewpoint: " + ex.Message, "ClashPreview");
            }
        }

        /// <summary>Безопасная прозрачность — только владельцы текущих clash-элементов на два уровня вверх.</summary>
        private void ApplyContextTransparency(Document doc, ModelItemCollection clashItems)
        {
            ApplyOwnerTransparency(doc, clashItems, clashItems, "контекст");
        }

        private static BoundingBox3D BuildClashBox(ClashResult result, BoundingBox3D itemBox, double offsetUnits, string boxMode)
        {
            if (itemBox == null)
                return null;

            if (string.Equals(boxMode, BoxModeItems, StringComparison.OrdinalIgnoreCase))
            {
                const double minimumHalfExtent = 0.1;
                var itemCenter = itemBox.Center;
                var halfX = Math.Max((itemBox.Max.X - itemBox.Min.X) / 2.0 + offsetUnits, minimumHalfExtent);
                var halfY = Math.Max((itemBox.Max.Y - itemBox.Min.Y) / 2.0 + offsetUnits, minimumHalfExtent);
                var halfZ = Math.Max((itemBox.Max.Z - itemBox.Min.Z) / 2.0 + offsetUnits, minimumHalfExtent);
                return new BoundingBox3D(
                    new Point3D(itemCenter.X - halfX, itemCenter.Y - halfY, itemCenter.Z - halfZ),
                    new Point3D(itemCenter.X + halfX, itemCenter.Y + halfY, itemCenter.Z + halfZ));
            }

            var center = result != null && result.Center != null ? result.Center : itemBox.Center;
            var halfSize = Math.Max(offsetUnits, 0.1);
            return new BoundingBox3D(
                new Point3D(center.X - halfSize, center.Y - halfSize, center.Z - halfSize),
                new Point3D(center.X + halfSize, center.Y + halfSize, center.Z + halfSize));
        }

        public static BoundingBox3D PlanClashBox(ClashResult result, double offsetMm, string boxMode)
        {
            if (result == null)
                return null;

            var items = new ModelItemCollection();
            AddClashSideItems(items, result.Item1, result.Selection1);
            AddClashSideItems(items, result.Item2, result.Selection2);
            var itemBox = items.Count == 0 ? null : items.BoundingBox();
            return BuildClashBox(result, itemBox, SectionBoxHelper.MmToDocUnits(offsetMm), boxMode);
        }

        private static void AddClashSideItems(ModelItemCollection target, ModelItem primaryItem, ModelItemCollection sideItems)
        {
            if (target == null)
                return;

            var before = target.Count;
            if (sideItems != null)
            {
                foreach (var item in sideItems)
                    AddGeometryItems(target, item);
            }

            if (primaryItem != null)
                AddGeometryItems(target, primaryItem);

            if (target.Count == before && sideItems != null)
                AddUniqueItems(target, sideItems);
        }

        private static void AddUniqueItem(ModelItemCollection target, ModelItem item)
        {
            if (target == null || item == null || target.Contains(item))
                return;

            target.Add(item);
        }

        private static void AddGeometryItems(ModelItemCollection target, ModelItem item)
        {
            if (target == null || item == null)
                return;

            var added = false;
            var capped = false;
            try
            {
                foreach (var descendant in item.DescendantsAndSelf)
                {
                    if (target.Count >= MaxPreviewGeometryItemsPerSide)
                    {
                        capped = true;
                        break;
                    }

                    if (descendant != null && descendant.HasGeometry)
                    {
                        AddUniqueItem(target, descendant);
                        added = true;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to expand Clash preview geometry items: " + ex.Message, "ClashPreview");
            }

            if (capped)
            {
                Logger.Error("Clash preview geometry expansion reached cap of " + MaxPreviewGeometryItemsPerSide.ToString() + " items for one side.",
                    "ClashPreview");
            }

            if (!added && !capped)
                AddUniqueItem(target, item);
        }

        private static void AddUniqueItems(ModelItemCollection target, ModelItemCollection source)
        {
            if (target == null || source == null)
                return;

            foreach (var item in source)
                if (item != null && !target.Contains(item))
                    target.Add(item);
        }

        private static Point3D GetClusterCenter(IList<ClashResult> results, BoundingBox3D fallbackBox)
        {
            var centers = results
                .Where(result => result != null && result.Center != null)
                .Select(result => result.Center)
                .ToList();

            if (centers.Count > 0)
                return new Point3D(
                    centers.Average(point => point.X),
                    centers.Average(point => point.Y),
                    centers.Average(point => point.Z));

            return fallbackBox != null ? fallbackBox.Center : null;
        }

        private static BoundingBox3D BuildClusterBox(IList<ClashResult> results, BoundingBox3D itemBox, Point3D center, double offsetUnits, string boxMode)
        {
            if (itemBox == null && center == null)
                return null;

            if (string.Equals(boxMode, BoxModePoint, StringComparison.OrdinalIgnoreCase))
            {
                var points = results
                    .Where(result => result != null && result.Center != null)
                    .Select(result => result.Center)
                    .ToList();

                if (points.Count > 0)
                {
                    var minX = points.Min(point => point.X) - offsetUnits;
                    var minY = points.Min(point => point.Y) - offsetUnits;
                    var minZ = points.Min(point => point.Z) - offsetUnits;
                    var maxX = points.Max(point => point.X) + offsetUnits;
                    var maxY = points.Max(point => point.Y) + offsetUnits;
                    var maxZ = points.Max(point => point.Z) + offsetUnits;
                    return new BoundingBox3D(new Point3D(minX, minY, minZ), new Point3D(maxX, maxY, maxZ));
                }
            }

            return ExpandBox(itemBox, offsetUnits);
        }

        private static BoundingBox3D ExpandBox(BoundingBox3D box, double offsetUnits)
        {
            if (box == null)
                return null;

            var offset = Math.Max(offsetUnits, 0.1);
            return new BoundingBox3D(
                new Point3D(box.Min.X - offset, box.Min.Y - offset, box.Min.Z - offset),
                new Point3D(box.Max.X + offset, box.Max.Y + offset, box.Max.Z + offset));
        }

        /// <summary>
        /// Делает прозрачными только ближайших владельцев текущих clash-элементов.
        /// Без обхода потомков и без сканирования модели.
        /// </summary>
        public int ApplyClashRootContextTransparency()
        {
            LastFullBoxTransparencyStatus = "";
            LastTransparencyUiOutcome = PreviewManagerUiOutcome.None;
            var doc = Application.ActiveDocument;
            var preCapturedRoots = DiscardStaleDocumentStateIfChanged(doc);
            double trans = ContextTransparency;
            if (doc == null || trans <= 0)
            {
                LastFullBoxTransparencyStatus = doc == null ? "нет активного документа" : "уровень 0%";
                LastTransparencyUiOutcome = new PreviewManagerUiOutcome(
                    doc == null
                        ? PreviewManagerUiOutcomeKind.TransparencyNoActiveDocument
                        : PreviewManagerUiOutcomeKind.TransparencyZeroLevel);
                return 0;
            }

            if (_prevColoredItems == null || _prevColoredItems.Count == 0)
            {
                LastFullBoxTransparencyStatus = "clash items не найдены";
                LastTransparencyUiOutcome = new PreviewManagerUiOutcome(
                    PreviewManagerUiOutcomeKind.TransparencyClashItemsMissing);
                return 0;
            }

            return ApplyOwnerTransparency(doc, _prevColoredItems, _prevColoredItems, "владельцы A/B", preCapturedRoots);
        }

        /// <summary>Последний bbox коллизии.</summary>
        public BoundingBox3D LastExpandedBox { get; private set; }

        /// <summary>Последний центр коллизии (для маркера).</summary>
        public Point3D LastClashCenter { get; private set; }

        /// <summary>Убирает маркер.</summary>
        public void ClearMarkers()
        {
            ClashMarkerTool.Hide();
        }

        /// <summary>
        /// Drops native handles retained for the previous document without applying
        /// any changes to the newly active document.
        /// </summary>
        internal void ForgetOrRestoreForDocumentSwitch(Document activeDoc)
        {
            var isoOk = _pairIsolationDocument == null || ClearPairIsolationCore(false, null);
            var ovOk = RestoreOverridesForDocumentIdentity(activeDoc, false);
            ForgetDocumentState(isoOk, ovOk);
        }
        private bool RestoreOverridesForDocumentIdentity(Document doc, bool onlyIfDifferentDoc)
        {
            var colDoc = _documentIdentity?.Document;
            var trDoc = _transparencyDocumentIdentity?.Document;
            if ((_prevColoredItems == null && _prevTransparentItems == null) || (colDoc == null && trDoc == null) || (onlyIfDifferentDoc && (colDoc == null ||
                ReferenceEquals(colDoc, doc)) && (trDoc == null || ReferenceEquals(trDoc, doc)))) return true;
            var ovDoc = (!onlyIfDifferentDoc || (colDoc != null && !ReferenceEquals(colDoc, doc))) ? (colDoc ?? trDoc) : trDoc;
            var ovId = _documentIdentity != null && _transparencyDocumentIdentity != null && ReferenceEquals(colDoc,
                trDoc) ? _documentIdentity.Merge(_transparencyDocumentIdentity) : (ReferenceEquals(colDoc,
                ovDoc) ? _documentIdentity : _transparencyDocumentIdentity);
            if (PanelDocumentIdentity.TryResolveInactiveRoots(ovDoc, ovId, out var roots, out var stale)) return ResetOverridesCore(ovDoc, roots);
            if (!stale) return false;
            if (onlyIfDifferentDoc) ForgetDocumentState(false, true);
            return true;
        }
        public void ForgetDocumentState() => ForgetDocumentState(true, true);
        private void ForgetDocumentState(bool clearPairIsolation, bool clearOverrides = true)
        {
            if (clearOverrides)
            {
                _documentIdentity = null;
                _transparencyDocumentIdentity = null;
                _prevColoredItems = null;
                _prevTransparentItems = null;
                _origColors = null;
                _origTransparency = null;
            }
            _cameraDocumentIdentity = null; _originalViewpoint = null;
            if (clearPairIsolation) { _pairIsolationIdentity = null; ResetPairIsolationTracking(); }
            LastExpandedBox = null;
            LastClashCenter = null;
            LastStatus = string.Empty;
            LastUiOutcome = PreviewManagerUiOutcome.None;
            LastSuccess = false;
            LastFullBoxTransparencyStatus = string.Empty;
            LastTransparencyUiOutcome = PreviewManagerUiOutcome.None;
        }

        internal bool RestoreLoadedOverridesBeforeReset(Document doc, HashSet<ModelItem> rootSet)
        {
            if ((_pairIsolationDocument != null && doc != null && !ReferenceEquals(_pairIsolationDocument, doc) && !ClearPairIsolationCore(false,
                null)) || !RestoreOverridesForDocumentIdentity(doc, true)) return false;
            if ((_documentIdentity == null && _pairIsolationIdentity == null && _transparencyDocumentIdentity == null && _cameraDocumentIdentity == null) ||
                doc == null || rootSet == null) return true;
            if (!ActiveTryHasAnyRoot(doc, rootSet, out var hasAny)) return false;
            if (!hasAny)
            {
                ForgetDocumentState();
                return true;
            }
            var pairRestored = ClearPairIsolationCore(false, rootSet);
            var overridesRestored = ResetOverridesCore(doc, rootSet);
            return pairRestored && overridesRestored;
        }
        internal bool PreserveOrRestoreBeforeUiReset(Document doc, HashSet<ModelItem> rootSet, out bool previewMatches)
        {
            previewMatches = false;
            if ((_documentIdentity == null && _pairIsolationIdentity == null && _transparencyDocumentIdentity == null && _cameraDocumentIdentity == null) ||
                doc == null || rootSet == null) return false;
            if (!ActiveTryMatches(doc, rootSet, out previewMatches)) return true;
            return previewMatches || !RestoreLoadedOverridesBeforeReset(doc, rootSet);
        }
        private bool ActiveTryMatches(Document doc, HashSet<ModelItem> rootSet, out bool allMatch)
        {
            allMatch = false;
            var m1 = true;
            var m2 = true;
            var m3 = true;
            var m4 = true;
            if (_documentIdentity != null && !_documentIdentity.TryMatches(doc, rootSet, out m1)) return false;
            if (_pairIsolationIdentity != null && !_pairIsolationIdentity.TryMatches(doc, rootSet, out m2, requireExact: true)) return false;
            if (_transparencyDocumentIdentity != null && !_transparencyDocumentIdentity.TryMatches(doc, rootSet, out m3)) return false;
            var camOnly = _documentIdentity == null && _pairIsolationIdentity == null && _transparencyDocumentIdentity == null;
            if (camOnly && _cameraDocumentIdentity != null && !_cameraDocumentIdentity.TryMatches(doc, rootSet, out m4)) return false;
            allMatch = m1 && m2 && m3 && m4;
            return true;
        }
        private bool ActiveTryHasAnyRoot(Document doc, HashSet<ModelItem> rootSet, out bool hasAny)
        {
            hasAny = false;
            var h1 = false;
            var h2 = false;
            var h3 = false;
            var h4 = false;
            if (_documentIdentity != null && !_documentIdentity.TryHasAnyRoot(doc, rootSet, out h1)) return false;
            if (_pairIsolationIdentity != null && !_pairIsolationIdentity.TryHasAnyRoot(doc, rootSet, out h2)) return false;
            if (_transparencyDocumentIdentity != null && !_transparencyDocumentIdentity.TryHasAnyRoot(doc, rootSet, out h3)) return false;
            if (_cameraDocumentIdentity != null && !_cameraDocumentIdentity.TryHasAnyRoot(doc, rootSet, out h4)) return false;
            hasAny = h1 || h2 || h3 || h4;
            return true;
        }
        private bool EnsurePairIsolationCleared(HashSet<ModelItem> preCapturedRoots)
        {
            if (ClearPairIsolationCore(false, preCapturedRoots)) return true;
            LastStatus = "Не удалось восстановить предыдущий режим «Только пара»";
            LastUiOutcome = new PreviewManagerUiOutcome(PreviewManagerUiOutcomeKind.ClashPairRestoreFailed);
            LastSuccess = false;
            return false;
        }
        private bool EnsureOverridesReset(Document doc, HashSet<ModelItem> preCapturedRoots)
        {
            if (ResetOverridesCore(doc, preCapturedRoots)) return true;
            LastStatus = string.Empty;
            LastUiOutcome = PreviewManagerUiOutcome.None;
            LastSuccess = false;
            return false;
        }
        private void CaptureTransparencyIdentity(PanelDocumentIdentity clashIdentity)
        {
            if (_prevTransparentItems == null || _prevTransparentItems.Count == 0) return;
            var capDoc = clashIdentity?.Document ?? _transparencyDocumentIdentity?.Document;
            var ownId = capDoc != null ? PanelDocumentIdentity.Capture(capDoc, _prevTransparentItems, _transparencyDocumentIdentity ?? clashIdentity) : null;
            if (_transparencyDocumentIdentity != null && clashIdentity != null)
            {
                _transparencyDocumentIdentity = _transparencyDocumentIdentity.Merge(clashIdentity);
                if (ownId != null) _transparencyDocumentIdentity = _transparencyDocumentIdentity.Merge(ownId);
                return;
            }
            _transparencyDocumentIdentity = _transparencyDocumentIdentity ?? ownId ?? clashIdentity;
        }
        private bool HasAnyDocumentState() => _documentIdentity != null || _pairIsolationIdentity != null || _transparencyDocumentIdentity != null ||
            _cameraDocumentIdentity != null || _prevColoredItems != null || _prevTransparentItems != null || _origColors != null || _origTransparency != null ||
            _originalViewpoint != null || _pairIsolationDocument != null;
        private void ClearDocumentIdentityIfIdle()
        {
            if (_prevTransparentItems == null) _transparencyDocumentIdentity = null;
            if (_originalViewpoint == null) _cameraDocumentIdentity = null;
            if (_prevColoredItems == null) _documentIdentity = null;
            if (_pairIsolationDocument == null) _pairIsolationIdentity = null;
        }
        private bool FinishPairIsolationRestore(ModelItemCollection unverifiedHidden, ModelItemCollection unverifiedRevealed)
        {
            if (unverifiedHidden == null && unverifiedRevealed == null)
            {
                ResetPairIsolationTracking();
                ClearDocumentIdentityIfIdle();
                return true;
            }
            _pairIsolationHiddenBranches = unverifiedHidden;
            _pairIsolationRevealedPathItems = unverifiedRevealed;
            ClearDocumentIdentityIfIdle();
            return false;
        }
        private PanelDocumentIdentity CaptureLivePreviewIdentity(Document doc, ModelItemCollection items, HashSet<ModelItem> preCapturedRoots = null)
        {
            var identity = PanelDocumentIdentity.Capture(doc, items);
            if (identity != null && identity.Matches(doc, preCapturedRoots)) return identity;
            LastStatus = string.Empty;
            LastUiOutcome = PreviewManagerUiOutcome.None;
            LastSuccess = false;
            return null;
        }
        private HashSet<ModelItem> DiscardStaleDocumentStateIfChanged(Document doc)
        {
            var isoOk = _pairIsolationDocument == null || ReferenceEquals(_pairIsolationDocument, doc) || ClearPairIsolationCore(false, null);
            var ovOk = RestoreOverridesForDocumentIdentity(doc, true);
            var r = doc != null && HasAnyDocumentState() ? PanelDocumentIdentity.CaptureRootSet(doc) : null;
            if (doc != null && !TryGetLiveRestoreRootSet(doc, out _, out var lf, r) && !lf) ForgetDocumentState(isoOk, ovOk);
            return r;
        }
        private bool TryGetLiveRestoreRootSet(Document doc, out HashSet<ModelItem> partialRootSet, out bool lookupFailed,
            HashSet<ModelItem> preCapturedRoots = null)
        {
            partialRootSet = null;
            lookupFailed = false;
            if (!HasAnyDocumentState()) return doc != null;
            if (doc == null || (_documentIdentity == null && _pairIsolationIdentity == null && _transparencyDocumentIdentity == null &&
                _cameraDocumentIdentity == null)) return false;
            var rootSet = preCapturedRoots ?? PanelDocumentIdentity.CaptureRootSet(doc);
            if (rootSet == null || !ActiveTryMatches(doc, rootSet, out var allMatch))
            {
                lookupFailed = true;
                return false;
            }
            if (allMatch) return true;
            if (!ActiveTryHasAnyRoot(doc, rootSet, out var hasAny))
            {
                lookupFailed = true;
                return false;
            }
            if (!hasAny) return false;
            partialRootSet = rootSet;
            return true;
        }

        /// <summary>
        /// Прозрачность по выделенным в дереве: только владельцы на два уровня вверх.
        /// Возвращает количество обработанных владельцев.
        /// </summary>
        public int ApplyTransparencyToSelection()
        {
            var doc = Application.ActiveDocument;
            var preCapturedRoots = DiscardStaleDocumentStateIfChanged(doc);
            double trans = ContextTransparency;
            LastFullBoxTransparencyStatus = "";
            LastTransparencyUiOutcome = PreviewManagerUiOutcome.None;
            if (doc == null || trans <= 0)
            {
                LastFullBoxTransparencyStatus = doc == null ? "нет активного документа" : "уровень 0%";
                LastTransparencyUiOutcome = new PreviewManagerUiOutcome(
                    doc == null
                        ? PreviewManagerUiOutcomeKind.TransparencyNoActiveDocument
                        : PreviewManagerUiOutcomeKind.TransparencyZeroLevel);
                return 0;
            }

            var selection = doc.CurrentSelection.SelectedItems;
            if (selection.Count == 0) return 0;

            return ApplyOwnerTransparency(doc, selection, _prevColoredItems, "выделение", preCapturedRoots);
        }

        private int ApplyOwnerTransparency(Document doc, IEnumerable<ModelItem> sourceItems, IEnumerable<ModelItem> opaqueItems, string statusPrefix,
            HashSet<ModelItem> preCapturedRoots = null)
        {
            LastFullBoxTransparencyStatus = "";
            LastTransparencyUiOutcome = PreviewManagerUiOutcome.None;
            if (doc == null || sourceItems == null || ContextTransparency <= 0)
                return 0;

            if (!RestorePreviousTransparency(doc, preCapturedRoots)) return 0;

            var ownerItems = new ModelItemCollection();
            foreach (var item in sourceItems)
                AddUniqueItem(ownerItems, GetAncestorUp(item, 2) ?? item);

            if (ownerItems.Count == 0)
            {
                LastFullBoxTransparencyStatus = statusPrefix + ": владельцы не найдены";
                LastTransparencyUiOutcome = new PreviewManagerUiOutcome(
                    PreviewManagerUiOutcomeKind.TransparencyOwnersMissing);
                return 0;
            }

            var opaqueCollection = new ModelItemCollection();
            if (opaqueItems != null)
                foreach (var item in opaqueItems)
                    AddUniqueItem(opaqueCollection, item);

            _origTransparency = new Dictionary<ModelItem, double>();
            var affected = new ModelItemCollection();
            var transparencyFailureCount = 0;
            Exception firstTransparencyException = null;
            foreach (var item in ownerItems)
            {
                AddUniqueItem(affected, item);
                CaptureOriginalTransparency(_origTransparency, item, ref transparencyFailureCount, ref firstTransparencyException);
            }
            foreach (var item in opaqueCollection)
            {
                AddUniqueItem(affected, item);
                CaptureOriginalTransparency(_origTransparency, item, ref transparencyFailureCount, ref firstTransparencyException);
            }
            if (transparencyFailureCount > 0)
                Logger.Warn($"Failed to capture {transparencyFailureCount} original transparencies; first failure: {firstTransparencyException.Message}",
                    "ClashPreview");

            var ownerIdentity = PanelDocumentIdentity.Capture(doc, affected);
            if (ownerIdentity == null || !ownerIdentity.Matches(doc, preCapturedRoots))
                return 0;

            _transparencyDocumentIdentity = ownerIdentity;
            ApplyTransparencyOverrideInBatches(doc, ownerItems, ContextTransparency);
            if (opaqueCollection.Count > 0)
                ApplyTransparencyOverrideInBatches(doc, opaqueCollection, 0);

            _prevTransparentItems = affected;

            try { doc.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All); }
            catch (Exception ex) { Logger.Warn("Failed to redraw Clash transparency: " + ex.Message, "ClashPreview"); }

            LastFullBoxTransparencyStatus =
                $"{statusPrefix}: владельцев {ownerItems.Count}, текущих непрозрачных {opaqueCollection.Count}";
            LastTransparencyUiOutcome = new PreviewManagerUiOutcome(
                PreviewManagerUiOutcomeKind.TransparencyApplied,
                ownerItems.Count,
                opaqueCollection.Count);

            return ownerItems.Count;
        }

        /// <summary>Поднимается от элемента на заданное количество родительских уровней.</summary>
        private static ModelItem GetAncestorUp(ModelItem item, int levels)
        {
            if (item == null) return null;
            var current = item;
            for (var i = 0; i < levels && current.Parent != null; i++)
            {
                current = current.Parent;
            }

            return current;
        }

        private bool RestorePreviousTransparency(Document doc, HashSet<ModelItem> preCapturedRoots = null)
        {
            if (!RestoreOverridesForDocumentIdentity(doc, true)) return false;
            if (!TryGetLiveRestoreRootSet(doc, out var rootSet, out var lookupFailed, preCapturedRoots))
            {
                if (!lookupFailed) ForgetDocumentState(false, true);
                return !lookupFailed;
            }
            var unverifiedTransparent = PanelDocumentIdentity.PartitionForRestore(
                ref _prevTransparentItems,
                rootSet,
                _origTransparency,
                out var unverifiedTransparencies,
                _transparencyDocumentIdentity);
            if (_prevTransparentItems == null || _prevTransparentItems.Count == 0)
            {
                _prevTransparentItems = unverifiedTransparent;
                _origTransparency = unverifiedTransparencies;
                ClearDocumentIdentityIfIdle();
                return _prevTransparentItems == null;
            }

            if (_origTransparency != null)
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
                    Logger.Warn($"Failed to restore {transparencyFailureCount} original transparencies; first failure: {firstTransparencyException.Message}",
                        "ClashPreview");
            }
            else
            {
                try
                {
                    doc.Models.OverridePermanentTransparency(_prevTransparentItems, 0);
                }
                catch
                {
                    if (unverifiedTransparent !=
                        null) foreach (var u in unverifiedTransparent) if (!_prevTransparentItems.Contains(u)) _prevTransparentItems.Add(u);
                    throw;
                }
            }

            _prevTransparentItems = unverifiedTransparent;
            _origTransparency = unverifiedTransparencies;
            ClearDocumentIdentityIfIdle(); return _prevTransparentItems == null;
        }

        public void ClearPreviewTransparency()
        {
            RestorePreviousTransparency(Application.ActiveDocument);
        }

        private static void CaptureOriginalTransparency(Dictionary<ModelItem, double> target, ModelItem item,
            ref int transparencyFailureCount, ref Exception firstTransparencyException)
        {
            if (target == null || item == null || target.ContainsKey(item))
                return;

            try
            {
                target[item] = item.HasGeometry ? item.Geometry.PermanentTransparency : 0;
            }
            catch (Exception ex)
            {
                target[item] = 0;
                transparencyFailureCount++; if (firstTransparencyException == null) firstTransparencyException = ex;
            }
        }

        private static void ApplyTransparencyOverrideInBatches(Document doc, ModelItemCollection items, double transparency)
        {
            if (doc == null || items == null || items.Count == 0)
                return;

            var batch = new ModelItemCollection();
            foreach (var item in items)
            {
                if (item == null)
                    continue;

                batch.Add(item);
                if (batch.Count >= TransparencyBatchSize)
                {
                    doc.Models.OverridePermanentTransparency(batch, transparency);
                    batch = new ModelItemCollection();
                }
            }

            if (batch.Count > 0)
                doc.Models.OverridePermanentTransparency(batch, transparency);
        }
    }
}
