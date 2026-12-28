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
using NavisHelper.Agent.Contracts;
using NavisHelper.Core;
using NavisHelper.Core.Localization;
using NavisHelper.Interfaces;
using NavisHelper.Agent.Services;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using Autodesk.Navisworks.Api.ComApi;
using Autodesk.Navisworks.Api.Interop;
using WpfColor = System.Windows.Media.Color;
using NwApplication = Autodesk.Navisworks.Api.Application;
using NwColor = Autodesk.Navisworks.Api.Color;

namespace NavisHelper.WPF
{
    public partial class NavisHelperPanel : UserControl
    {
        private void RunSelectedClashTests()
        {
            ApplySelectedClashTestOperation("run");
        }

        private void RunAllClashTests()
        {
            if (RejectClashInteractiveBusy("Clash Test: run all"))
                return;

            var doc = NwApplication.ActiveDocument;
            if (doc == null || doc.IsClear)
            {
                SetGlobalStatusResource("Panel_Common_NoActiveDocument", Brushes.Orange);
                return;
            }

            var clash = doc.GetClash();
            if (clash == null || clash.TestsData == null)
            {
                SetGlobalStatusResource("Panel_Clash_EngineUnavailable", Brushes.Orange);
                return;
            }

            var selectedTests = CaptureSelectedClashTestSelections();
            var selectedClash = CaptureSelectedClashResult();

            var tests = ClashApiCompat.GetClashTests(clash).ToList();
            if (tests.Count == 0)
            {
                SetGlobalStatusResource("Panel_Clash_RunAll_None", Brushes.Orange);
                return;
            }

            var affected = 0;
            var cancelled = false;
            var runWarnings = new List<string>();
            var interactiveBusy = NavisHelper.Agent.AgentRuntime.BeginInteractiveOperation("Clash Test: run all");
            Progress progress = null;
            ScreenUpdateSuppressor screenUpdates = null;
            try
            {
                SetClashInteractiveControlsEnabled(false);
                progress = NwApplication.BeginProgress(PanelUi("Panel_Clash_RunAll_Progress"));
                screenUpdates = ScreenUpdateSuppressor.TryDisable();
                for (var i = 0; i < tests.Count; i++)
                {
                    if (progress.IsCanceled)
                        break;

                    var test = tests[i];
                    if (test == null)
                        continue;

                    ClashRunPreservationService.RunTestPreservingReviewState(clash.TestsData, test, runWarnings);
                    affected++;
                    progress.Update((double)(i + 1) / tests.Count);
                }
                cancelled = progress.IsCanceled;
            }
            catch (Exception ex)
            {
                SetGlobalStatusResource("Panel_Clash_RunAll_Failed_Format", Brushes.Red, ex.Message);
                return;
            }
            finally
            {
                PanelCleanupGuard.Dispose(screenUpdates, "screen update suppressor", "ClashUI");
                if (progress != null)
                    PanelCleanupGuard.Run(NwApplication.EndProgress, "end Clash progress", "ClashUI");
                SetClashInteractiveControlsEnabled(true);
                PanelCleanupGuard.Dispose(interactiveBusy, "interactive busy scope", "ClashUI");
            }

            RefreshClashResultsAfterTestOperation(selectedTests, selectedClash, false);
            if (cancelled)
                SetGlobalStatusResource("Panel_Clash_RunAll_Cancelled_Format", Brushes.Orange, affected, tests.Count);
            else if (runWarnings.Count > 0)
                SetGlobalStatusResource("Panel_Clash_RunAll_CompletedWithWarning_Format", Brushes.DarkOrange, affected, tests.Count);
            else
                SetGlobalStatusResource("Panel_Clash_RunAll_Completed_Format", Brushes.DarkGreen, affected, tests.Count);
        }

        private List<ClashTest> GetSelectedClashTests()
        {
            var tests = new List<ClashTest>();
            if (_testGrid == null)
                return tests;

            foreach (var selected in _testGrid.SelectedItems)
            {
                if (selected == null)
                    continue;

                var row = selected as ClashTestRow;
                var test = row?.Test;
                if (test != null && !tests.Any(existing => object.ReferenceEquals(existing, test)))
                    tests.Add(test);
            }

            if (tests.Count == 0 && _testGrid.SelectedItem != null)
            {
                var row = _testGrid.SelectedItem as ClashTestRow;
                var test = row?.Test;
                if (test != null)
                    tests.Add(test);
            }

            return tests;
        }

        private void DeleteZeroClashTests()
        {
            if (RejectClashInteractiveBusy("Clash Test: delete zero"))
                return;

            if (_allTestRows == null || _allTestRows.Length == 0)
                LoadClashTests();

            var zeroRows = (_allTestRows ?? new ClashTestRow[0])
                .Where(row => row != null && row.Test != null && row.Total == 0)
                .ToList();
            if (zeroRows.Count == 0)
            {
                SetGlobalStatusResource("Panel_Clash_DeleteZero_None", Brushes.DarkGreen);
                return;
            }

            var safeZeroRows = zeroRows
                .Where(row => IsClashTestRunAtLeastOnce(row.Test))
                .ToList();
            var skippedUnrunRows = zeroRows
                .Where(row => !IsClashTestRunAtLeastOnce(row.Test))
                .ToList();

            if (safeZeroRows.Count == 0)
            {
                var skippedPreview = FormatClashTestPreview(skippedUnrunRows.Select(row => row.Name), skippedUnrunRows.Count);
                MessageBox.Show(
                    UiLocalizationService.Current.Format(
                        "Panel_Clash_DeleteZero_Unrun_Message_Format",
                        zeroRows.Count,
                        skippedPreview),
                    PanelUi("Panel_Clash_DeleteZero_Unrun_Title"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                SetGlobalStatusResource("Panel_Clash_DeleteZero_Unrun_Status", Brushes.Orange);
                return;
            }

            var preview = FormatClashTestPreview(safeZeroRows.Select(row => row.Name), safeZeroRows.Count);
            var skippedText = skippedUnrunRows.Count == 0
                ? string.Empty
                : UiLocalizationService.Current.Format(
                    "Panel_Clash_DeleteZero_Skipped_Format",
                    skippedUnrunRows.Count);
            var confirmedDocument = NwApplication.ActiveDocument;
            var confirm = MessageBox.Show(
                UiLocalizationService.Current.Format(
                    "Panel_Clash_DeleteZero_Confirm_Format",
                    safeZeroRows.Count,
                    preview,
                    skippedText),
                PanelUi("Panel_Clash_DeleteZero_Title"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes)
                return;

            var stillEmptyTests = KeepStillEmptyClashTests(confirmedDocument, safeZeroRows.Select(row => row.Test).ToList());
            var skippedChanged = safeZeroRows.Count - stillEmptyTests.Count;
            var deleted = stillEmptyTests.Count > 0 ? DeleteClashTests(stillEmptyTests) : 0;
            if (skippedChanged > 0 && deleted == stillEmptyTests.Count)
                SetGlobalStatusResource("Panel_Clash_DeleteZero_Changed_Format", Brushes.Orange, deleted, skippedChanged);
        }

        // Re-reads the confirmed document's tests and keeps only those that are still empty and have run.
        private List<ClashTest> KeepStillEmptyClashTests(Document confirmedDocument, IList<ClashTest> candidates)
        {
            var stillEmptyTests = new List<ClashTest>();
            var doc = NwApplication.ActiveDocument;
            if (doc == null || doc.IsClear || !ReferenceEquals(doc, confirmedDocument))
                return stillEmptyTests;

            var clash = doc.GetClash();
            if (clash == null || clash.TestsData == null)
                return stillEmptyTests;

            var candidateGuids = new HashSet<Guid>(candidates.Where(test => test != null).Select(test => test.Guid));
            foreach (var test in ClashApiCompat.GetClashTests(clash))
            {
                if (test == null || !candidateGuids.Contains(test.Guid))
                    continue;

                var total = 0;
                var nw = 0;
                var act = 0;
                var rev = 0;
                var appr = 0;
                var res = 0;
                AccumulateClashResultCounts(test.Children, ref total, ref nw, ref act, ref rev, ref appr, ref res);
                if (total == 0 && IsClashTestRunAtLeastOnce(test))
                    stillEmptyTests.Add(test);
            }

            return stillEmptyTests;
        }

        private static string FormatClashTestPreview(IEnumerable<string> names, int totalCount)
        {
            var previewNames = (names ?? Enumerable.Empty<string>())
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Take(10)
                .ToList();

            return previewNames.Count == 0
                ? string.Empty
                : "\n\n" + string.Join("\n", previewNames) + (totalCount > previewNames.Count ? "\n..." : string.Empty);
        }

        private static bool IsClashTestRunAtLeastOnce(ClashTest test)
        {
            if (test == null)
                return false;

            try
            {
                var lastRun = test.LastRun;
                return lastRun > new DateTime(2000, 1, 1) && lastRun < DateTime.Now.AddDays(1);
            }
            catch
            {
                return false;
            }
        }

        private int DeleteClashTests(IList<ClashTest> testsToDelete)
        {
            if (RejectClashInteractiveBusy("Clash Test: delete"))
                return 0;

            if (testsToDelete == null || testsToDelete.Count == 0)
            {
                SetGlobalStatusResource("Panel_Clash_Delete_None", Brushes.Orange);
                return 0;
            }

            var doc = NwApplication.ActiveDocument;
            if (doc == null || doc.IsClear)
            {
                SetGlobalStatusResource("Panel_Common_NoActiveDocument", Brushes.Orange);
                return 0;
            }

            var clash = doc.GetClash();
            if (clash == null || clash.TestsData == null)
            {
                SetGlobalStatusResource("Panel_Clash_EngineUnavailable", Brushes.Orange);
                return 0;
            }

            var affected = 0;
            var cancelled = false;
            var interactiveBusy = NavisHelper.Agent.AgentRuntime.BeginInteractiveOperation("Clash Test: delete");
            Progress progress = null;
            try
            {
                SetClashInteractiveControlsEnabled(false);
                progress = NwApplication.BeginProgress(PanelUi("Panel_Clash_Delete_Progress"));
                var locations = ResolveClashTestLocations(clash.TestsData, testsToDelete);
                var total = Math.Max(1, locations.Count);
                foreach (var group in locations.GroupBy(location => location.Parent))
                {
                    if (progress.IsCanceled)
                        break;

                    foreach (var location in group.OrderByDescending(item => item.Index))
                    {
                        if (progress.IsCanceled)
                            break;

                        RemoveClashTestAtLocation(clash.TestsData, location);
                        affected++;
                        progress.Update((double)affected / total);
                    }
                }
                cancelled = progress.IsCanceled;
            }
            finally
            {
                if (progress != null)
                    PanelCleanupGuard.Run(NwApplication.EndProgress, "end Clash progress", "ClashUI");
                SetClashInteractiveControlsEnabled(true);
                PanelCleanupGuard.Dispose(interactiveBusy, "interactive busy scope", "ClashUI");
            }

            foreach (var key in testsToDelete.Select(GetClashTestCacheKey).Where(key => !string.IsNullOrWhiteSpace(key)).ToList())
                _clashVirtualGroupState.RemoveCachedGroups(key);

            _activeClashTest = null;
            InvalidateClashTreeMatchCache();
            _loadedResults.Clear();
            _clashVirtualGroupState.ClearActiveGroups();
            LoadClashTests();
            if (cancelled)
                SetGlobalStatusResource("Panel_Clash_Delete_Cancelled_Format", Brushes.Orange, affected, testsToDelete.Count);
            else
                SetGlobalStatusResource("Panel_Clash_Delete_Completed_Format", Brushes.DarkGreen, affected);
            return affected;
        }

        private void ApplySelectedClashTestOperation(string operation)
        {
            string protocolReason = ClashOperationProtocolReason.For(operation);
            if (RejectClashInteractiveBusy(protocolReason))
                return;

            var selectedTests = GetSelectedClashTests();
            if (selectedTests.Count == 0)
            {
                SetGlobalStatusResource("Panel_Clash_SelectTest", Brushes.Orange);
                return;
            }

            var selectedTestIdentities = CaptureSelectedClashTestSelections();
            var selectedClash = CaptureSelectedClashResult();

            if (string.Equals(operation, "delete", StringComparison.OrdinalIgnoreCase))
            {
                var confirm = MessageBox.Show(
                    UiLocalizationService.Current.Format("Panel_Clash_DeleteSelected_Message_Format", selectedTests.Count),
                    PanelUi("Panel_Clash_DeleteSelected_Title"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.Yes)
                    return;

                DeleteClashTests(selectedTests);
                return;
            }

            if (string.Equals(operation, "reset", StringComparison.OrdinalIgnoreCase) &&
                MessageBox.Show(
                    UiLocalizationService.Current.Format("Panel_Clash_ResetSelected_Message_Format", selectedTests.Count),
                    PanelUi("Panel_Clash_ResetSelected_Title"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            var doc = NwApplication.ActiveDocument;
            if (doc == null || doc.IsClear)
            {
                SetGlobalStatusResource("Panel_Common_NoActiveDocument", Brushes.Orange);
                return;
            }

            var clash = doc.GetClash();
            if (clash == null || clash.TestsData == null)
            {
                SetGlobalStatusResource("Panel_Clash_EngineUnavailable", Brushes.Orange);
                return;
            }

            var affected = 0;
            var cancelled = false;
            var interactiveBusy =
                NavisHelper.Agent.AgentRuntime.BeginInteractiveOperation(protocolReason);
            var runWarnings = new List<string>();
            Progress operationProgress = null;
            ScreenUpdateSuppressor screenUpdates = null;
            try
            {
                SetClashInteractiveControlsEnabled(false);
                operationProgress = NwApplication.BeginProgress(
                    UiLocalizationService.Current.Format(
                        "Panel_Clash_Operation_Progress_Format",
                        OperationLabel(operation)));
                if (string.Equals(operation, "run", StringComparison.OrdinalIgnoreCase))
                    screenUpdates = ScreenUpdateSuppressor.TryDisable();

                for (var i = 0; i < selectedTests.Count; i++)
                {
                    if (operationProgress.IsCanceled)
                    {
                        cancelled = true;
                        break;
                    }

                    var test = selectedTests[i];
                    if (test == null)
                        continue;

                    switch (operation)
                    {
                        case "run":
                            ClashRunPreservationService.RunTestPreservingReviewState(clash.TestsData, test, runWarnings);
                            break;
                        case "reset":
                            clash.TestsData.TestsClearResults(test);
                            break;
                        case "compact":
                            clash.TestsData.TestsCompactTest(test);
                            break;
                        default:
                            throw new InvalidOperationException(
                                UiLocalizationService.Current.Format("Panel_Clash_UnknownOperation_Format", operation));
                    }

                    affected++;
                    operationProgress.Update((double)(i + 1) / selectedTests.Count);
                }
            }
            finally
            {
                PanelCleanupGuard.Dispose(screenUpdates, "screen update suppressor", "ClashUI");
                if (operationProgress != null)
                    PanelCleanupGuard.Run(NwApplication.EndProgress, "end Clash progress", "ClashUI");
                SetClashInteractiveControlsEnabled(true);
                PanelCleanupGuard.Dispose(interactiveBusy, "interactive busy scope", "ClashUI");
            }

            RefreshClashResultsAfterTestOperation(selectedTestIdentities, selectedClash, string.Equals(operation, "run", StringComparison.OrdinalIgnoreCase));
            if (cancelled && runWarnings.Count > 0)
            {
                SetGlobalStatusResource("Panel_Clash_Operation_Run_CancelledWithWarning_Format",
                    Brushes.DarkOrange, affected, selectedTests.Count);
            }
            else if (cancelled)
            {
                SetGlobalStatusResource(
                    "Panel_Clash_Operation_Cancelled_Format", Brushes.Orange, affected, selectedTests.Count);
            }
            else if (runWarnings.Count > 0 && string.Equals(operation, "run", StringComparison.OrdinalIgnoreCase))
            {
                SetGlobalStatusResource("Panel_Clash_Operation_Run_CompletedWithWarning_Format", Brushes.DarkOrange, affected);
            }
            else
            {
                SetGlobalStatusResource(
                    GetClashOperationCompletedResourceKey(operation),
                    Brushes.DarkGreen,
                    affected);
            }
        }

        private static string GetClashOperationCompletedResourceKey(string operation)
        {
            switch (operation)
            {
                case "run":
                    return "Panel_Clash_Operation_Run_Completed_Format";
                case "reset":
                    return "Panel_Clash_Operation_Reset_Completed_Format";
                case "compact":
                    return "Panel_Clash_Operation_Compact_Completed_Format";
                default:
                    return "Panel_Clash_Operation_Unknown_Completed_Format";
            }
        }

        private sealed class ClashResultSelection
        {
            public string Name { get; set; }
            public string ItemA { get; set; }
            public string ItemB { get; set; }
        }

        private sealed class ClashTestSelection
        {
            public int TestIndex { get; set; }
            public string Name { get; set; }
        }

        private ClashResultSelection CaptureSelectedClashResult()
        {
            try
            {
                dynamic row = _clashGrid?.SelectedItem;
                ClashResult result = row?.Result as ClashResult;
                if (result == null)
                    return null;

                return new ClashResultSelection
                {
                    Name = result.DisplayName ?? string.Empty,
                    ItemA = GetClashItemName(result.Selection1),
                    ItemB = GetClashItemName(result.Selection2),
                };
            }
            catch
            {
                return null;
            }
        }

        private void RefreshClashResultsAfterTestOperation(ICollection<ClashTestSelection> selectedTests, ClashResultSelection selectedClash, bool previewRestoredClash)
        {
            LoadClashTests();
            RestoreClashTestSelectionByIdentity(selectedTests);
            OnClashTestSelected();
            var restoredOriginalClash = RestoreClashResultSelection(selectedClash);

            if (previewRestoredClash && restoredOriginalClash && _clashGrid?.SelectedItem != null)
                PreviewSelectedClash();
        }

        private void RestoreClashTestSelection(ICollection<string> selectedTestNames)
        {
            if (_testGrid == null || selectedTestNames == null || selectedTestNames.Count == 0)
                return;

            var selectedNames = new HashSet<string>(selectedTestNames, StringComparer.OrdinalIgnoreCase);
            _suppressClashTestSelectionChanged = true;
            try
            {
                _testGrid.SelectedItems.Clear();

                ClashTestRow first = null;
                foreach (var item in _testGrid.Items)
                {
                    var row = item as ClashTestRow;
                    if (row == null || string.IsNullOrWhiteSpace(row.Name) || !selectedNames.Contains(row.Name))
                        continue;

                    _testGrid.SelectedItems.Add(row);
                    if (first == null)
                        first = row;
                }

                if (first == null)
                {
                    foreach (var item in _testGrid.Items)
                    {
                        first = item as ClashTestRow;
                        if (first != null)
                            break;
                    }
                }

                if (first != null)
                {
                    _testGrid.SelectedItem = first;
                    _testGrid.ScrollIntoView(first);
                }
            }
            finally
            {
                _suppressClashTestSelectionChanged = false;
            }
        }

        private void RestoreClashTestSelectionByIdentity(ICollection<ClashTestSelection> selectedTests)
        {
            if (_testGrid == null || selectedTests == null || selectedTests.Count == 0)
                return;

            _suppressClashTestSelectionChanged = true;
            try
            {
                _testGrid.SelectedItems.Clear();

                ClashTestRow first = null;
                foreach (var item in _testGrid.Items)
                {
                    var row = item as ClashTestRow;
                    if (row == null)
                        continue;

                    var matches = selectedTests.Any(selected =>
                        selected != null &&
                        selected.TestIndex == row.TestIndex &&
                        string.Equals(selected.Name ?? string.Empty, row.Name ?? string.Empty, StringComparison.OrdinalIgnoreCase));
                    if (!matches)
                        continue;

                    _testGrid.SelectedItems.Add(row);
                    if (first == null)
                        first = row;
                }

                if (first == null)
                {
                    RestoreClashTestSelection(selectedTests
                        .Select(selected => selected == null ? string.Empty : selected.Name)
                        .Where(name => !string.IsNullOrWhiteSpace(name))
                        .ToList());
                    return;
                }

                _testGrid.SelectedItem = first;
                _testGrid.ScrollIntoView(first);
            }
            finally
            {
                _suppressClashTestSelectionChanged = false;
            }
        }

        private static int _clashResultSelectionRowFailureLogged;

        private bool RestoreClashResultSelection(ClashResultSelection selectedClash)
        {
            if (_clashGrid == null || _clashGrid.Items.Count == 0)
                return false;

            object fallback = null;
            object exact = null;

            foreach (var item in _clashGrid.Items)
            {
                if (fallback == null)
                    fallback = item;

                if (selectedClash == null)
                    continue;

                try
                {
                    dynamic row = item;
                    ClashResult result = row.Result as ClashResult;
                    if (result == null)
                        continue;

                    var sameName = string.Equals(result.DisplayName ?? string.Empty, selectedClash.Name ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                    if (!sameName)
                        continue;

                    var sameA = string.Equals(GetClashItemName(result.Selection1), selectedClash.ItemA ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                    var sameB = string.Equals(GetClashItemName(result.Selection2), selectedClash.ItemB ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                    if (sameA && sameB)
                    {
                        exact = item;
                        break;
                    }

                    if (exact == null)
                        exact = item;
                }
                catch (Exception ex)
                {
                    // Later failures are not logged to avoid flooding the log.
                    if (Interlocked.Exchange(ref _clashResultSelectionRowFailureLogged, 1) == 0)
                        Logger.Warn("Could not inspect a clash result row while restoring selection: " + ex.Message, "ClashViewpoints");
                }
            }

            var target = exact ?? fallback;
            if (target != null)
            {
                _clashGrid.SelectedItem = target;
                _clashGrid.ScrollIntoView(target);
            }

            return exact != null;
        }

        private static List<ClashTestLocation> ResolveClashTestLocations(DocumentClashTests testsData, IEnumerable<ClashTest> tests)
        {
            if (testsData == null || testsData.Value == null || testsData.Value.TestsRoot == null)
                throw new InvalidOperationException(
                    UiLocalizationService.Current.GetString("Panel_Clash_TestsRootUnavailable"));

            var allLocations = EnumerateClashTestLocations(testsData.Value.TestsRoot).ToList();
            var resolved = new List<ClashTestLocation>();
            foreach (var test in tests ?? Enumerable.Empty<ClashTest>())
            {
                ClashTestLocation location;
                if (TryResolveClashTestLocation(allLocations, test, out location) &&
                    !resolved.Any(item => object.ReferenceEquals(item.Parent, location.Parent) && item.Index == location.Index))
                {
                    resolved.Add(location);
                }
            }

            if (resolved.Count == 0)
                throw new InvalidOperationException(
                    UiLocalizationService.Current.GetString("Panel_Clash_SelectedTestsNotFound"));

            return resolved;
        }

        private static int _clashTestLocationGuidFailureLogged;

        private static bool TryResolveClashTestLocation(IList<ClashTestLocation> locations, ClashTest target, out ClashTestLocation location)
        {
            location = null;
            if (locations == null || target == null)
                return false;

            location = locations.FirstOrDefault(candidate => object.ReferenceEquals(candidate.Test, target));
            if (location != null)
                return true;

            try
            {
                if (target.Guid != Guid.Empty)
                {
                    var guidMatches = locations
                        .Where(candidate => candidate.Test != null && candidate.Test.Guid == target.Guid)
                        .ToList();
                    if (guidMatches.Count == 1)
                    {
                        location = guidMatches[0];
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                // Later failures are not logged to avoid flooding the log.
                if (Interlocked.Exchange(ref _clashTestLocationGuidFailureLogged, 1) == 0)
                    Logger.Warn("Could not resolve a clash test location by GUID: " + ex.Message, "ClashViewpoints");
            }

            var name = target.DisplayName ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(name))
            {
                var nameMatches = locations
                    .Where(candidate => string.Equals(candidate.Test == null ? string.Empty : candidate.Test.DisplayName ?? string.Empty, name, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (nameMatches.Count == 1)
                {
                    location = nameMatches[0];
                    return true;
                }
            }

            return false;
        }

        private static IEnumerable<ClashTestLocation> EnumerateClashTestLocations(Autodesk.Navisworks.Api.GroupItem parent)
        {
            if (parent == null || parent.Children == null)
                yield break;

            for (var i = 0; i < parent.Children.Count; i++)
            {
                var child = parent.Children[i];
                var test = child as ClashTest;
                if (test != null)
                {
                    yield return new ClashTestLocation
                    {
                        Parent = parent,
                        Index = i,
                        Test = test
                    };
                    continue;
                }

                var childGroup = child as Autodesk.Navisworks.Api.GroupItem;
                if (childGroup == null)
                    continue;

                foreach (var nested in EnumerateClashTestLocations(childGroup))
                    yield return nested;
            }
        }

        private static void RemoveClashTestAtLocation(DocumentClashTests testsData, ClashTestLocation location)
        {
            if (testsData == null || testsData.Value == null || testsData.Value.TestsRoot == null || location == null || location.Parent == null)
                throw new InvalidOperationException(
                    UiLocalizationService.Current.GetString("Panel_Clash_TestsRootUnavailable"));

            Exception removeError;
            try
            {
                testsData.TestsRemoveAt(location.Parent, location.Index);
                return;
            }
            catch (Exception ex)
            {
                if (!object.ReferenceEquals(location.Parent, testsData.Value.TestsRoot))
                    throw;

                removeError = ex;
            }

            var oneArgumentRemove = testsData.GetType().GetMethod(
                "TestsRemoveAt",
                BindingFlags.Instance | BindingFlags.Public,
                null,
                new[] { typeof(int) },
                null);
            if (oneArgumentRemove == null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(removeError).Throw();

            oneArgumentRemove.Invoke(testsData, new object[] { location.Index });
        }

        private void RenameSelectedClashTest()
        {
            var selectedTests = GetSelectedClashTests();
            if (selectedTests.Count != 1)
            {
                SetGlobalStatusResource("Panel_Clash_Rename_OneTestOnly", Brushes.Orange);
                return;
            }

            var test = selectedTests[0];
            var currentName = test.DisplayName ?? string.Empty;
            var nextName = Interaction.InputBox(
                PanelUi("Panel_Clash_Rename_Prompt"),
                PanelUi("Panel_Clash_Rename_Title"),
                currentName);
            if (string.IsNullOrWhiteSpace(nextName) || string.Equals(currentName, nextName.Trim(), StringComparison.Ordinal))
                return;

            var doc = NwApplication.ActiveDocument;
            if (doc == null || doc.IsClear)
            {
                SetGlobalStatusResource("Panel_Common_NoActiveDocument", Brushes.Orange);
                return;
            }

            var clash = doc.GetClash();
            if (clash == null || clash.TestsData == null)
            {
                SetGlobalStatusResource("Panel_Clash_EngineUnavailable", Brushes.Orange);
                return;
            }

            clash.TestsData.TestsEditDisplayName(test, nextName.Trim());
            LoadClashTests();
            SetGlobalStatusResource("Panel_Clash_Rename_Completed", Brushes.DarkGreen);
        }

        private void CreateViewpointsForSelectedClashTests()
        {
            var selectedTests = GetSelectedClashTests();
            if (selectedTests.Count == 0)
            {
                SetGlobalStatusResource("Panel_Clash_SelectTest", Brushes.Orange);
                return;
            }

            var jobs = new List<ClashViewpointJob>();
            foreach (var test in selectedTests)
            {
                if (test == null)
                    continue;

                var folderName = NormalizeSavedItemName(test.DisplayName, "Clash Test");
                jobs.AddRange(BuildClashViewpointJobsForTest(test, folderName));
            }

            CreateClashViewpoints(jobs);
        }

        private static IEnumerable<ClashViewpointJob> BuildClashViewpointJobsForTest(ClashTest test, string folderName)
        {
            if (test == null || test.Children == null)
                yield break;

            foreach (var child in test.Children
                .Cast<SavedItem>()
                .OrderBy(item => item.DisplayName ?? string.Empty, NaturalStringComparer.Instance))
            {
                var result = child as ClashResult;
                if (result != null)
                {
                    yield return new ClashViewpointJob
                    {
                        FolderName = folderName,
                        Result = result,
                        DisplayName = result.DisplayName
                    };
                    continue;
                }

                var group = child as ClashResultGroup;
                if (group == null)
                    continue;

                var groupResults = EnumerateClashResults(group.Children)
                    .OrderBy(item => item.DisplayName ?? string.Empty, NaturalStringComparer.Instance)
                    .ToList();
                if (groupResults.Count == 0)
                    continue;

                yield return new ClashViewpointJob
                {
                    FolderName = folderName,
                    Result = groupResults.FirstOrDefault(),
                    Results = groupResults,
                    DisplayName = GetUserClashGroupName(group.DisplayName)
                };
            }
        }

        private void CreateViewpointsForSelectedClashResults()
        {
            var rows = GetSelectedClashResultRows();
            if (rows.Count == 0)
            {
                SetGlobalStatusResource("Panel_Clash_SelectResults", Brushes.Orange);
                return;
            }

            var selectedTest = _testGrid?.SelectedItem as ClashTestRow;
            var folderName = NormalizeSavedItemName(selectedTest?.Test?.DisplayName, "Clash Test");
            var jobs = new List<ClashViewpointJob>();
            foreach (var row in rows.OrderBy(row => row.Name ?? row.Result?.DisplayName ?? string.Empty, NaturalStringComparer.Instance))
            {
                var results = row.Results ?? (row.Result == null ? new List<ClashResult>() : new List<ClashResult> { row.Result });
                if (results.Count > 0)
                    jobs.Add(new ClashViewpointJob { FolderName = folderName, Result = results.FirstOrDefault(), Results = results, DisplayName = row.Name });
            }

            CreateClashViewpoints(jobs);
        }

        private sealed class ClashViewpointJob
        {
            public string FolderName { get; set; }
            public ClashResult Result { get; set; }
            public List<ClashResult> Results { get; set; }
            public string DisplayName { get; set; }
        }

        private sealed class ClashResultGridRowInfo
        {
            public string Name { get; set; }
            public ClashResult Result { get; set; }
            public List<ClashResult> Results { get; set; }
        }

        private List<ClashResultGridRowInfo> GetSelectedClashResultRows()
        {
            var rows = new List<ClashResultGridRowInfo>();
            if (_clashGrid == null)
                return rows;

            foreach (var selected in _clashGrid.SelectedItems)
                AddClashResultGridRow(rows, selected);

            if (rows.Count == 0)
                AddClashResultGridRow(rows, _clashContextMenuItem ?? _clashGrid.SelectedItem);

            return rows;
        }

        private static int _clashResultGridRowNameFailureLogged;

        private static void AddClashResultGridRow(ICollection<ClashResultGridRowInfo> rows, object rowObject)
        {
            if (rows == null || rowObject == null)
                return;

            try
            {
                var results = GetClashResultsFromRow(rowObject);
                if (results.Count == 0)
                    return;

                var first = results.First();
                if (rows.Any(existing => existing.Results != null && existing.Results.Any(result => object.ReferenceEquals(result, first))))
                    return;

                string name = null;
                try
                {
                    dynamic row = rowObject;
                    bool isGroup = row.IsGroup;
                    string groupName = row.GroupName as string;
                    name = isGroup && !string.IsNullOrWhiteSpace(groupName)
                        ? groupName
                        : row.Name as string;
                }
                catch (Exception ex)
                {
                    // Later failures are not logged to avoid flooding the log.
                    if (Interlocked.Exchange(ref _clashResultGridRowNameFailureLogged, 1) == 0)
                        Logger.Warn("Could not read a clash result grid row name: " + ex.Message, "ClashViewpoints");
                }

                rows.Add(new ClashResultGridRowInfo
                {
                    Name = name,
                    Result = first,
                    Results = results,
                });
            }
            catch (Exception ex)
            {
                Logger.Error("Could not read Clash grid row: " + ex, "ClashViewpoints");
            }
        }

        private static IEnumerable<ClashResult> EnumerateClashResults(IEnumerable<SavedItem> children)
        {
            if (children == null)
                yield break;

            foreach (var child in children)
            {
                var result = child as ClashResult;
                if (result != null)
                {
                    yield return result;
                    continue;
                }

                var group = child as Autodesk.Navisworks.Api.GroupItem;
                if (group == null)
                    continue;

                foreach (var nested in EnumerateClashResults(group.Children))
                    yield return nested;
            }
        }

        private void CreateClashViewpoints(IList<ClashViewpointJob> jobs)
        {
            if (RejectClashInteractiveBusy("Create Clash viewpoints"))
                return;

            if (_clashViewpointBatchBusy)
            {
                SetGlobalStatusResource("Panel_Clash_Viewpoints_AlreadyRunning", Brushes.Orange);
                Logger.Info("Ignored Clash VP batch start because another batch is already running.", "ClashViewpoints");
                return;
            }

            if (jobs == null || jobs.Count == 0)
            {
                SetGlobalStatusResource("Panel_Clash_Viewpoints_NoResults", Brushes.Orange);
                return;
            }

            var doc = NwApplication.ActiveDocument;
            if (doc == null || doc.IsClear)
            {
                SetGlobalStatusResource("Panel_Common_NoActiveDocument", Brushes.Orange);
                return;
            }

            SaveClashSettings();
            ApplyCurrentClashPreviewSettings(usePreviewTransparency: false);
            var originalViewpoint = doc.CurrentViewpoint == null ? null : doc.CurrentViewpoint.CreateCopy();
            var folderCache = new Dictionary<string, Autodesk.Navisworks.Api.FolderItem>(StringComparer.OrdinalIgnoreCase);

            var previousCursor = Mouse.OverrideCursor;
            Mouse.OverrideCursor = Cursors.Wait;
            _clashViewpointBatchBusy = true;
            var interactiveBusy = NavisHelper.Agent.AgentRuntime.BeginInteractiveOperation("Create Clash viewpoints");
            SetClashInteractiveControlsEnabled(false);
            SetGlobalStatusResource("Panel_Clash_Viewpoints_Progress_Format", Brushes.Orange, 0, jobs.Count);
            SetGlobalBusy(true);
            PumpDispatcherOnce();

            var created = 0;
            var failed = 0;
            var resetCreated = 0;
            var batchStopwatch = System.Diagnostics.Stopwatch.StartNew();
            long resetMs = 0;
            long previewMs = 0;
            long markerMs = 0;
            long saveMs = 0;
            long restoreMs = 0;
            var errorRecords = new List<ClashViewpointErrorRecord>();
            var createResetViewpoint = true;
            var createTwoViewpointsSetting = _clashDualViewpoints?.IsChecked == true;
            var drawMarkersSetting = _clashGroupMarkersForViewpoints?.IsChecked == true;
            var captureAppearanceEffective = true;
            Progress progress = null;
            try
            {
                progress = NwApplication.BeginProgress(PanelUi("Panel_Clash_Viewpoints_ProgressTitle"));
                resetMs += MeasureElapsedMilliseconds(() =>
                {
                    _clashMgr.ResetView();
                    if (originalViewpoint != null && doc.CurrentViewpoint != null)
                        doc.CurrentViewpoint.CopyFrom(originalViewpoint);
                });

                Logger.Info(
                    $"Start Clash VP batch: jobs={jobs.Count}; reset={createResetViewpoint}; two={createTwoViewpointsSetting}; markers={drawMarkersSetting}; captureAttrs=True; transparency=False; section={_clashUseSectionBox?.IsChecked == true}",
                    "ClashViewpoints");

                foreach (var folderName in jobs
                    .Where(job => job != null && !string.IsNullOrWhiteSpace(job.FolderName))
                    .Select(job => job.FolderName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(name => name, NaturalStringComparer.Instance))
                {
                    var folder = FindOrCreateSavedViewpointFolder(doc, folderName);
                    if (createResetViewpoint)
                    {
                        SetGlobalStatusResource("Panel_Clash_Viewpoints_Reset_Format", Brushes.Orange, folderName);
                        SetGlobalBusy(true);
                        PumpDispatcherOnce();
                        var resetName = MakeUniqueSavedViewpointName(
                            folder,
                            PersistedModelNames.ClashResetViewpoint);
                        resetMs += MeasureElapsedMilliseconds(() =>
                        {
                            SectionBoxHelper.Disable();
                            SavedViewpointAppearanceHelper.SaveCurrentResetViewpointAtStart(
                                doc, folder, SavedViewpointFolderPath.FromName(folder.DisplayName), resetName);
                        });
                        resetCreated++;
                    }
                    folderCache[folderName] = FindOrCreateSavedViewpointFolder(doc, folderName);
                }

                _clashMgr.UseFixedIsoView = true;
                for (var i = 0; i < jobs.Count; i++)
                {
                    if (progress.IsCanceled)
                        break;

                    var job = jobs[i];
                    var jobResults = job?.Results ?? (job?.Result == null ? new List<ClashResult>() : new List<ClashResult> { job.Result });
                    if (job == null || jobResults.Count == 0)
                        continue;

                    try
                    {
                        SetGlobalStatusResource("Panel_Clash_Viewpoints_ItemPreview_Format", Brushes.Orange, i + 1, jobs.Count);
                        SetGlobalBusy(true);
                        PumpDispatcherOnce();
                        previewMs += MeasureElapsedMilliseconds(() =>
                        {
                            ApplyCurrentClashPreviewSettings(usePreviewTransparency: false);
                            if (jobResults.Count > 1)
                                _clashMgr.ShowClashResults(jobResults, job.DisplayName);
                            else
                                _clashMgr.ShowClashResult(jobResults[0]);
                        });
                        if (!_clashMgr.LastSuccess)
                            throw new UiStatusResourceException(
                                PreviewManagerUiStatusMapper.ForClashPreview(
                                    _clashMgr.LastUiOutcome));

                        Autodesk.Navisworks.Api.FolderItem folder;
                        if (!folderCache.TryGetValue(job.FolderName, out folder))
                        {
                            folder = FindOrCreateSavedViewpointFolder(doc, job.FolderName);
                            folderCache[job.FolderName] = folder;
                        }

                        var baseName = NormalizeSavedItemName(job.DisplayName ?? jobResults[0].DisplayName, "Conflict");
                        var createTwoViewpoints = createTwoViewpointsSetting;
                        var firstName = createTwoViewpoints ? baseName + " (1)" : baseName;
                        var viewpointName = MakeUniqueSavedViewpointName(folder, firstName);
                        if (drawMarkersSetting)
                        {
                            SetGlobalStatusResource("Panel_Clash_Viewpoints_ItemMarkers_Format", Brushes.Orange, i + 1, jobs.Count);
                            SetGlobalBusy(true);
                            PumpDispatcherOnce();
                            markerMs += MeasureElapsedMilliseconds(() =>
                            {
                                UiStatusResourceDescriptor markerDebug;
                                ApplyClashCenterRedlines(doc, GetClashCentersForRedlines(jobResults, includeFallbackCenter: true), out markerDebug);
                            });
                        }
                        else
                        {
                            markerMs += MeasureElapsedMilliseconds(() => ClearActiveViewRedlines(doc));
                        }

                        SetGlobalStatusResource("Panel_Clash_Viewpoints_ItemSave_Format", Brushes.Orange, i + 1, jobs.Count);
                        SetGlobalBusy(true);
                        PumpDispatcherOnce();
                        saveMs += MeasureElapsedMilliseconds(() =>
                            SaveCurrentClashBatchViewpoint(doc, folder, job.FolderName, viewpointName, captureAppearanceEffective, drawMarkersSetting));
                        ClearActiveViewRedlines(doc);
                        created++;

                        if (createTwoViewpoints && _clashMgr.LastExpandedBox != null)
                        {
                            previewMs += MeasureElapsedMilliseconds(() =>
                            {
                                ViewpointCameraHelper.ApplyIsoOppositeViewToBox(doc, _clashMgr.LastExpandedBox, _clashMgr.LastClashCenter);
                                SectionBoxHelper.SetSectionBox(_clashMgr.LastExpandedBox);
                            });

                            var secondName = MakeUniqueSavedViewpointName(folder, baseName + " (2)");
                            if (drawMarkersSetting)
                            {
                                SetGlobalStatusResource("Panel_Clash_Viewpoints_ItemMarkersSecond_Format", Brushes.Orange, i + 1, jobs.Count);
                                SetGlobalBusy(true);
                                PumpDispatcherOnce();
                                markerMs += MeasureElapsedMilliseconds(() =>
                                {
                                    UiStatusResourceDescriptor markerDebug;
                                    ApplyClashCenterRedlines(doc, GetClashCentersForRedlines(jobResults, includeFallbackCenter: true), out markerDebug);
                                });
                            }
                            else
                            {
                                markerMs += MeasureElapsedMilliseconds(() => ClearActiveViewRedlines(doc));
                            }

                            SetGlobalStatusResource("Panel_Clash_Viewpoints_ItemSaveSecond_Format", Brushes.Orange, i + 1, jobs.Count);
                            SetGlobalBusy(true);
                            PumpDispatcherOnce();
                            saveMs += MeasureElapsedMilliseconds(() =>
                                SaveCurrentClashBatchViewpoint(doc, folder, job.FolderName, secondName, captureAppearanceEffective, drawMarkersSetting));
                            ClearActiveViewRedlines(doc);
                            created++;
                        }
                    }
                    catch (Exception ex)
                    {
                        ClearActiveViewRedlines(doc);
                        failed++;
                        var displayName =
                            job?.DisplayName ?? job?.Result?.DisplayName;
                        var structuredException = ex as UiStatusResourceException;
                        var errorRecord = structuredException == null
                            ? ClashViewpointErrorRecord.FromException(
                                i + 1,
                                jobs.Count,
                                displayName,
                                ex)
                            : ClashViewpointErrorRecord.FromExpectedFailure(
                                i + 1,
                                jobs.Count,
                                displayName,
                                structuredException.Descriptor);
                        if (errorRecords.Count < 5)
                            errorRecords.Add(errorRecord);

                        var errorDescriptor = errorRecord.ToStatusDescriptor();
                        Logger.Error(
                            FormatStatusForLog(errorDescriptor),
                            "ClashViewpoints");
                        SetGlobalStatusResource(
                            new UiStatusResourceDescriptor(
                                "Panel_Clash_Viewpoints_ItemError_Format",
                                errorDescriptor.AsLocalizedArgument()),
                            Brushes.Orange);
                    }

                    var ratio = (double)(i + 1) / jobs.Count;
                    progress.Update(ratio);
                    SetGlobalStatusResource("Panel_Clash_Viewpoints_Progress_Format", Brushes.Orange, i + 1, jobs.Count);
                    SetGlobalBusy(true);
                    PumpDispatcherOnce();
                }
            }
            finally
            {
                if (progress != null)
                    PanelCleanupGuard.Run(NwApplication.EndProgress, "end Clash viewpoints progress", "ClashUI");
                _clashMgr.UseFixedIsoView = false;
                try
                {
                    restoreMs += MeasureElapsedMilliseconds(() =>
                    {
                        _clashMgr.ResetView();
                        if (originalViewpoint != null && doc.CurrentViewpoint != null)
                            doc.CurrentViewpoint.CopyFrom(originalViewpoint);
                    });
                }
                catch (Exception ex)
                {
                    Logger.Error("Failed to restore view after Clash VP batch: " + ex, "ClashViewpoints");
                }

                _clashViewpointBatchBusy = false;
                Mouse.OverrideCursor = previousCursor;
                SetGlobalBusy(false);
                SetClashInteractiveControlsEnabled(true);
                PanelCleanupGuard.Dispose(interactiveBusy, "interactive busy scope", "ClashUI");
            }

            object errorSummary = string.Empty;
            if (errorRecords.Count > 0)
            {
                errorSummary = UiLocalizedArgument.FromResource(
                    "Panel_Clash_Viewpoints_FirstErrors_Format",
                    UiLocalizedArgument.Join(
                        " | ",
                        errorRecords.Select(record =>
                            (object)record.ToStatusDescriptor().AsLocalizedArgument())));
            }

            var completedDescriptor = new UiStatusResourceDescriptor(
                "Panel_Clash_Viewpoints_Completed_Format",
                created,
                failed,
                resetCreated,
                batchStopwatch.Elapsed.TotalSeconds,
                resetMs / 1000d,
                previewMs / 1000d,
                markerMs / 1000d,
                saveMs / 1000d,
                restoreMs / 1000d,
                errorSummary);
            Logger.Info(
                FormatStatusForLog(completedDescriptor),
                "ClashViewpoints");
            SetGlobalStatusResource(
                completedDescriptor,
                failed == 0 ? Brushes.DarkGreen : Brushes.Orange);
        }

        private static long MeasureElapsedMilliseconds(Action action)
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            action();
            stopwatch.Stop();
            return stopwatch.ElapsedMilliseconds;
        }

        private static string FormatElapsedHuman(TimeSpan elapsed)
        {
            if (elapsed.TotalMilliseconds < 1)
                return UiLocalizationService.Current.Format("Panel_Common_Seconds_Format", 0);

            if (elapsed.TotalHours >= 1)
                return UiLocalizationService.Current.Format(
                    "Panel_Common_HoursMinutesSeconds_Format",
                    (int)elapsed.TotalHours,
                    elapsed.Minutes,
                    elapsed.Seconds);

            if (elapsed.TotalMinutes >= 1)
                return UiLocalizationService.Current.Format(
                    "Panel_Common_MinutesSeconds_Format",
                    (int)elapsed.TotalMinutes,
                    elapsed.Seconds);

            return UiLocalizationService.Current.Format(
                "Panel_Common_Seconds_Format",
                Math.Max(0, elapsed.TotalSeconds));
        }

        private static SavedViewpoint SaveCurrentClashBatchViewpoint(
            Document doc,
            Autodesk.Navisworks.Api.FolderItem folder,
            string folderName,
            string viewpointName,
            bool captureAppearance,
            bool captureRedlines)
        {
            if (captureAppearance || captureRedlines)
            {
                return SavedViewpointAppearanceHelper.SaveCurrentViewWithAppearanceOverrides(
                    doc,
                    folder,
                    SavedViewpointFolderPath.FromName(folderName),
                    viewpointName,
                    captureAppearance,
                    captureAppearance);
            }

            return SavedViewpointAppearanceHelper.SaveCurrentViewpointOnly(doc, folder, viewpointName);
        }
    }
}
