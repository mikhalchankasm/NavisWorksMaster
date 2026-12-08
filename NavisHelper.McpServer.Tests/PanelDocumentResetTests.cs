using System.Text.RegularExpressions; using Xunit; namespace NavisHelper.McpServer.Tests; public sealed class PanelDocumentResetTests {
    [Fact] public void ClashLifecycleSubscribesToFileNameAndModelsChangedAndResetsDocumentState()
    {
        var source = Read("NavisHelper", "WPF", "NavisHelperPanel.Clash.Lifecycle.cs");
        var staleFn = Body(source, "private void ResetOrRefreshAfterStaleFileName(");
        var modelsBody = Body(source, "private void HandleClashUiDocumentModelsChanged(");
        var staleCheck = Body(source, "private static bool IsClashUiDocumentStale(");
        var restoreFn = Body(source, "private void RestoreSelectionOverrides(");
        var reconcileFn = Body(source, "private void ReconcileChangedDocumentUi(");
        Assert.Contains("ResetOrRefreshAfterStaleFileName(", Body(source, "private void OnClashUiDocumentFileNameChanged("), StringComparison.Ordinal);
        Assert.Matches(new Regex(@"OnClashUiDocumentModelsChanged\([^;]*HandleClashUiDocumentModelsChanged\("), source);
        Assert.Matches(new Regex(@"ReconcileChangedDocumentUi\(.*ApplyClashUiDocumentReset\(", RegexOptions.Singleline), staleFn);
        Assert.Matches(new Regex(
            @"ApplyClashUiDocumentReset\(""document models changed"",\s*resetSelectionAndColor:\s*false," +
            @"\s*clearSelectionMgr:\s*false,\s*forgetClashMgr:\s*false\)" +
            @".*if\s*\(\s*!uiMatches\s*\)\s*ReconcileChangedDocumentUi\(.*else\s*\{\s*RestoreSelectionOverrides\(",
            RegexOptions.Singleline), modelsBody);
        Assert.DoesNotContain(@"ApplyClashUiDocumentReset(""document models changed"", clearSelectionMgr:", modelsBody, StringComparison.Ordinal);
        Assert.Matches(new Regex(
            @"RestoreSelectionOverrides\(doc,\s*rootSet,\s*\w+\)" +
            @".*PreserveOrRestoreBeforeUiReset\(doc,\s*rootSet,\s*out\s+var\s+(\w+)\).*updateIdentity:\s*\1" +
            @".*!\1\s*&&\s*\w+\)\s*BeginInvokeForCurrentClashDocument\(.*clearSelectionMgr:\s*false,\s*forgetClashMgr:\s*false",
            RegexOptions.Singleline), reconcileFn);
        Assert.Matches(new Regex(
            @"RestoreLoadedOverridesBeforeReset\(doc,\s*rootSet,\s*onlyIfIdentityChanged:\s*true\)" +
            @".*Dispatcher\?\.BeginInvoke\(.*ForgetOrRestoreForDocumentSwitch\(cur\)",
            RegexOptions.Singleline), restoreFn);
        Assert.DoesNotContain("ForgetDocumentState(", restoreFn, StringComparison.Ordinal);
        Assert.Contains("ForgetOrRestoreForDocumentSwitch(", Body(source, "private void ApplyClashUiDocumentReset("), StringComparison.Ordinal);
        Assert.Contains("_clashMgr?.PreserveOrRestoreBeforeUiReset(cur, curRoots, out _);", Body(source, "private void ApplyClashUiDocumentReset("),
            StringComparison.Ordinal);
        Assert.Contains("PruneColorHistoryForDocumentChange(cur, curRoots);", Body(source, "private void ApplyClashUiDocumentReset("),
            StringComparison.Ordinal);
        Assert.DoesNotContain("SelectionPlaneTool.Hide()", Body(source, "private void ResetClashUiForDocumentChange("), StringComparison.Ordinal);
        foreach (var token in new[] { "FileNameChanged += OnClashUiDocumentFileNameChanged;", "CollectionChanged += OnClashUiDocumentModelsChanged;",
            "expected.TryMatches(", "RefreshClashUiPreservingPreview(", "_clashUiDocumentIdentity.TryMatches(", "PreserveOrRestoreBeforeUiReset(",
            "PruneSelectionDocumentState(", "PruneColorHistoryForDocumentChange(", "_clashMgr?.ForgetOrRestoreForDocumentSwitch(" }) Assert.Contains(token,
            source, StringComparison.Ordinal);
        Assert.Contains("requireExact: true", staleCheck, StringComparison.Ordinal);
        Assert.Contains("requireExact: true", modelsBody, StringComparison.Ordinal);
    }
    [Fact] public void PreviewManagersForgetStaleHandlesWithoutMutatingOtherModels()
    {
        var clash = Read("NavisHelper", "ClashPreviewManager.cs");
        var resetView = Body(clash, "public void ResetView(");
        var clearPair = Body(clash, "private bool ClearPairIsolationCore(");
        var applyPair = Body(clash, "private void ApplyPairIsolation(");
        foreach (var s in new[] { "if (identity != null && identity.Matches(doc, preCapturedRoots)) return identity;", "ClearDocumentIdentityIfIdle();",
            "if (_pairIsolationDocument == null) _pairIsolationIdentity = null;" }) Assert.Contains(s, clash, StringComparison.Ordinal);
        Assert.DoesNotContain("ActiveDocumentIdentity", clash, StringComparison.Ordinal);
        Assert.Contains("if (!EnsurePairIsolationCleared(preCapturedRoots)) return;", Body(clash, "public void ShowClashResults("), StringComparison.Ordinal);
        foreach (var m in new[] { "public void ShowClashResult(", "public void ShowClashResults(", "public int ApplyClashRootContextTransparency()",
            "public int ApplyTransparencyToSelection()" }) Assert.Contains("DiscardStaleDocumentStateIfChanged(doc", Body(clash, m), StringComparison.Ordinal);
        foreach (var m in new[] { "public void ShowClashResult(", "public void ShowClashResults(" })
        {
            var b = Body(clash, m);
            Assert.Matches(new Regex(
                @"CaptureLivePreviewIdentity\(.*EnsurePairIsolationCleared\(.*if\s*\(\s*!EnsureOverridesReset\(doc,\s*preCapturedRoots\)\s*\)\s*return;",
                RegexOptions.Singleline), b);
            Assert.Contains("CaptureOriginalViewpointIfNeeded(doc, preCapturedRoots, incomingIdentity);", b, StringComparison.Ordinal);
        }
        Assert.Matches(new Regex(@"TryHasAnyRoot\(doc,\s*\w+,\s*out\s+var\s+(\w+)\)\s*&&\s*!\1.*FromRootSet\(doc,\s*\w+\)", RegexOptions.Singleline),
            Body(clash, "private void CaptureOriginalViewpointIfNeeded("));
        Assert.Matches(new Regex(
            @"RestoreOverridesForDocumentIdentity\(doc,\s*true\).*!TryGetLiveRestoreRootSet\(doc.*ForgetDocumentState\(!inactiveIsoFailed,\s*inactiveOvOk\)",
            RegexOptions.Singleline), resetView);
        Assert.Contains("ForgetDocumentState(false, true);", Body(clash, "private bool RestoreOverridesForDocumentIdentity("), StringComparison.Ordinal);
        Assert.Contains("RestoreOverridesForDocumentIdentity(", Body(clash, "private bool ResetOverridesCore("), StringComparison.Ordinal);
        Assert.Contains("RestoreOverridesForDocumentIdentity(", Body(clash, "private bool RestorePreviousTransparency("), StringComparison.Ordinal);
        Assert.Contains("var overridesRestored = ResetOverridesCore(doc, rootSet);", Body(clash, "internal bool RestoreLoadedOverridesBeforeReset("),
            StringComparison.Ordinal);
        Assert.Contains("if (!RestorePreviousTransparency(doc, preCapturedRoots)) return 0;", Body(clash, "private int ApplyOwnerTransparency("),
            StringComparison.Ordinal);
        Assert.Contains("_transparencyDocumentIdentity = ownerIdentity;", Body(clash, "private int ApplyOwnerTransparency("), StringComparison.Ordinal);
        Assert.Contains("if (_prevTransparentItems == null) _transparencyDocumentIdentity = null;", Body(clash, "private void ClearDocumentIdentityIfIdle("),
            StringComparison.Ordinal);
        Assert.Contains("_transparencyDocumentIdentity.Merge(clashIdentity)", Body(clash, "private void CaptureTransparencyIdentity("),
            StringComparison.Ordinal);
        foreach (var m in new[] { "private bool ResetOverridesCore(", "private bool RestorePreviousTransparency(" })
        {
            var b = Body(clash, m);
            Assert.Contains("!TryGetLiveRestoreRootSet(", b, StringComparison.Ordinal);
            Assert.Matches(new Regex(
                @"PartitionForRestore\(\s*ref\s+_prevTransparentItems,\s*rootSet,\s*_origTransparency," +
                @"\s*out\s+(?:var\s+)?unverifiedTransparencies,\s*_transparencyDocumentIdentity\);",
                RegexOptions.Singleline),
                b);
            Assert.DoesNotContain("IsItemInRootSet(item", b, StringComparison.Ordinal);
            Assert.Contains("unverifiedTransparent", b, StringComparison.Ordinal);
        }
        Assert.Contains("_prevColoredItems = prevColored; throw;", Body(clash, "private bool ResetOverridesCore("), StringComparison.Ordinal);
        Assert.Contains("PartitionForRestore(ref _prevColoredItems, rootSet,", Body(clash, "private bool ResetOverridesCore("), StringComparison.Ordinal);
        Assert.DoesNotContain("doc == null ||", Body(clash, "private HashSet<ModelItem> DiscardStaleDocumentStateIfChanged("), StringComparison.Ordinal);
        Assert.Matches(new Regex(@"RestoreOverridesForDocumentIdentity\(doc,\s*true\).*if\s*\(\s*doc\s*!=\s*null\s*&&.*ForgetDocumentState\(isoOk,\s*ovOk\);",
            RegexOptions.Singleline), Body(clash, "private HashSet<ModelItem> DiscardStaleDocumentStateIfChanged("));
        Assert.Matches(new Regex(
            @"ActiveTryMatches\(doc,\s*rootSet,\s*out\s+previewMatches\)" +
            @".*return\s+previewMatches\s*\|\|\s*!RestoreLoadedOverridesBeforeReset\(doc,\s*rootSet\);",
            RegexOptions.Singleline), Body(clash, "internal bool PreserveOrRestoreBeforeUiReset("));
        Assert.Contains("_cameraDocumentIdentity != null", Body(clash, "private bool ActiveTryMatches("), StringComparison.Ordinal);
        Assert.Contains("requireExact: true", Body(clash, "private bool ActiveTryMatches("), StringComparison.Ordinal);
        Assert.Contains("_documentIdentity == null && _pairIsolationIdentity == null && _transparencyDocumentIdentity == null", Body(clash,
            "private bool ActiveTryMatches("), StringComparison.Ordinal);
        Assert.Contains("_cameraDocumentIdentity != null && !_cameraDocumentIdentity.TryHasAnyRoot", Body(clash, "private bool ActiveTryHasAnyRoot("),
            StringComparison.Ordinal);
        Assert.DoesNotContain("camOnly", Body(clash, "private bool ActiveTryHasAnyRoot("), StringComparison.Ordinal);
        Assert.Contains("LastStatus = string.Empty;", Body(clash, "private bool EnsureOverridesReset("), StringComparison.Ordinal);
        Assert.DoesNotContain("LastStatus = string.Empty;", Body(clash, "private PanelDocumentIdentity CaptureLivePreviewIdentity("),
            StringComparison.Ordinal);
        Assert.Matches(new Regex(
            @"if\s*\(\s*!restoreCamera\s*\)\s*\{\s*_originalViewpoint\s*=\s*null;\s*_cameraDocumentIdentity\s*=\s*null;\s*\}" +
            @".*!TryGetLiveRestoreRootSet\(doc.*LastSuccess\s*=\s*false;" +
            @".*var\s+isoOk\s*=\s*!inactiveIsoFailed\s*&&\s*ClearPairIsolationCore\(true,\s*preCapturedRoots\);" +
            @"\s*var\s+restored\s*=\s*ResetOverridesCore\(.*SectionBoxHelper\.Disable\(\);" +
            @".*if\s*\(\s*!isoOk\s*\|\|\s*!restored\s*\)\s*LastSuccess\s*=\s*false;.*CopyFrom\(_originalViewpoint\)",
            RegexOptions.Singleline), resetView);
        Assert.Contains("_cameraDocumentIdentity.TryHasAnyRoot(doc, camSet, out camOk)", resetView, StringComparison.Ordinal);
        Assert.Matches(new Regex(
            @"TryResolveInactiveRoots\(.*ResetPairIsolationTracking\(\);.*!TryGetLiveRestoreRootSet\(" +
            @".*PartitionForRestore<object>\(ref\s+hiddenBranches,\s*rootSet,\s*null,\s*out\s+_,\s*_pairIsolationIdentity\)" +
            @".*PartitionForRestore<object>\(ref\s+revealedPathItems,\s*rootSet,\s*null,\s*out\s+_,\s*_pairIsolationIdentity\)" +
            @".*FinishPairIsolationRestore\(",
            RegexOptions.Singleline), clearPair);
        Assert.Contains("if (lookupFailed && ReferenceEquals(isolationDocument, Application.ActiveDocument))", clearPair, StringComparison.Ordinal);
        Assert.Contains("PanelDocumentIdentity.FromRootSet(document,", applyPair, StringComparison.Ordinal);
        Assert.Contains("_pairIsolationIdentity =", applyPair, StringComparison.Ordinal);
        Assert.DoesNotContain("_documentIdentity =", applyPair, StringComparison.Ordinal);
        Assert.Contains("knownRoots[hiddenBranches[i]] = root;", applyPair, StringComparison.Ordinal);
        Assert.Contains("public bool ResetOverrides()", clash, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"RestoreOverridesForDocumentIdentity\(activeDoc,\s*false\).*ForgetDocumentState\(isoOk,\s*ovOk\);", RegexOptions.Singleline),
            Body(clash, "internal void ForgetOrRestoreForDocumentSwitch("));
        var sel = Read("NavisHelper", "SelectionPreviewManager.cs");
        var selRestore = Body(sel, "internal bool RestoreLoadedOverridesBeforeReset(");
        Assert.Contains("public bool ResetOverrides()", sel, StringComparison.Ordinal);
        Assert.Contains("LastStatus = string.Empty; LastUiOutcome = PreviewManagerUiOutcome.None; } LastSuccess = resetOk;", Body(sel,
            "public void ResetView("), StringComparison.Ordinal);
        Assert.DoesNotContain("!ReferenceEquals(doc, activeDoc)", Body(sel, "internal void ForgetOrRestoreForDocumentSwitch("), StringComparison.Ordinal);
        Assert.Contains("TryResolveInactiveRoots(", Body(sel, "internal void ForgetOrRestoreForDocumentSwitch("), StringComparison.Ordinal);
        Assert.Contains("TryResolveInactiveRoots(", Body(sel, "private bool ResetOverridesCore("), StringComparison.Ordinal);
        foreach (var s in new[] { "transparencyIdentity == null || !transparencyIdentity.Matches(doc)",
            "if (rootSet == null || !_transparencyDocumentIdentity.TryHasAnyRoot(doc, rootSet, out var hasAny)) return false;",
            "if (!hasAny) { ForgetDocumentState(false); return true; }" }) Assert.Contains(s, sel, StringComparison.Ordinal);
        Assert.Contains("PartitionForRestore(ref _prevTransparentItems, partialRootSet,", Body(sel, "private bool ResetOverridesCore("),
            StringComparison.Ordinal);
        Assert.Contains("ResetOverridesCore(doc, rootSet)", selRestore, StringComparison.Ordinal);
        Assert.Contains("ownerDoc != null && !ReferenceEquals(ownerDoc, doc)", selRestore, StringComparison.Ordinal);
        Assert.Contains("onlyIfIdentityChanged", selRestore, StringComparison.Ordinal);
        Assert.DoesNotContain("ResetOverrides()", selRestore, StringComparison.Ordinal);
        Assert.Contains("ShowSelectionCore(useCurrentSelectionAsAnchor, null)", Body(sel, "public void ShowSelection("), StringComparison.Ordinal);
        Assert.Contains("ShowSelectionCore(true, items)", Body(sel, "internal void ShowTableSelection("), StringComparison.Ordinal);
        foreach (var m in new[] { "private void ShowSelectionCore(", "public int ApplyFullBoxTransparency(",
            "public int ApplyTransparencyByFirstLevel(" }) Assert.Contains("if (!ResetOverridesCore(doc, null)) return", Body(sel, m),
            StringComparison.Ordinal);
        }
    [Fact] public void SelectionColorsAndIdentityGuardCrossDocumentReuse()
    {
        var selection = Read("NavisHelper", "WPF", "NavisHelperPanel.Selection.cs");
        var colors = Read("NavisHelper", "WPF", "NavisHelperPanel.Colors.cs");
        var identity = Read("NavisHelper", "Core", "PanelDocumentIdentity.cs");
        var checkRoots = Body(identity, "private bool CheckRoots(");
        Assert.DoesNotContain("_selectionSectionHistoryDocument", Read("NavisHelper", "WPF", "NavisHelperPanel.cs") + selection, StringComparison.Ordinal);
        foreach (var t in new[] { "if (slotIdentity == null) return;", "if (rootSet == null) return;", "if (!lookupFailed)", "if (lookupFailed) return;",
            "TryIsItemInRootSet(row.Item, rootSet, out var inRoot, _selectionSectionHistoryIdentity) && !inRoot", "if (nextId == null)",
            "RetainForRootSet(" }) Assert.Contains(t, selection, StringComparison.Ordinal);
        Assert.DoesNotContain("Capture(doc, selection)", Body(selection, "private void RememberSelectionSectionObjects("), StringComparison.Ordinal);
        foreach (var t in new[] { "if (savedSnapshot.Count == 0) savedSnapshot = null;", "PanelDocumentIdentity.CaptureRootSet(doc)",
            "entryIdentity.TryMatches(doc, rootSet", "SavedSelection = savedSnapshot" }) Assert.Contains(t, Body(colors, "public void AddColorHistory("),
            StringComparison.Ordinal);
        Assert.Matches(new Regex(@"TryMatches\(doc,\s*rootSet,\s*out\s+ok\).*if\s*\(\s*!ok\s*\).*return\s+false;.*CurrentSelection\.CopyFrom\(",
            RegexOptions.Singleline), Body(colors, "private bool SelectFromHistory("));
        Assert.Contains("TryMatches(doc, rootSet, out var matches)", Body(selection, "private bool MatchesSelectionSectionHistoryDocument("),
            StringComparison.Ordinal);
        foreach (var s in new[] {
            "Matches(Document doc, HashSet<ModelItem> rootSet = null, bool requireExact = false) => CheckRoots(doc, true, rootSet, out _, requireExact);",
            "HasAnyRoot(Document doc, HashSet<ModelItem> rootSet = null) => CheckRoots(doc, false, rootSet, out _);",
            "FromDocumentUnresolved(", "RetainForRootSet(", "_unverifiedItems", "IsStaleHandleException(" }) Assert.Contains(s, identity,
            StringComparison.Ordinal);
        Assert.Matches(new Regex(
            @"TryMatches\(Document\s+doc,\s*HashSet<ModelItem>\s+rootSet,\s*out\s+bool\s+matches,\s*bool\s+requireExact\s*=\s*false\)" +
            @"\s*\{\s*matches\s*=\s*CheckRoots\(doc,\s*true,\s*rootSet,\s*out\s+var\s+failed,\s*requireExact\);\s*return\s+!failed;\s*\}",
            RegexOptions.Singleline), identity);
        foreach (var s in new[] { "requireAll && !_hasUnresolvedItem && _roots.Count == 0", "rootSet.Contains(r) != requireAll",
            "requireExact && rootSet.Count != _roots.Count", "return !requireAll;", "checkFailed = true;", "return requireAll;",
            "foreach (var u in _unverifiedItems)" }) Assert.Contains(s, checkRoots, StringComparison.Ordinal);
        Assert.DoesNotContain("_roots.Count == 0) return rootSet.Count > 0;", checkRoots, StringComparison.Ordinal);
        Assert.Contains("ForgetDocumentState(!onlyIfIdentityChanged || anchorStale);", Read("NavisHelper", "SelectionPreviewManager.cs"),
            StringComparison.Ordinal);
    }
    [Fact]
    public void TeardownBlocksQueuedResubscriptionAndHiddenPanelDetectsFileOpenOnShow()
    {
        var panel = Read("NavisHelper", "WPF", "NavisHelperPanel.cs");
        var lifecycle = Read("NavisHelper", "WPF", "NavisHelperPanel.Clash.Lifecycle.cs");
        var teardown = Body(panel, "private void Teardown()");
        var dispose = Body(panel, "public void Dispose()");
        var attach = Body(lifecycle, "private void AttachClashUiDocumentEvents()");
        var detachEvents = Body(lifecycle, "private void DetachClashUiDocumentEvents()");
        var detachTracked = Body(lifecycle, "private void DetachClashUiTrackedDocument()");
        var beginInvoke = Body(lifecycle, "private void BeginInvokeForCurrentClashDocument(");
        var modelsChanged = Body(lifecycle, "private void HandleClashUiDocumentModelsChanged(");
        var applyReset = Body(lifecycle, "private void ApplyClashUiDocumentReset(");
        var refreshPreserving = Body(lifecycle, "private void RefreshClashUiPreservingPreview(");
        var onTestsDataChanged = Body(lifecycle, "private void OnClashTestsDataChanged(");
        var scheduleRefresh = Body(lifecycle, "private void ScheduleClashDataRefresh(");

        Assert.Contains("_isTornDown = true;", teardown, StringComparison.Ordinal);
        Assert.Contains("_clashDocumentGeneration++;", teardown, StringComparison.Ordinal);
        Assert.Matches(
            new Regex(@"try\s*\{\s*ClearClashPairIsolationForLifecycle\(\);\s*\}\s*catch", RegexOptions.Singleline),
            teardown);
        Assert.Contains("_clashUiDocumentIdentity = null;", dispose, StringComparison.Ordinal);
        Assert.DoesNotContain("_clashUiDocumentIdentity = null;", detachTracked, StringComparison.Ordinal);
        Assert.Contains("_isTornDown", beginInvoke, StringComparison.Ordinal);
        Assert.Contains("generation != _clashDocumentGeneration", beginInvoke, StringComparison.Ordinal);
        Assert.Contains("IsClashUiDocumentStale(", attach, StringComparison.Ordinal);
        Assert.Contains("ResetOrRefreshAfterStaleFileName(", attach, StringComparison.Ordinal);
        Assert.Contains("_localClashMutationRefreshPending = false;", detachEvents, StringComparison.Ordinal);
        Assert.Contains("_clashUiNeedsRefreshOnAttach = true;", detachEvents, StringComparison.Ordinal);
        Assert.Contains("_clashUiNeedsRefreshOnAttach = true;", applyReset, StringComparison.Ordinal);
        Assert.Contains("_clashUiNeedsRefreshOnAttach = true;", refreshPreserving, StringComparison.Ordinal);
        Assert.Contains("_clashUiNeedsRefreshOnAttach = true;", onTestsDataChanged, StringComparison.Ordinal);
        Assert.Contains("_clashUiNeedsRefreshOnAttach = true;", scheduleRefresh, StringComparison.Ordinal);
        Assert.Contains("_clashUiNeedsRefreshOnAttach", attach, StringComparison.Ordinal);
        Assert.DoesNotContain("_clashUiNeedsRefreshOnAttach = false;", attach, StringComparison.Ordinal);
        Assert.Contains("AttachCurrentClashTestsDataChanged();", modelsChanged, StringComparison.Ordinal);
        Assert.DoesNotContain("_clashUiNeedsRefreshOnAttach = false;", modelsChanged, StringComparison.Ordinal);
        Assert.Contains("_clashUiNeedsRefreshOnAttach = false;", scheduleRefresh, StringComparison.Ordinal);
    }

    [Fact]
    public void PanelCleanupGuard_ContinuesRemainingStepsAndPreservesPrimaryException()
    {
        var warnings = new List<string>();
        var secondRan = false;
        var throwingDisposable = new ThrowingDisposable("dispose boom");

        NavisHelper.Core.PanelCleanupGuard.Run(
            () => throw new InvalidOperationException("close boom"),
            "close command palette",
            "PanelUI",
            (msg, _) => warnings.Add(msg));
        NavisHelper.Core.PanelCleanupGuard.Dispose(
            throwingDisposable,
            "keyboard hook",
            "PanelUI",
            (msg, _) => warnings.Add(msg));
        secondRan = true;

        Assert.True(secondRan);
        Assert.Equal(2, warnings.Count);
        Assert.Contains("close command palette: close boom", warnings[0], StringComparison.Ordinal);
        Assert.Contains("dispose keyboard hook: dispose boom", warnings[1], StringComparison.Ordinal);

        var primary = Assert.Throws<InvalidOperationException>(new Action(() =>
        {
            try
            {
                throw new InvalidOperationException("primary error");
            }
            finally
            {
                NavisHelper.Core.PanelCleanupGuard.Dispose(
                    throwingDisposable,
                    "interactive busy scope",
                    "ClashUI",
                    (msg, _) => warnings.Add(msg));
            }
        }));
        Assert.Equal("primary error", primary.Message);
        Assert.Equal(3, warnings.Count);

        var primaryWithThrowingLogger = Assert.Throws<InvalidOperationException>(new Action(() =>
        {
            try
            {
                throw new InvalidOperationException("primary error 2");
            }
            finally
            {
                var ok = NavisHelper.Core.PanelCleanupGuard.Dispose(
                    throwingDisposable,
                    "interactive busy scope",
                    "ClashUI",
                    (_, _) => throw new InvalidOperationException("logger boom"));
                Assert.False(ok);
            }
        }));
        Assert.Equal("primary error 2", primaryWithThrowingLogger.Message);
    }

    [Fact]
    public void PanelTeardownAndFinallyBlocks_UseDefensiveCleanupGuards()
    {
        var panel = Read("NavisHelper", "WPF", "NavisHelperPanel.cs");
        var lifecycle = Read("NavisHelper", "WPF", "NavisHelperPanel.Clash.Lifecycle.cs");
        var closePalette = Body(panel, "private void CloseCommandPaletteForUnload()");
        var uninstallHotkeys = Body(panel, "private void UninstallGlobalHotkeys()");
        var installHotkeys = Body(panel, "private void InstallGlobalHotkeys()");
        var dispose = Body(panel, "public void Dispose()");

        Assert.Contains("PanelCleanupGuard.Run(window.Close,", closePalette, StringComparison.Ordinal);
        Assert.Contains("PanelCleanupGuard.Dispose(hook,", uninstallHotkeys, StringComparison.Ordinal);
        Assert.Contains("PanelCleanupGuard.Dispose(previousHook,", installHotkeys, StringComparison.Ordinal);
        Assert.Contains("PanelCleanupGuard.Dispose(hook,", installHotkeys, StringComparison.Ordinal);
        Assert.Contains("PanelCleanupGuard.Run(() => { _settingsTabBuilder?.Dispose(); },", dispose, StringComparison.Ordinal);
        Assert.Contains("PanelCleanupGuard.Run(() => { _fbxLevelExportSection?.Dispose(); },", dispose, StringComparison.Ordinal);
        Assert.Contains("PanelCleanupGuard.Dispose(_panelLocalizationBindings,", dispose, StringComparison.Ordinal);
        Assert.Contains("PanelCleanupGuard.Dispose(interactiveBusy,", lifecycle, StringComparison.Ordinal);

        var wpfRoot = Path.Combine(RepositoryPaths.Root, "NavisHelper", "WPF");
        foreach (var file in Directory.GetFiles(wpfRoot, "NavisHelperPanel*.cs"))
        {
            var source = File.ReadAllText(file);
            Assert.False(
                Regex.IsMatch(source, @"\binteractiveBusy\s*\??\.\s*Dispose\s*\("),
                Path.GetFileName(file) + " disposes an interactive busy scope without PanelCleanupGuard.");
        }

        // A throwing EndProgress/suppressor dispose must not skip the busy-scope release after it.
        // These calls only appear in cleanup paths, so any direct call (braced or not) is a regression.
        var operations = Read("NavisHelper", "WPF", "NavisHelperPanel.Clash.Operations.cs");
        Assert.DoesNotMatch(new Regex(@"\bNwApplication\s*\.\s*EndProgress\s*\(\s*\)\s*;"), operations);
        Assert.DoesNotMatch(new Regex(@"\bscreenUpdates\s*\??\.\s*Dispose\s*\("), operations);
    }

    [Fact]
    public void PanelCleanupGuard_WarningNamesTheExceptionType()
    {
        var warnings = new List<string>();
        NavisHelper.Core.PanelCleanupGuard.Run(
            () => throw new ObjectDisposedException("hook"),
            "uninstall keyboard hook",
            "PanelUI",
            (msg, _) => warnings.Add(msg));

        var warning = Assert.Single(warnings);
        Assert.Contains("[ObjectDisposedException]", warning, StringComparison.Ordinal);
    }

    private sealed class ThrowingDisposable : IDisposable
    {
        private readonly string _message;
        public ThrowingDisposable(string message) => _message = message;
        public void Dispose() => throw new InvalidOperationException(_message);
    }

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { RepositoryPaths.Root }.Concat(parts).ToArray()));
    private static string Body(string source, string signature)
    {
        var s = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(s >= 0, $"Missing: {signature}");
        var b = source.IndexOf('{', s);
        for (int i = b, d = 0; i < source.Length; i++)
        {
            if (source[i] == '{') d++;
            if (source[i] == '}' && --d == 0) return source.Substring(s, i - s + 1);
        }
        throw new InvalidOperationException(signature);
    }
    }
