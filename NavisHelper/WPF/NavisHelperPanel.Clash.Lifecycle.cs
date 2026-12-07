using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Reflection;
using System.IO.Compression;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.VisualBasic;
using Path = System.IO.Path;
using NavisHelper.Core;
using NavisHelper.Interfaces;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using Autodesk.Navisworks.Api.ComApi;
using Autodesk.Navisworks.Api.Interop;
using WpfColor = System.Windows.Media.Color;
using NwApplication = Autodesk.Navisworks.Api.Application;
using NwColor = Autodesk.Navisworks.Api.Color;

using NavisHelper.Core.Localization;

namespace NavisHelper.WPF
{
    public partial class NavisHelperPanel : UserControl
    {
        private bool _localClashMutationRefreshPending;
        private bool _clashUiNeedsRefreshOnAttach;
        private Document _clashUiTrackedDocument;
        private Autodesk.Navisworks.Api.DocumentParts.DocumentModels _clashUiTrackedModels;
        private PanelDocumentIdentity _clashUiDocumentIdentity;

        private void AttachClashUiDocumentEvents()
        {
            if (_isTornDown || _isDisposed)
                return;

            try
            {
                if (!_clashApplicationEventsAttached)
                {
                    NwApplication.ActiveDocumentChanged += OnClashUiActiveDocumentChanged;
                    _clashApplicationEventsAttached = true;
                }

                var priorIdentity = _clashUiDocumentIdentity;
                var activeDoc = NwApplication.ActiveDocument;
                AttachClashUiDocumentSubscriptions(activeDoc);
                if (priorIdentity != null)
                {
                    if (IsClashUiDocumentStale(activeDoc, priorIdentity, out var staleRootSet, out var checkFailed))
                    {
                        ResetOrRefreshAfterStaleFileName(activeDoc, staleRootSet, allowSelRetry: true);
                        return;
                    }

                    if (checkFailed)
                    {
                        BeginInvokeForCurrentClashDocument(
                            () => HandleClashUiDocumentModelsChanged(2),
                            DispatcherPriority.Background);
                        return;
                    }
                }

                AttachClashUiTrackedDocument();
                AttachCurrentClashTestsDataChanged();
                if (_clashUiNeedsRefreshOnAttach)
                {
                    BeginInvokeForCurrentClashDocument(
                        () => ScheduleClashDataRefresh(_pendingClashDataRefreshReason ?? "panel reloaded"),
                        DispatcherPriority.Background);
                }
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to attach Clash UI document events: " + ex, "ClashUI");
            }
        }

        private void DetachClashUiDocumentEvents()
        {
            _clashDocumentGeneration++;
            if (_localClashMutationRefreshPending)
            {
                _localClashMutationRefreshPending = false;
                _clashContextMenuItem = null;
                _clashUiNeedsRefreshOnAttach = true;
            }
            try
            {
                if (_clashApplicationEventsAttached)
                {
                    NwApplication.ActiveDocumentChanged -= OnClashUiActiveDocumentChanged;
                    _clashApplicationEventsAttached = false;
                }

                DetachClashUiTrackedDocument();
                DetachCurrentClashTestsDataChanged();
                if (_clashDataChangedDebounceTimer != null)
                    _clashDataChangedDebounceTimer.Stop();
            }
            catch (Exception ex)
            {
                Logger.Warn("Failed to detach Clash UI document events: " + ex, "ClashUI");
            }
        }

        private void OnClashUiActiveDocumentChanged(object sender, EventArgs e) => DispatchClashUi(() => ApplyClashUiDocumentReset("active document changed"));

        // FileNameChanged may precede model swap during File > Open, or indicate Save As.
        private void OnClashUiDocumentFileNameChanged(object sender, EventArgs e)
        {
            DispatchClashUi(() =>
            {
                var doc = NwApplication.ActiveDocument; if (IsClashUiDocumentStale(doc, _clashUiDocumentIdentity, out var staleRootSet,
                    out _)) { ResetOrRefreshAfterStaleFileName(doc, staleRootSet,
                    true); return; } var expected = _clashUiDocumentIdentity; BeginInvokeForCurrentClashDocument(() =>
                {
                    var cur = NwApplication.ActiveDocument; if (IsClashUiDocumentStale(cur, expected, out var bgRoots,
                        out var retry)) { ResetOrRefreshAfterStaleFileName(cur, bgRoots,
                        false); return; } if (retry) { BeginInvokeForCurrentClashDocument(() => HandleClashUiDocumentModelsChanged(1),
                        DispatcherPriority.Background); return; } AttachClashUiTrackedDocument(refreshIfMissingOnly:
                        true); AttachCurrentClashTestsDataChanged();
                }, DispatcherPriority.Background);
            });
        }

        private void ResetOrRefreshAfterStaleFileName(Document doc, HashSet<ModelItem> rootSet, bool allowSelRetry = true)
        {
            if (rootSet != null && rootSet.Count > 0) ReconcileChangedDocumentUi(doc, rootSet, "document file name changed", allowSelRetry);
            else ApplyClashUiDocumentReset("document file name changed");
        }

        private void ReconcileChangedDocumentUi(Document doc, HashSet<ModelItem> rootSet, string reason, bool allowRetry)
        {
            RestoreSelectionOverrides(doc, rootSet, allowRetry);
            if (_clashUiDocumentIdentity != null && _clashUiDocumentIdentity.TryHasAnyRoot(doc, rootSet, out var anyOldRoot) && !anyOldRoot)
            {
                try
                {
                    SelectionPlaneTool.Hide();
                }
                catch (Exception ex)
                {
                    Logger.Warn("Failed to hide selection plane during document switch: " + ex, "ClashUI");
                }
            }
            PruneSelectionDocumentState(doc, rootSet);
            PruneColorHistoryForDocumentChange(doc, rootSet);
            if (_clashMgr != null && _clashMgr.PreserveOrRestoreBeforeUiReset(doc, rootSet, out var clashLive))
            {
                RefreshClashUiPreservingPreview(doc, rootSet, reason, updateIdentity: clashLive);
                if (!clashLive && allowRetry) BeginInvokeForCurrentClashDocument(() =>
                {
                    var cur = NwApplication.ActiveDocument; if (cur == null ||
                        cur.IsClear) return; var curRoots = PanelDocumentIdentity.CaptureRootSet(cur); if (curRoots == null ||
                        curRoots.Count == 0) return; if (_clashMgr != null && _clashMgr.PreserveOrRestoreBeforeUiReset(cur, curRoots,
                        out var live)) { if (live) RefreshClashUiPreservingPreview(cur, curRoots, reason,
                        updateIdentity: true); } else ApplyClashUiDocumentReset(reason, resetSelectionAndColor: false, clearSelectionMgr: false,
                        forgetClashMgr: false);
                }, DispatcherPriority.Background);
            }
            else ApplyClashUiDocumentReset(reason, resetSelectionAndColor: false, clearSelectionMgr: false, forgetClashMgr: false);
        }

        private void RestoreSelectionOverrides(Document doc, HashSet<ModelItem> rootSet, bool allowRetry)
        {
            if (_selMgr == null ||
                _selMgr.RestoreLoadedOverridesBeforeReset(doc, rootSet, onlyIfIdentityChanged: true) ||
                !allowRetry ||
                _isTornDown ||
                _isDisposed)
            {
                return;
            }

            Dispatcher?.BeginInvoke(new Action(() =>
            {
                if (_isTornDown || _isDisposed)
                    return;
                var cur = NwApplication.ActiveDocument;
                if (cur == null || cur.IsClear)
                {
                    _selMgr?.ForgetOrRestoreForDocumentSwitch(cur);
                    return;
                }
                var curRoots = PanelDocumentIdentity.CaptureRootSet(cur);
                if (curRoots != null)
                    _selMgr?.RestoreLoadedOverridesBeforeReset(cur, curRoots, onlyIfIdentityChanged: true);
            }), DispatcherPriority.Background);
        }

        private static bool IsClashUiDocumentStale(Document doc, PanelDocumentIdentity expected, out HashSet<ModelItem> rootSet, out bool checkFailed)
        {
            rootSet = null;
            checkFailed = false;
            if (doc == null || doc.IsClear) return true;
            if (expected == null) return false;
            rootSet = PanelDocumentIdentity.CaptureRootSet(doc);
            if (rootSet == null || !expected.TryMatches(doc, rootSet, out var matches, requireExact: true))
            {
                checkFailed = true;
                return false;
            }
            return !matches;
        }

        private void OnClashUiDocumentModelsChanged(object sender, EventArgs e) => DispatchClashUi(() => HandleClashUiDocumentModelsChanged(2));

        private void HandleClashUiDocumentModelsChanged(int retriesRemaining)
        {
            var doc = NwApplication.ActiveDocument;
            if (doc == null || doc.IsClear)
            {
                ApplyClashUiDocumentReset("document models changed");
                return;
            }

            var rootSet = PanelDocumentIdentity.CaptureRootSet(doc);
            if (rootSet == null)
            {
                if (retriesRemaining > 0)
                {
                    BeginInvokeForCurrentClashDocument(
                        () => HandleClashUiDocumentModelsChanged(retriesRemaining - 1),
                        DispatcherPriority.Background);
                }
                else
                {
                    ApplyClashUiDocumentReset("document models changed",
                        resetSelectionAndColor: false,
                        clearSelectionMgr: false,
                        forgetClashMgr: false);
                }
                return;
            }

            if (rootSet.Count == 0)
            {
                ApplyClashUiDocumentReset("document models changed");
                return;
            }

            var uiMatches = true;
            if (_clashUiDocumentIdentity != null &&
                !_clashUiDocumentIdentity.TryMatches(doc, rootSet, out uiMatches, requireExact: true))
            {
                if (retriesRemaining > 0)
                {
                    BeginInvokeForCurrentClashDocument(
                        () => HandleClashUiDocumentModelsChanged(retriesRemaining - 1),
                        DispatcherPriority.Background);
                }
                else
                {
                    ApplyClashUiDocumentReset("document models changed",
                        resetSelectionAndColor: false,
                        clearSelectionMgr: false,
                        forgetClashMgr: false);
                }
                return;
            }

            if (!uiMatches)
                ReconcileChangedDocumentUi(doc, rootSet, "document models changed", retriesRemaining > 0);
            else
            {
                RestoreSelectionOverrides(doc, rootSet, retriesRemaining > 0);
                _clashMgr?.PreserveOrRestoreBeforeUiReset(doc, rootSet, out _);
                PruneSelectionDocumentState(doc, rootSet);
                PruneColorHistoryForDocumentChange(doc, rootSet);
                _clashUiDocumentIdentity = PanelDocumentIdentity.FromRootSet(doc, rootSet);
                if (!_localClashMutationRefreshPending)
                    AttachCurrentClashTestsDataChanged();
                if (_clashUiNeedsRefreshOnAttach)
                    ScheduleClashDataRefresh(_pendingClashDataRefreshReason ?? "panel reloaded");
            }
        }

        private void RefreshClashUiPreservingPreview(
            Document doc,
            HashSet<ModelItem> rootSet,
            string reason,
            bool updateIdentity = true)
        {
            _clashDocumentGeneration++;
            if (_localClashMutationRefreshPending)
            {
                _localClashMutationRefreshPending = false;
                _clashContextMenuItem = null;
            }
            _clashUiNeedsRefreshOnAttach = true;
            if (updateIdentity)
                _clashUiDocumentIdentity = PanelDocumentIdentity.FromRootSet(doc, rootSet);
            BeginInvokeForCurrentClashDocument(
                () =>
                {
                    AttachCurrentClashTestsDataChanged();
                    ScheduleClashDataRefresh(reason);
                },
                DispatcherPriority.Background);
        }

        private void DispatchClashUi(Action action)
        {
            if (_isTornDown || _isDisposed)
                return;

            Action guarded = () =>
            {
                if (_isTornDown || _isDisposed)
                    return;
                action();
            };
            if (Dispatcher.CheckAccess())
                guarded();
            else
                Dispatcher.Invoke(guarded);
        }

        private void ApplyClashUiDocumentReset(string refreshReason, bool resetSelectionAndColor = true, bool clearSelectionMgr = true,
            bool forgetClashMgr = true)
        {
            _clashDocumentGeneration++;
            ResetClashUiForDocumentChange();
            _clashUiNeedsRefreshOnAttach = true;
            if (forgetClashMgr)
            {
                try
                {
                    _clashMgr?.ForgetOrRestoreForDocumentSwitch(NwApplication.ActiveDocument);
                }
                catch (Exception ex)
                {
                    Logger.Error("Failed to forget Clash preview state during document switch: " + ex.Message, "ClashUI");
                }
            }
            if (clearSelectionMgr)
            {
                try
                {
                    _selMgr?.ForgetOrRestoreForDocumentSwitch(NwApplication.ActiveDocument);
                }
                catch (Exception ex)
                {
                    Logger.Error("Failed to clear selection preview during switch: " + ex.Message, "ClashUI");
                }
                try
                {
                    SelectionPlaneTool.Hide();
                }
                catch (Exception ex)
                {
                    Logger.Warn("Failed to hide selection plane during document switch: " + ex, "ClashUI");
                }
            }
            if (resetSelectionAndColor)
            {
                try
                {
                    ForgetSelectionDocumentStateForDocumentChange();
                    ForgetColorHistoryForDocumentChange();
                }
                catch (Exception ex)
                {
                    Logger.Error("Failed to forget panel document state during switch: " + ex.Message, "ClashUI");
                }
            }
            AttachClashUiTrackedDocument(refreshIfMissingOnly: false);
            BeginInvokeForCurrentClashDocument(() =>
            {
                try { var cur = NwApplication.ActiveDocument; if (cur == null ||
                    cur.IsClear) { _clashMgr?.ForgetOrRestoreForDocumentSwitch(cur); _selMgr?
                    .ForgetOrRestoreForDocumentSwitch(cur); if (!resetSelectionAndColor) {
                    ForgetSelectionDocumentStateForDocumentChange(); ForgetColorHistoryForDocumentChange(); } } else { var curRoots =
                    PanelDocumentIdentity.CaptureRootSet(cur); if (curRoots != null) { _clashMgr?.PreserveOrRestoreBeforeUiReset(cur, curRoots, out _); _selMgr?
                    .RestoreLoadedOverridesBeforeReset(cur, curRoots,
                    onlyIfIdentityChanged: true); if (!resetSelectionAndColor) { PruneSelectionDocumentState(cur,
                    curRoots); PruneColorHistoryForDocumentChange(cur, curRoots); } } } } catch (Exception ex) { Logger.Warn(
                    "Failed background panel state reconcile: " + ex.Message,
                    "ClashUI"); } AttachClashUiTrackedDocument(refreshIfMissingOnly:
                    true); AttachCurrentClashTestsDataChanged(); ScheduleClashDataRefresh(refreshReason);
            }, DispatcherPriority.Background);
        }

        private void AttachClashUiDocumentSubscriptions(Document doc)
        {
            if (!ReferenceEquals(_clashUiTrackedDocument, doc))
            {
                DetachFileNameSubscription();
                _clashUiTrackedDocument = doc;
                if (_clashUiTrackedDocument != null)
                    _clashUiTrackedDocument.FileNameChanged += OnClashUiDocumentFileNameChanged;
            }

            var models = doc?.Models;
            if (!ReferenceEquals(_clashUiTrackedModels, models))
            {
                DetachModelsSubscription();
                _clashUiTrackedModels = models;
                if (_clashUiTrackedModels != null)
                    _clashUiTrackedModels.CollectionChanged += OnClashUiDocumentModelsChanged;
            }
        }

        private void AttachClashUiTrackedDocument(bool refreshIfMissingOnly = false)
        {
            var doc = NwApplication.ActiveDocument;
            AttachClashUiDocumentSubscriptions(doc);
            if (refreshIfMissingOnly && _clashUiDocumentIdentity != null && !_clashUiDocumentIdentity.IsEmpty && doc != null && !doc.IsClear)
                return;
            var captured = PanelDocumentIdentity.Capture(doc);
            _clashUiDocumentIdentity = captured ?? (doc == null || doc.IsClear ? null : _clashUiDocumentIdentity ??
                PanelDocumentIdentity.FromDocumentUnresolved(doc));
        }

        private void DetachClashUiTrackedDocument()
        {
            DetachFileNameSubscription();
            DetachModelsSubscription();
        }
        private void DetachFileNameSubscription()
        {
            if (_clashUiTrackedDocument == null) return;
            try
            {
                _clashUiTrackedDocument.FileNameChanged -= OnClashUiDocumentFileNameChanged;
            }
            catch (Exception ex)
            {
                Logger.Warn("Failed to detach Clash UI FileNameChanged: " + ex.Message, "ClashUI");
            }
            _clashUiTrackedDocument = null;
        }
        private void DetachModelsSubscription()
        {
            if (_clashUiTrackedModels == null) return;
            try
            {
                _clashUiTrackedModels.CollectionChanged -= OnClashUiDocumentModelsChanged;
            }
            catch (Exception ex)
            {
                Logger.Warn("Failed to detach Clash UI Models.CollectionChanged: " + ex.Message, "ClashUI");
            }
            _clashUiTrackedModels = null;
        }

        private void ResetClashUiForDocumentChange()
        {
            // Clear managed references first. Native wrappers from the outgoing
            // document may already be disposed when ActiveDocumentChanged fires.
            _clashGroupContentsRowObject = null;
            _clashGroupContentsResults = null;
            _pendingClashDataRefreshReason = null;
            _localClashMutationRefreshPending = false;
            _clashContextMenuItem = null;
            _activeClashTest = null;
            _allTestRows = new ClashTestRow[0];
            _loadedTests.Clear();
            _loadedResults.Clear();
            _clashVirtualGroupState.ClearAll();
            InvalidateClashTreeMatchCache();
            _clashGroupingSide = ClashGroupingSide.None;
            _clashGroupingPath = null;
            _clashGroupingLabel = null;

            try { DetachCurrentClashTestsDataChanged(); }
            catch (Exception ex) { Logger.Error("Failed to detach Clash events during document switch: " + ex.Message, "ClashUI"); }
            if (_clashDataChangedDebounceTimer != null)
                _clashDataChangedDebounceTimer.Stop();
            if (_clashPreviewDebounceTimer != null)
                _clashPreviewDebounceTimer.Stop();

            try { ClearClashPairIsolationForLifecycle(); }
            catch (Exception ex) { Logger.Error("Failed to clear Clash pair isolation during document switch: " + ex.Message, "ClashUI"); }
            try { ClashMarkerTool.Hide(); } catch (Exception ex) { Logger.Warn("Failed to hide Clash marker during document switch: " + ex, "ClashUI"); }

            _suppressClashTestSelectionChanged = true;
            _suppressClashResultSelectionChanged = true;
            _suppressClashTreeSelectionChanged = true;
            try
            {
                ResetPendingClashGroupingSelection();
                if (_testGrid != null)
                {
                    _testGrid.SelectedItems.Clear();
                    _testGrid.ItemsSource = null;
                }
                if (_clashGrid != null)
                {
                    _clashGrid.SelectedItems.Clear();
                    _clashGrid.ItemsSource = null;
                }
                _clashTreeA?.Items.Clear();
                _clashTreeB?.Items.Clear();
                if (_clashGroupContentsGrid != null)
                    _clashGroupContentsGrid.ItemsSource = null;
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to clear Clash controls during document switch: " + ex.Message, "ClashUI");
                try
                {
                    if (_testGrid != null) _testGrid.ItemsSource = null;
                }
                catch (Exception cleanupEx)
                {
                    Logger.Warn("Failed to clear test grid after document switch: " + cleanupEx, "ClashUI");
                }
                try
                {
                    if (_clashGrid != null) _clashGrid.ItemsSource = null;
                }
                catch (Exception cleanupEx)
                {
                    Logger.Warn("Failed to clear result grid after document switch: " + cleanupEx, "ClashUI");
                }
            }
            finally
            {
                _suppressClashTreeSelectionChanged = false;
                _suppressClashResultSelectionChanged = false;
                _suppressClashTestSelectionChanged = false;
            }

            if (_clashGroupContentsStatus != null)
                _clashGroupContentsStatus.Text = PanelUi("Panel_Clash_SelectResultOrGroup");
            if (_clashGroupingStatus != null)
                _clashGroupingStatus.Text = PanelUi("Panel_Clash_GroupingNone");
            UpdateClashTestCountFooter();
            UpdateClashResultCountFooter();
            UpdateClashGroupContentsCountFooter();
            try
            {
                SetClashGroupPanelVisible(false, save: false);
            }
            catch (Exception ex)
            {
                Logger.Warn("Failed to hide Clash group panel during document switch: " + ex, "ClashUI");
            }
            try
            {
                if (_clashSettingsToggle != null) _clashSettingsToggle.IsChecked = false;
            }
            catch (Exception ex)
            {
                Logger.Warn("Failed to reset Clash settings toggle during document switch: " + ex, "ClashUI");
            }
            try
            {
                SetGlobalStatusResource("Panel_Clash_DocumentChanged", Brushes.Gray);
            }
            catch (Exception ex)
            {
                Logger.Warn("Failed to refresh document change status: " + ex, "ClashUI");
            }
        }

        private void BeginInvokeForCurrentClashDocument(Action action, DispatcherPriority priority)
        {
            if (_isTornDown || _isDisposed)
                return;

            var generation = _clashDocumentGeneration;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_isTornDown || _isDisposed || generation != _clashDocumentGeneration)
                    return;
                action();
            }), priority);
        }

        private void AttachCurrentClashTestsDataChanged()
        {
            DetachCurrentClashTestsDataChanged();
            if (_isTornDown || _isDisposed)
                return;

            var doc = NwApplication.ActiveDocument;
            if (doc == null || doc.IsClear)
                return;

            try
            {
                var clash = doc.GetClash();
                var testsData = clash == null ? null : clash.TestsData;
                if (testsData == null)
                    return;

                testsData.Changed += OnClashTestsDataChanged;
                _clashEventDocument = doc;
                _clashEventTestsData = testsData;
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to attach Clash TestsData.Changed: " + ex, "ClashUI");
            }
        }

        private void DetachCurrentClashTestsDataChanged()
        {
            if (_clashEventTestsData != null)
            {
                try
                {
                    _clashEventTestsData.Changed -= OnClashTestsDataChanged;
                }
                catch (Exception ex)
                {
                    Logger.Warn("Failed to detach Clash TestsData.Changed: " + ex, "ClashUI");
                }
            }

            _clashEventTestsData = null;
            _clashEventDocument = null;
        }

        private void OnClashTestsDataChanged(object sender, SavedItemChangedEventArgs e)
        {
            if (_isTornDown || _isDisposed || _localClashMutationRefreshPending || !object.ReferenceEquals(sender, _clashEventTestsData))
                return;

            var action = e == null ? "changed" : e.Action.ToString();
            var reason = "tests data " + action;
            _pendingClashDataRefreshReason = reason;
            _clashUiNeedsRefreshOnAttach = true;
            BeginInvokeForCurrentClashDocument(() => ScheduleClashDataRefresh(reason), DispatcherPriority.Background);
        }

        private void ScheduleClashDataRefresh(string reason)
        {
            if (_testGrid == null || _clashGrid == null)
                return;

            _pendingClashDataRefreshReason = reason;
            _clashUiNeedsRefreshOnAttach = true;
            _clashDataRefreshGeneration = _clashDocumentGeneration;
            if (_clashDataChangedDebounceTimer == null)
            {
                _clashDataChangedDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
                _clashDataChangedDebounceTimer.Tick += (s, e) =>
                {
                    _clashDataChangedDebounceTimer.Stop();
                    if (_isTornDown || _isDisposed || _clashDataRefreshGeneration != _clashDocumentGeneration)
                        return;
                    RefreshClashDataFromDocumentPreservingState(_pendingClashDataRefreshReason);
                    _clashUiNeedsRefreshOnAttach = false;
                };
            }

            _clashDataChangedDebounceTimer.Stop();
            _clashDataChangedDebounceTimer.Start();
        }

        private void SetClashAssignedToPrompt()
        {
            try
            {
                var clashes = GetSelectedClashResults();
                var clash = clashes.FirstOrDefault();
                if (clash == null)
                {
                    MessageBox.Show(
                        PanelUi("Panel_Clash_SelectResultOrGroup"),
                        PanelUi("Panel_Clash_AssignedTo_Title"));
                    return;
                }

                var currentValue = TryGetClashAssignedTo(clash);
                var nextValue = Interaction.InputBox(
                    PanelUi("Panel_Clash_AssignedTo_Prompt"),
                    PanelUi("Panel_Clash_AssignedTo_Title"),
                    currentValue ?? string.Empty);
                if (string.IsNullOrWhiteSpace(nextValue)) return;
                nextValue = nextValue.Trim();
                var doc = NwApplication.ActiveDocument;
                var testsData = doc == null ? null : doc.GetClash()?.TestsData;
                if (testsData == null)
                    throw new InvalidOperationException(PanelUi("Panel_Clash_EngineUnavailable"));
                var selectedTests = CaptureSelectedClashTestSelections();
                if (!BeginLocalClashMutationRefresh())
                    return;
                try
                {
                    ClashWorkflowService.ApplyMetadata(testsData, clashes, nextValue, string.Empty);
                }
                catch
                {
                    CancelLocalClashMutationRefresh();
                    throw;
                }
                ScheduleLocalClashMutationRefresh(selectedTests, "Panel_Clash_AssignedTo_Saved_Format", nextValue, clashes.Count);
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to save Clash assignment: " + ex, "ClashUI");
                MessageBox.Show(
                    UiLocalizationService.Current.Format("Panel_Common_Error_Format", ex.Message),
                    PanelUi("Panel_Clash_AssignedTo_Title"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private List<ClashResult> GetSelectedClashResults()
        {
            var results = new List<ClashResult>();
            if (_clashGrid != null)
            {
                foreach (var row in _clashGrid.SelectedItems)
                    results.AddRange(GetClashResultsFromRow(row));
            }
            if (results.Count == 0)
                results.AddRange(GetClashResultsFromRow(_clashContextMenuItem ?? _clashGrid?.SelectedItem));
            return results.Where(item => item != null).Distinct().ToList();
        }

        private void SetSelectedClashStatus(ClashResultStatus status, bool testScope)
        {
            var doc = NwApplication.ActiveDocument;
            var testsData = doc == null ? null : doc.GetClash()?.TestsData;
            if (testsData == null)
                throw new InvalidOperationException(PanelUi("Panel_Clash_EngineUnavailable"));

            var results = testScope
                ? GetSelectedClashTests().SelectMany(test => ClashWorkflowService.EnumerateResults(test)).Distinct().ToList()
                : GetSelectedClashResults();
            if (results.Count == 0)
            {
                SetGlobalStatusResource("Panel_Clash_NoSelectedResults", Brushes.Orange);
                return;
            }
            var localizedStatus = UiLocalizedArgument.FromResource("Panel_Clash_Status_" + status);
            if (results.Count > 500 && MessageBox.Show(
                UiLocalizationService.Current.Format(
                    "Panel_Clash_BulkStatus_Message_Format",
                    UiLocalizedArgument.Resolve(
                        new object[] { results.Count, localizedStatus },
                        (resourceKey, arguments) => UiLocalizationService.Current.Format(resourceKey, arguments))),
                PanelUi("Panel_Clash_BulkStatus_Title"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            var selectedTests = CaptureSelectedClashTestSelections();
            if (!BeginLocalClashMutationRefresh())
                return;
            try
            {
                ClashWorkflowService.ApplyResultUpdates(testsData, results, status, string.Empty, string.Empty);
            }
            catch
            {
                CancelLocalClashMutationRefresh();
                throw;
            }
            ScheduleLocalClashMutationRefresh(selectedTests, "Panel_Clash_StatusUpdated_Format", localizedStatus, results.Count);
        }

        private void AddClashCommentPrompt()
        {
            var results = GetSelectedClashResults();
            if (results.Count == 0)
            {
                SetGlobalStatusResource("Panel_Clash_SelectResultsForComment", Brushes.Orange);
                return;
            }
            var comment = Interaction.InputBox(
                PanelUi("Panel_Clash_Comment_Prompt"),
                PanelUi("Panel_Clash_Comment_Title"),
                string.Empty);
            if (string.IsNullOrWhiteSpace(comment))
                return;
            var doc = NwApplication.ActiveDocument;
            var testsData = doc == null ? null : doc.GetClash()?.TestsData;
            if (testsData == null)
                throw new InvalidOperationException(PanelUi("Panel_Clash_EngineUnavailable"));
            var selectedTests = CaptureSelectedClashTestSelections();
            if (!BeginLocalClashMutationRefresh())
                return;
            try
            {
                ClashWorkflowService.ApplyMetadata(testsData, results, string.Empty, comment.Trim());
            }
            catch
            {
                CancelLocalClashMutationRefresh();
                throw;
            }
            ScheduleLocalClashMutationRefresh(selectedTests, "Panel_Clash_CommentAdded_Format", results.Count);
        }

        private void GroupSelectedClashResultsPrompt()
        {
            if (_localClashMutationRefreshPending)
            {
                SetGlobalStatusResource("Panel_Clash_WaitForRefresh", Brushes.Orange);
                return;
            }
            if (RejectClashInteractiveBusy("Group selected Clash results"))
                return;

            var tests = GetSelectedClashTests();
            var results = GetSelectedClashResults();
            if (tests.Count != 1 || results.Count == 0)
            {
                SetGlobalStatusResource("Panel_Clash_SelectOneTestAndResults", Brushes.Orange);
                return;
            }
            var name = Interaction.InputBox(
                PanelUi("Panel_Clash_GroupSelected_Prompt"),
                PanelUi("Panel_Clash_GroupSelected_Title"),
                PersistedModelNames.ClashGroupDefault);
            if (string.IsNullOrWhiteSpace(name))
                return;
            var doc = NwApplication.ActiveDocument;
            var testsData = doc == null ? null : doc.GetClash()?.TestsData;
            if (testsData == null)
                throw new InvalidOperationException(PanelUi("Panel_Clash_EngineUnavailable"));
            var existing = ClashGroupMutationService.FindGroup(tests[0], name.Trim());
            if (existing != null && MessageBox.Show(
                PanelUi("Panel_Clash_GroupSelected_Existing_Message"),
                PanelUi("Panel_Clash_GroupSelected_Title"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            var selectedTests = CaptureSelectedClashTestSelections();
            if (selectedTests.Count != 1)
                throw new InvalidOperationException(PanelUi("Panel_Clash_GroupSelected_TestChanged"));
            var selectedTestRow = _testGrid?.SelectedItem as ClashTestRow;
            if (selectedTestRow == null || selectedTestRow.TestIndex != selectedTests[0].TestIndex ||
                !string.Equals(selectedTestRow.Name ?? string.Empty, selectedTests[0].Name ?? string.Empty, StringComparison.OrdinalIgnoreCase) ||
                !object.ReferenceEquals(selectedTestRow.Test, tests[0]))
            {
                throw new InvalidOperationException(PanelUi("Panel_Clash_GroupSelected_TestChanged"));
            }

            var previousCursor = Mouse.OverrideCursor;
            var interactiveBusy = NavisHelper.Agent.AgentRuntime.BeginInteractiveOperation("Group selected Clash results");
            var ownsLocalRefresh = false;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                SetClashInteractiveControlsEnabled(false);
                SetGlobalStatusResource("Panel_Clash_GroupSelected_Busy", Brushes.Orange);
                SetGlobalBusy(true);
                PumpDispatcherOnce();

                var currentTestSelection = CaptureSelectedClashTestSelections();
                var currentTestRow = _testGrid?.SelectedItem as ClashTestRow;
                var currentResults = GetSelectedClashResults();
                if (currentTestSelection.Count != 1 ||
                    currentTestRow == null ||
                    currentTestRow.TestIndex != selectedTests[0].TestIndex ||
                    !string.Equals(currentTestRow.Name ?? string.Empty, selectedTests[0].Name ?? string.Empty, StringComparison.OrdinalIgnoreCase) ||
                    !object.ReferenceEquals(currentTestRow.Test, tests[0]) ||
                    currentResults.Count != results.Count ||
                    results.Any(result => !currentResults.Any(current => object.ReferenceEquals(current, result))))
                {
                    throw new InvalidOperationException(PanelUi("Panel_Clash_GroupSelected_SelectionChanged"));
                }

                if (!BeginLocalClashMutationRefresh())
                    return;
                ownsLocalRefresh = true;

                using (var transaction = doc.BeginTransaction("NavisHelper UI Clash Group"))
                {
                    var group = existing ?? ClashGroupMutationService.FindOrCreateGroup(testsData, tests[0], name.Trim());
                    ClashGroupMutationService.RebuildGroup(testsData, tests[0], group, results);
                    var groupedCount = EnumerateClashResults(group.Children).Count();
                    if (groupedCount != results.Count)
                        throw new InvalidOperationException(
                            UiLocalizationService.Current.Format(
                                "Panel_Clash_GroupSelected_CountMismatch_Format",
                                groupedCount,
                                results.Count));
                    transaction.Commit();
                }
            }
            catch (Exception ex)
            {
                if (ownsLocalRefresh && _localClashMutationRefreshPending)
                    CancelLocalClashMutationRefresh();
                Logger.Error("Failed to group selected Clash results: " + ex, "ClashUI");
                SetGlobalStatusResource("Panel_Clash_GroupSelected_Failed_Format", Brushes.Red, ex.Message);
                MessageBox.Show(
                    UiLocalizationService.Current.Format("Panel_Clash_GroupSelected_Failed_Format", ex.Message),
                    PanelUi("Panel_Clash_GroupSelected_Title"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }
            finally
            {
                _clashContextMenuItem = null;
                SetGlobalBusy(false);
                SetClashInteractiveControlsEnabled(true);
                Mouse.OverrideCursor = previousCursor;
                PanelCleanupGuard.Dispose(interactiveBusy, "interactive busy scope", "ClashUI");
            }

            ScheduleLocalClashMutationRefresh(
                selectedTests,
                "Panel_Clash_GroupSelected_Created_Format",
                name.Trim(),
                results.Count);
        }

        private void UngroupSelectedClashGroup()
        {
            UngroupSelectedClashGroups(null);
        }

        private void UngroupSelectedClashGroups(IList<ClashResultGridRow> explicitRows)
        {
            if (_localClashMutationRefreshPending)
            {
                SetGlobalStatusResource("Panel_Clash_WaitForRefresh", Brushes.Orange);
                return;
            }
            if (RejectClashInteractiveBusy("Ungroup selected Clash groups"))
                return;

            var tests = GetSelectedClashTests();
            var contextRow = _clashContextMenuItem as ClashResultGridRow;
            var selectedRows = explicitRows == null
                ? (_clashGrid == null
                    ? new List<ClashResultGridRow>()
                    : _clashGrid.SelectedItems.OfType<ClashResultGridRow>().ToList())
                : explicitRows.Where(row => row != null).Distinct().ToList();
            if (explicitRows == null && contextRow != null && !selectedRows.Contains(contextRow))
            {
                selectedRows.Clear();
                selectedRows.Add(contextRow);
            }
            else if (explicitRows == null && selectedRows.Count == 0 && contextRow != null)
                selectedRows.Add(contextRow);

            if (tests.Count != 1 || selectedRows.Count == 0)
            {
                SetGlobalStatusResource("Panel_Clash_SelectGroupsInOneTest", Brushes.Orange);
                return;
            }

            if (selectedRows.Any(row => row == null || !row.IsGroup))
            {
                var message = PanelUi("Panel_Clash_Ungroup_GroupsOnly");
                SetGlobalStatusResource("Panel_Clash_Ungroup_GroupsOnly", Brushes.Orange);
                MessageBox.Show(message, PanelUi("Panel_Clash_Ungroup_Title"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (selectedRows.Any(row => ResolvePersistentClashGroup(row) == null))
            {
                SetGlobalStatusResource("Panel_Clash_Ungroup_PersistedOnly", Brushes.Orange);
                return;
            }

            var previousCursor = Mouse.OverrideCursor;
            var interactiveBusy = NavisHelper.Agent.AgentRuntime.BeginInteractiveOperation("Ungroup selected Clash groups");
            var moved = 0;
            var ownsLocalRefresh = false;
            List<ClashTestSelection> selectedTests = null;
            List<ClashUngroupTarget> targets = null;
            ClashUngroupSelectionPlan plan = null;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                SetClashInteractiveControlsEnabled(false);
                SetGlobalStatusResource("Panel_Clash_Ungroup_Busy_Format", Brushes.Orange, selectedRows.Count);
                SetGlobalBusy(true);
                PumpDispatcherOnce();

                var doc = NwApplication.ActiveDocument;
                var testsData = doc == null ? null : doc.GetClash()?.TestsData;
                if (testsData == null)
                    throw new InvalidOperationException(PanelUi("Panel_Clash_EngineUnavailable"));

                selectedTests = CaptureSelectedClashTestSelections();
                if (selectedTests.Count != 1)
                    throw new InvalidOperationException(PanelUi("Panel_Clash_Ungroup_TestChanged"));
                var testSelection = selectedTests[0];
                var selectedTestRow = _testGrid?.SelectedItem as ClashTestRow;
                if (selectedTestRow == null || selectedTestRow.TestIndex != testSelection.TestIndex ||
                    !string.Equals(selectedTestRow.Name ?? string.Empty, testSelection.Name ?? string.Empty, StringComparison.OrdinalIgnoreCase) ||
                    !object.ReferenceEquals(selectedTestRow.Test, tests[0]))
                {
                    throw new InvalidOperationException(PanelUi("Panel_Clash_Ungroup_TestChanged"));
                }

                targets = BuildClashUngroupTargets(tests[0], selectedRows);
                plan = ClashUngroupSelectionPlanHelper.Build(targets.Select(target => target.Candidate));

                if (!BeginLocalClashMutationRefresh())
                    return;
                ownsLocalRefresh = true;

                using (var transaction = doc.BeginTransaction("NavisHelper UI Clash Ungroup"))
                {
                    foreach (var item in plan.Groups)
                    {
                        var target = targets.First(value => string.Equals(value.Candidate.GroupKey, item.GroupKey, StringComparison.Ordinal));
                        var movedForGroup = ClashGroupMutationService.UngroupGroup(testsData, tests[0], target.Group);
                        if (movedForGroup != item.ResultCount)
                            throw new InvalidOperationException(PanelUi("Panel_Clash_Ungroup_CountMismatch"));
                        moved += movedForGroup;
                        Autodesk.Navisworks.Api.GroupItem ignoredParent;
                        int ignoredIndex;
                        if (TryFindSavedItemLocation(tests[0], target.Group, out ignoredParent, out ignoredIndex))
                            throw new InvalidOperationException(PanelUi("Panel_Clash_Ungroup_Incomplete"));
                    }

                    transaction.Commit();
                }
            }
            catch (Exception ex)
            {
                if (ownsLocalRefresh && _localClashMutationRefreshPending)
                    CancelLocalClashMutationRefresh();
                Logger.Error("Failed to ungroup selected Clash groups: " + ex, "ClashUI");
                SetGlobalStatusResource("Panel_Clash_Ungroup_Failed_Format", Brushes.Red, ex.Message);
                MessageBox.Show(
                    UiLocalizationService.Current.Format("Panel_Clash_Ungroup_Failed_Format", ex.Message),
                    PanelUi("Panel_Clash_Ungroup_Title"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }
            finally
            {
                _clashContextMenuItem = null;
                SetGlobalBusy(false);
                SetClashInteractiveControlsEnabled(true);
                Mouse.OverrideCursor = previousCursor;
                PanelCleanupGuard.Dispose(interactiveBusy, "interactive busy scope", "ClashUI");
            }

            try
            {
                RemoveUngroupedVirtualClashGroups(targets, plan);
            }
            catch (Exception ex)
            {
                Logger.Error("Clash groups were ungrouped, but virtual cache cleanup failed: " + ex, "ClashUI");
            }

            ScheduleLocalClashMutationRefresh(
                selectedTests,
                "Panel_Clash_Ungroup_Completed_Format",
                plan.Groups.Count,
                moved);
        }

        private bool BeginLocalClashMutationRefresh()
        {
            if (_localClashMutationRefreshPending)
            {
                SetGlobalStatusResource("Panel_Clash_WaitForRefresh", Brushes.Orange);
                return false;
            }

            _localClashMutationRefreshPending = true;
            if (_clashDataChangedDebounceTimer != null)
                _clashDataChangedDebounceTimer.Stop();
            DetachCurrentClashTestsDataChanged();
            return true;
        }

        private void CancelLocalClashMutationRefresh()
        {
            _localClashMutationRefreshPending = false;
            AttachCurrentClashTestsDataChanged();
        }

        private void ScheduleLocalClashMutationRefresh(
            ICollection<ClashTestSelection> selectedTests,
            string successResourceKey,
            params object[] successArguments)
        {
            ScheduleLocalClashMutationRefresh(selectedTests, successResourceKey, Brushes.DarkGreen, successArguments);
        }

        private void ScheduleLocalClashMutationRefresh(
            ICollection<ClashTestSelection> selectedTests,
            string successResourceKey,
            Brush successColor,
            params object[] successArguments)
        {
            var scheduledDocumentGeneration = _clashDocumentGeneration;
            // The reload creates new result wrappers; keep the user's result by identity, as the preserving refresh does.
            var selectedClash = CaptureSelectedClashResult();
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (_isTornDown || _isDisposed || !IsLoaded || scheduledDocumentGeneration != _clashDocumentGeneration)
                            return;

                        LoadClashTestsCore(quiet: true);
                        _clashUiNeedsRefreshOnAttach = false;
                        RestoreClashTestSelectionByIdentity(selectedTests);
                        OnClashTestSelected();
                        if (selectedClash != null && _testGrid != null && _testGrid.SelectedItem != null)
                            RestoreClashResultSelection(selectedClash);
                        _clashContextMenuItem = null;
                        SetGlobalStatusResource(successResourceKey, successColor, successArguments);
                    }
                    catch (Exception ex)
                    {
                        if (!_isTornDown && !_isDisposed && IsLoaded)
                            AttachCurrentClashTestsDataChanged();
                        Logger.Error("Clash mutation committed but UI refresh failed: " + ex, "ClashUI");
                        SetGlobalStatusResource("Panel_Clash_RefreshFailedAfterMutation_Format", Brushes.Red, ex.Message);
                    }
                    finally
                    {
                        if (scheduledDocumentGeneration == _clashDocumentGeneration)
                        {
                            _clashContextMenuItem = null;
                            if (!_isTornDown && !_isDisposed && IsLoaded)
                                AttachCurrentClashTestsDataChanged();
                            _localClashMutationRefreshPending = false;
                        }
                    }
                }), DispatcherPriority.Background);
            }
            catch (Exception ex)
            {
                CancelLocalClashMutationRefresh();
                Logger.Error("Failed to schedule Clash UI refresh after committed mutation: " + ex, "ClashUI");
                SetGlobalStatusResource("Panel_Clash_RefreshScheduleFailed_Format", Brushes.Red, ex.Message);
            }
        }

        private List<ClashUngroupTarget> BuildClashUngroupTargets(
            ClashTest selectedTest,
            IList<ClashResultGridRow> selectedRows)
        {
            var targets = new List<ClashUngroupTarget>();
            var containers = new List<Autodesk.Navisworks.Api.GroupItem>();

            foreach (var row in selectedRows)
            {
                var group = ResolvePersistentClashGroup(row);

                if (group == null)
                    throw new InvalidOperationException(PanelUi("Panel_Clash_Ungroup_RowNotPersisted"));

                Autodesk.Navisworks.Api.GroupItem parent;
                int index;
                if (!TryFindSavedItemLocation(selectedTest, group, out parent, out index))
                    throw new InvalidOperationException(PanelUi("Panel_Clash_Ungroup_GroupOutsideTest"));

                var groupGuid = TryGetSavedItemGuid(group);
                var existing = targets.FirstOrDefault(target =>
                    object.ReferenceEquals(target.Group, group) ||
                    (groupGuid != Guid.Empty && target.GroupGuid != Guid.Empty && target.GroupGuid == groupGuid));
                var groupKey = existing == null ? "group:" + targets.Count.ToString(CultureInfo.InvariantCulture) : existing.Candidate.GroupKey;

                var parentIdentity = CreateSavedItemIdentity(parent);
                var containerIndex = containers.FindIndex(item => MatchesSavedItemIdentity(item, parentIdentity));
                if (containerIndex < 0)
                {
                    containers.Add(parent);
                    containerIndex = containers.Count - 1;
                }

                var candidate = new ClashUngroupSelectionCandidate
                {
                    GroupKey = groupKey,
                    ContainerKey = "container:" + containerIndex.ToString("D8", CultureInfo.InvariantCulture),
                    GroupIndex = index,
                    ResultCount = EnumerateClashResults(group.Children).Count(),
                };

                if (existing == null)
                {
                    targets.Add(new ClashUngroupTarget
                    {
                        Group = group,
                        GroupGuid = groupGuid,
                        Candidate = candidate,
                    });
                }
                else
                {
                    targets.Add(new ClashUngroupTarget
                    {
                        Group = existing.Group,
                        GroupGuid = existing.GroupGuid,
                        Candidate = candidate,
                    });
                }
            }

            return targets;
        }

        private ClashResultGroup ResolvePersistentClashGroup(ClashResultGridRow row)
        {
            if (row == null)
                return null;
            if (row.PersistentGroup != null)
                return row.PersistentGroup;
            if (!row.VirtualGroupId.HasValue)
                return null;

            return _virtualClashGroups
                .FirstOrDefault(item => item.Id == row.VirtualGroupId.Value)
                ?.PersistentGroup;
        }

        private void RemoveUngroupedVirtualClashGroups(
            IList<ClashUngroupTarget> targets,
            ClashUngroupSelectionPlan plan)
        {
            var removedTargets = plan.Groups
                .Select(item => targets.First(target => string.Equals(target.Candidate.GroupKey, item.GroupKey, StringComparison.Ordinal)))
                .ToList();

            foreach (var virtualGroup in _virtualClashGroups.ToList())
            {
                if (virtualGroup == null || virtualGroup.PersistentGroup == null)
                    continue;

                var shouldRemove = removedTargets.Any(target =>
                    object.ReferenceEquals(virtualGroup.PersistentGroup, target.Group) ||
                    (target.GroupGuid != Guid.Empty && TryGetSavedItemGuid(virtualGroup.PersistentGroup) == target.GroupGuid));
                if (shouldRemove)
                    _clashVirtualGroupState.RemoveGroup(virtualGroup);
            }

            SaveActiveClashGroupsToCache();
        }

        private sealed class ClashUngroupTarget
        {
            public ClashResultGroup Group { get; set; }
            public Guid GroupGuid { get; set; }
            public ClashUngroupSelectionCandidate Candidate { get; set; }
        }

        private void ToggleClashMarker()
        {
            try
            {
                if (_clashMgr.LastClashCenter == null)
                {
                    SetGlobalStatusResource("Panel_Clash_Marker_ShowResultFirst", Brushes.Orange);
                    return;
                }

                if (ClashMarkerTool.IsActive)
                {
                    ClashMarkerTool.Hide();
                    SetGlobalStatusResource("Panel_Clash_Marker_Hidden", Brushes.Gray);
                    return;
                }

                if (SelectionPlaneTool.IsActive)
                    SelectionPlaneTool.Hide();

                double radius = 10;
                if (_clashMarkerSizeText != null)
                {
                    var text = (_clashMarkerSizeText.Text ?? string.Empty).Trim();
                    var parsed =
                        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out radius) ||
                        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out radius);
                    if (!parsed || double.IsNaN(radius) || double.IsInfinity(radius))
                        radius = 10;
                }

                if (radius < 1) radius = 1;
                if (radius > 30) radius = 30;

                ClashMarkerTool.Show(_clashMgr.LastClashCenter, radius);
                if (ClashMarkerTool.LastError != null)
                {
                    SetGlobalStatusResource("Panel_Clash_Marker_Error_Format", Brushes.Red, ClashMarkerTool.LastError);
                    return;
                }

                SetGlobalStatusResource(
                    "Panel_Clash_Marker_Enabled_Format",
                    Brushes.DarkGreen,
                    _clashMgr.LastClashCenter.X,
                    _clashMgr.LastClashCenter.Y,
                    _clashMgr.LastClashCenter.Z,
                    radius);
            }
            catch (Exception ex)
            {
                Logger.Warn("Failed to toggle Clash marker: " + ex, "ClashUI");
                MessageBox.Show(
                    UiLocalizationService.Current.Format("Panel_Common_Error_Format", ex.Message),
                    PanelUi("Panel_Clash_Marker_Title"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void ToggleSelectionPlane()
        {
            try
            {
                if (SelectionPlaneTool.IsActive)
                {
                    SelectionPlaneTool.Hide();
                    SetGlobalStatusResource("Panel_Clash_Plane_Hidden", Brushes.Gray);
                    return;
                }

                if (ClashMarkerTool.IsActive)
                    ClashMarkerTool.Hide();

                if (!SelectionPlaneTool.ShowFromCurrentSelection())
                {
                    SetGlobalStatusResource("Panel_Clash_Plane_Error_Format", Brushes.Red, SelectionPlaneTool.LastError);
                    return;
                }

                SetGlobalStatusResource("Panel_Clash_Plane_Enabled_Format", Brushes.DarkGreen, SelectionPlaneTool.PlaneInfo);
            }
            catch (Exception ex)
            {
                Logger.Warn("Failed to toggle selection plane: " + ex, "ClashUI");
                MessageBox.Show(
                    UiLocalizationService.Current.Format("Panel_Common_Error_Format", ex.Message),
                    PanelUi("Panel_Clash_Plane_Title"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
    }
}
