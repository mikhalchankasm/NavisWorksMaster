using System;
using System.Linq;
using Autodesk.Navisworks.Api.ComApi;
using NavisHelper.Core.Import;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;

namespace NavisHelper.Agent.Host
{
    internal sealed partial class AgentHostService
    {
        private CommandRouter CreateCommandRouter()
        {
            var router = new CommandRouter();

            router.Register<AnimatorCreateRequest>(HostCommandNames.AnimatorCreateScene, true,
                DeserializePayload<AnimatorCreateRequest>, AnimatorCreateHandler.Execute);

            router.Register<AnimatorScenesRequest>(HostCommandNames.AnimatorListScenes, true,
                DeserializePayload<AnimatorScenesRequest>, AnimatorSceneReader.List);

            router.Register<AnimatorPlayRequest>(HostCommandNames.AnimatorPlayScene, true,
                DeserializePayload<AnimatorPlayRequest>, AnimatorPlayHandler.Execute);

            router.Register<QuantificationRequest>(HostCommandNames.QuantificationListItems, true,
                DeserializePayload<QuantificationRequest>, QuantificationRoute.List);

            router.Register<TimelinerListRequest>(HostCommandNames.TimelinerListTasks, true,
                DeserializePayload<TimelinerListRequest>, TimelinerRoute.List);
            router.Register<TimelinerExportRequest>(HostCommandNames.TimelinerExportCsv, true,
                DeserializePayload<TimelinerExportRequest>, TimelinerRoute.Export);
            router.Register<TimelinerAnimationRequest>(HostCommandNames.TimelinerBindAnimation, true,
                DeserializePayload<TimelinerAnimationRequest>, TimelinerAnimationHandler.Execute);
            router.Register<TimelinerSimulationRequest>(HostCommandNames.TimelinerSimulateAnimation, true,
                DeserializePayload<TimelinerSimulationRequest>, TimelinerSimulationHandler.Execute);

            router.Register<PrintCurrentViewRequest>(HostCommandNames.PrintCurrentView, true,
                DeserializePayload<PrintCurrentViewRequest>, PrintCurrentViewRoute.Execute);

            router.Register<CustomPropertiesSetRequest>(
                HostCommandNames.CustomPropertiesSet,
                true,
                CustomPropertiesSetBatch.Parse,
                CustomPropertiesSetRoute.Execute);

            router.Register<HostStatusRequest>(
                HostCommandNames.HostStatus,
                false,
                payloadToken => new HostStatusRequest(),
                (document, request) => BuildHostStatus(document));

            router.Register<FindRootItemsByNameRequest>(
            HostCommandNames.FindRootItemsByName,
            true,
            DeserializePayload<FindRootItemsByNameRequest>,
            (document, request) => _searchService.FindRootItemsByName(document, request, _matchSessionStore));

        router.Register<SelectBySearchRequest>(
            HostCommandNames.SelectBySearch,
            true,
            DeserializePayload<SelectBySearchRequest>,
            (document, request) => _searchService.SelectBySearch(document, request));

        router.Register<FindItemsByBboxRequest>(
            HostCommandNames.FindItemsByBbox,
            true,
            DeserializePayload<FindItemsByBboxRequest>,
            (document, request) => _searchService.FindItemsByBbox(document, request, _matchSessionStore));

        router.Register<StartFindItemsJobRequest>(
            HostCommandNames.StartFindItems,
            true,
            DeserializePayload<StartFindItemsJobRequest>,
            (document, request) => AttachInstanceId(_findItemsJobService.Start(document, request)));

        router.Register<ListRootItemsRequest>(
            HostCommandNames.ListRootItems,
            true,
            DeserializePayload<ListRootItemsRequest>,
            (document, request) => _searchService.ListRootItems(document, request));

        router.Register<ListItemChildrenRequest>(
            HostCommandNames.ListItemChildren,
            true,
            DeserializePayload<ListItemChildrenRequest>,
            (document, request) => _searchService.ListItemChildren(document, request, _matchSessionStore));

        router.Register<MeasureMinDistanceRequest>(
            HostCommandNames.MeasureMinDistance,
            true,
            DeserializePayload<MeasureMinDistanceRequest>,
            (document, request) => _measureMinDistanceService.Execute(document, request));

        router.Register<SelectionStatusRequest>(
            HostCommandNames.SelectionStatus,
            true,
            DeserializePayload<SelectionStatusRequest>,
            (document, request) => _commandService.SelectionStatus(document, request));

        router.Register<SelectionCopyNamesRequest>(
            HostCommandNames.SelectionCopyNames,
            true,
            DeserializePayload<SelectionCopyNamesRequest>,
            (document, request) => _commandService.SelectionCopyNames(document, request));

        router.Register<DumpSubtreeNamesRequest>(
            HostCommandNames.DumpSubtreeNames,
            true,
            DeserializePayload<DumpSubtreeNamesRequest>,
            (document, request) => _commandService.DumpSubtreeNames(document, request));

        router.Register<DumpSubtreeNamesRequest>(
            HostCommandNames.StartSubtreeNamesDump,
            true,
            DeserializePayload<DumpSubtreeNamesRequest>,
            (document, request) => AttachInstanceId(_commandService.StartSubtreeNamesDump(document, request)));

        router.Register<DumpSubtreeNamesStatusRequest>(
            HostCommandNames.DumpSubtreeNamesStatus,
            false,
            DeserializePayload<DumpSubtreeNamesStatusRequest>,
            (document, request) => AttachInstanceId(_commandService.DumpSubtreeNamesStatus(document, request)));

        router.Register<SelectionPropertyReportRequest>(
            HostCommandNames.SelectionPropertyReport,
            true,
            DeserializePayload<SelectionPropertyReportRequest>,
            (document, request) => _commandService.SelectionPropertyReport(document, request));

        router.Register<SelectionExportPropertiesRequest>(
            HostCommandNames.SelectionExportProperties,
            true,
            DeserializePayload<SelectionExportPropertiesRequest>,
            (document, request) => _commandService.SelectionExportProperties(document, request));

        router.Register<SelectionExportBoundingBoxesRequest>(
            HostCommandNames.SelectionExportBoundingBoxes,
            true,
            DeserializePayload<SelectionExportBoundingBoxesRequest>,
            (document, request) => _selectionBoundingBoxExportService.Execute(document, request));

        router.Register<ExportSubtreeBoundingBoxesRequest>(
            HostCommandNames.ExportSubtreeBoundingBoxes,
            true,
            DeserializePayload<ExportSubtreeBoundingBoxesRequest>,
            (document, request) => _subtreeBoundingBoxExportService.Execute(document, request, _matchSessionStore));

        router.Register<SelectionDistinctPropertyValuesRequest>(
            HostCommandNames.SelectionDistinctPropertyValues,
            true,
            DeserializePayload<SelectionDistinctPropertyValuesRequest>,
            (document, request) => _commandService.SelectionDistinctPropertyValues(document, request));

        router.Register<SelectionColorByPropertyRequest>(
            HostCommandNames.SelectionColorByProperty,
            true,
            DeserializePayload<SelectionColorByPropertyRequest>,
            (document, request) => _commandService.SelectionColorByProperty(document, request));

        router.Register<AppearanceProfileApplyRequest>(
            HostCommandNames.AppearanceProfileApply,
            true,
            DeserializePayload<AppearanceProfileApplyRequest>,
            (document, request) => _appearanceProfileService.Execute(document, request));

        router.Register<GetItemTextureMappingRequest>(
            HostCommandNames.GetItemTextureMapping,
            true,
            DeserializePayload<GetItemTextureMappingRequest>,
            (document, request) => _itemTextureMappingService.Read(document, request, _matchSessionStore));

        router.Register<ItemAppearanceRequest>(
            HostCommandNames.ItemAppearance,
            true,
            DeserializePayload<ItemAppearanceRequest>,
            (document, request) => _itemAppearanceService.Read(document, request, _matchSessionStore));

        router.Register<SelectionSetsApplyAppearanceRequest>(
            HostCommandNames.SelectionSetsApplyAppearance,
            true,
            DeserializePayload<SelectionSetsApplyAppearanceRequest>,
            (document, request) => _setAppearanceService.Execute(document, request));

        router.Register<FindDuplicateGeometryRequest>(
            HostCommandNames.FindDuplicateGeometry,
            true,
            DeserializePayload<FindDuplicateGeometryRequest>,
            (document, request) => _duplicateGeometryService.Find(document, request, _matchSessionStore));

        router.Register<ResetAppearanceRequest>(
            HostCommandNames.ResetAppearance,
            true,
            DeserializePayload<ResetAppearanceRequest>,
            (document, request) => _itemAppearanceService.Reset(document, request, _matchSessionStore, _clashIsolationService));

        router.Register<ModelColorSchemeRequest>(
            HostCommandNames.ModelColorScheme,
            true,
            DeserializePayload<ModelColorSchemeRequest>,
            (document, request) => _modelColorSchemeService.Execute(document, request));

        router.Register<ClashListTestsRequest>(
            HostCommandNames.ClashListTests,
            true,
            DeserializePayload<ClashListTestsRequest>,
            (document, request) => _commandService.ClashListTests(document, request));

        router.Register<ClashListResultsRequest>(
            HostCommandNames.ClashListResults,
            true,
            DeserializePayload<ClashListResultsRequest>,
            (document, request) => _commandService.ClashListResults(document, request));

        router.Register<ClashListClustersRequest>(
            HostCommandNames.ClashListClusters,
            true,
            DeserializePayload<ClashListClustersRequest>,
            (document, request) => _commandService.ClashListClusters(document, request));

        router.Register<ClashZoneExportRequest>(
            HostCommandNames.ClashZonesExport,
            true,
            DeserializePayload<ClashZoneExportRequest>,
            (document, request) => new ClashZoneExportService(_commandService).Execute(document, request));

        router.Register<ClashZoneMarkersRequest>(
            HostCommandNames.ClashZonesMarkers,
            true,
            DeserializePayload<ClashZoneMarkersRequest>,
            (document, request) => new ClashZoneMarkerService().Execute(document, request));

        router.Register<ClashGroupResultsRequest>(
            HostCommandNames.ClashGroupResults,
            true,
            DeserializePayload<ClashGroupResultsRequest>,
            (document, request) => _commandService.ClashGroupResults(document, request));

        router.Register<ClashRootMatrixRequest>(
            HostCommandNames.ClashRootMatrix,
            true,
            DeserializePayload<ClashRootMatrixRequest>,
            (document, request) => new ClashRootMatrixService().Execute(document, request));

        router.Register<ClashGroupCustomRequest>(
            HostCommandNames.ClashGroupCustom,
            true,
            DeserializePayload<ClashGroupCustomRequest>,
            (document, request) => _commandService.ClashGroupCustom(document, request));

        router.Register<ClashUngroupRequest>(
            HostCommandNames.ClashUngroup,
            true,
            DeserializePayload<ClashUngroupRequest>,
            (document, request) => _commandService.ClashUngroup(document, request));

        router.Register<ClashGroupRenameRequest>(
            HostCommandNames.ClashGroupRename,
            true,
            DeserializePayload<ClashGroupRenameRequest>,
            (document, request) => new ClashGroupRenameService().Execute(document, request));

        router.Register<ClashSetStatusRequest>(
            HostCommandNames.ClashSetStatus,
            true,
            DeserializePayload<ClashSetStatusRequest>,
            (document, request) => _commandService.ClashSetStatus(document, request));

        router.Register<ClashGroupByProximityRequest>(
            HostCommandNames.ClashGroupByProximity,
            true,
            DeserializePayload<ClashGroupByProximityRequest>,
            (document, request) => _commandService.ClashGroupByProximity(document, request));

        router.Register<ClashGroupByRulesRequest>(
            HostCommandNames.ClashGroupByRules,
            true,
            DeserializePayload<ClashGroupByRulesRequest>,
            (document, request) => _clashRuleGroupingService.Execute(document, request));

        router.Register<ClashIgnoreRulesRequest>(
            HostCommandNames.ClashIgnoreRules,
            true,
            DeserializePayload<ClashIgnoreRulesRequest>,
            (document, request) => _commandService.ClashIgnoreRules(document, request));

        router.Register<ClashExportPointsRequest>(
            HostCommandNames.ClashExportPoints,
            true,
            DeserializePayload<ClashExportPointsRequest>,
            (document, request) => _commandService.ClashExportPoints(document, request));

        router.Register<ClashRenumberResultsRequest>(
            HostCommandNames.ClashRenumberResults,
            true,
            DeserializePayload<ClashRenumberResultsRequest>,
            (document, request) => _commandService.ClashRenumberResults(document, request));

        router.Register<ClashGenerateReportRequest>(
            HostCommandNames.ClashGenerateReport,
            true,
            DeserializePayload<ClashGenerateReportRequest>,
            (document, request) => _commandService.ClashGenerateReport(document, request));

        router.Register<ClashSaveViewpointsRequest>(
            HostCommandNames.ClashSaveViewpoints,
            true,
            DeserializePayload<ClashSaveViewpointsRequest>,
            (document, request) => _commandService.ClashSaveViewpoints(document, request));

        router.Register<ClashIsolateResultRequest>(
            HostCommandNames.ClashIsolateResult,
            true,
            DeserializePayload<ClashIsolateResultRequest>,
            (document, request) => _clashIsolationService.Isolate(document, request, _matchSessionStore));

        router.Register<ClashResetIsolationRequest>(
            HostCommandNames.ClashResetIsolation,
            true,
            DeserializePayload<ClashResetIsolationRequest>,
            (document, request) => _clashIsolationService.Reset(document, request));

        router.Register<CaptureCurrentViewRequest>(
            HostCommandNames.CaptureCurrentView,
            true,
            DeserializePayload<CaptureCurrentViewRequest>,
            (document, request) => _measureMinDistanceService.ObserveCapture(
                document, () => _clashIsolationService.CaptureCurrentView(document, request)));

        router.Register<ClashManageTestsRequest>(
            HostCommandNames.ClashManageTests,
            true,
            DeserializePayload<ClashManageTestsRequest>,
            (document, request) => _commandService.ClashManageTests(document, request));

        router.Register<ClashBboxPairPlanRequest>(
            HostCommandNames.ClashBboxPairPlan,
            true,
            DeserializePayload<ClashBboxPairPlanRequest>,
            (document, request) => _commandService.ClashBboxPairPlan(document, request));

        router.Register<ClashPairTestsCreateRequest>(
            HostCommandNames.ClashPairTestsCreate,
            true,
            DeserializePayload<ClashPairTestsCreateRequest>,
            (document, request) => _commandService.ClashPairTestsCreate(document, request));

        router.Register<ClashTestsFromSetsRequest>(
            HostCommandNames.ClashTestsFromSets,
            true,
            DeserializePayload<ClashTestsFromSetsRequest>,
            (document, request) => CreateClashTestsFromSets(document, request));

        router.Register<ClashOneVsRestRequest>(
            HostCommandNames.ClashOneVsRest,
            true,
            DeserializePayload<ClashOneVsRestRequest>,
            (document, request) => new ClashOneVsRestService(_searchService, _commandService, _clashTestsFromSetsService, _matchSessionStore)
                .Execute(document, request));

        RegisterClashTransferCommands(router);

        router.Register<ClashRunBatchRequest>(
            HostCommandNames.ClashRunBatch,
            true,
            DeserializePayload<ClashRunBatchRequest>,
            (document, request) => _clashBatchRunService.Start(document, request));

        router.Register<ClashRunResumeRequest>(
            HostCommandNames.ClashRunResume,
            false,
            DeserializePayload<ClashRunResumeRequest>,
            (document, request) => _clashBatchRunService.Resume(request));

        router.Register<ClashCreateMatrixFromSelectionRequest>(
            HostCommandNames.ClashCreateMatrixFromSelection,
            true,
            DeserializePayload<ClashCreateMatrixFromSelectionRequest>,
            (document, request) => _commandService.ClashCreateMatrixFromSelection(document, request));

        router.Register<SelectedItemsPreviewRequest>(
            HostCommandNames.SelectedItemsPreview,
            true,
            DeserializePayload<SelectedItemsPreviewRequest>,
            (document, request) => _commandService.SelectedItemsPreview(document, request));

        router.Register<SelectedItemsAncestryRequest>(
            HostCommandNames.SelectedItemsAncestry,
            true,
            DeserializePayload<SelectedItemsAncestryRequest>,
            (document, request) => _commandService.SelectedItemsAncestry(document, request));

        router.Register<SelectedItemsTreeRequest>(
            HostCommandNames.SelectedItemsTree,
            true,
            DeserializePayload<SelectedItemsTreeRequest>,
            (document, request) => _commandService.SelectedItemsTree(document, request));

        router.Register<ItemPropertiesByHandleRequest>(
            HostCommandNames.ItemPropertiesByHandle,
            true,
            DeserializePayload<ItemPropertiesByHandleRequest>,
            (document, request) => _commandService.ItemPropertiesByHandle(document, request, _matchSessionStore));

        router.Register<MatchHandleItemsRequest>(
            HostCommandNames.MatchHandleItems,
            true,
            DeserializePayload<MatchHandleItemsRequest>,
            (document, request) => _matchHandleItemsService.GetItems(request));

        router.Register<CurrentViewpointInfoRequest>(
            HostCommandNames.CurrentViewpointInfo,
            true,
            DeserializePayload<CurrentViewpointInfoRequest>,
            (document, request) => _commandService.CurrentViewpointInfo(document, request));

        router.Register<ListSavedViewpointsRequest>(
            HostCommandNames.ListSavedViewpoints,
            true,
            DeserializePayload<ListSavedViewpointsRequest>,
            (document, request) => _commandService.ListSavedViewpoints(document, request));

        router.Register<SavedViewpointsExportRequest>(
            HostCommandNames.SavedViewpointsExport,
            true,
            DeserializePayload<SavedViewpointsExportRequest>,
            (document, request) => _commandService.SavedViewpointsExport(document, request));

        router.Register<SavedViewpointsImportRequest>(
            HostCommandNames.SavedViewpointsImport,
            true,
            DeserializePayload<SavedViewpointsImportRequest>,
            (document, request) => _commandService.SavedViewpointsImport(document, request));

        router.Register<SavedViewpointsSnapshotExportRequest>(
            HostCommandNames.SavedViewpointsSnapshotExport,
            true,
            DeserializePayload<SavedViewpointsSnapshotExportRequest>,
            (document, request) => _savedViewpointTransferService.ExportSnapshot(document, request));

        router.Register<SavedViewpointsSnapshotImportRequest>(
            HostCommandNames.SavedViewpointsSnapshotImport,
            true,
            DeserializePayload<SavedViewpointsSnapshotImportRequest>,
            (document, request) => _savedViewpointTransferService.ImportSnapshot(document, request));

        router.Register<SavedViewpointsManageRequest>(
            HostCommandNames.SavedViewpointsManage,
            true,
            DeserializePayload<SavedViewpointsManageRequest>,
            (document, request) => _commandService.SavedViewpointsManage(document, request));

        router.Register<SavedViewpointsReorderRequest>(
            HostCommandNames.SavedViewpointsReorder,
            true,
            DeserializePayload<SavedViewpointsReorderRequest>,
            (document, request) => _commandService.SavedViewpointsReorder(document, request));

        router.Register<ListSelectionSetsRequest>(
            HostCommandNames.ListSelectionSets,
            true,
            DeserializePayload<ListSelectionSetsRequest>,
            (document, request) => _commandService.ListSelectionSets(document, request));

        router.Register<SelectSelectionSetRequest>(
            HostCommandNames.SelectSelectionSet,
            true,
            DeserializePayload<SelectSelectionSetRequest>,
            (document, request) => _commandService.SelectSelectionSet(document, request));

        router.Register<CreateSearchSetRequest>(
            HostCommandNames.CreateSearchSet,
            true,
            DeserializePayload<CreateSearchSetRequest>,
            (document, request) => _commandService.CreateSearchSet(document, request));

        router.Register<SelectionSetsManageRequest>(
            HostCommandNames.SelectionSetsManage,
            true,
            DeserializePayload<SelectionSetsManageRequest>,
            (document, request) => _commandService.SelectionSetsManage(document, request));

        router.Register<SelectionSetsReorderRequest>(
            HostCommandNames.SelectionSetsReorder,
            true,
            DeserializePayload<SelectionSetsReorderRequest>,
            (document, request) => _commandService.SelectionSetsReorder(document, request));

        router.Register<SelectionSetsSnapshotExportRequest>(
            HostCommandNames.SelectionSetsSnapshotExport,
            true,
            DeserializePayload<SelectionSetsSnapshotExportRequest>,
            (document, request) => _selectionSetTransferService.ExportSnapshot(document, request));

        router.Register<SelectionSetsSnapshotImportRequest>(
            HostCommandNames.SelectionSetsSnapshotImport,
            true,
            DeserializePayload<SelectionSetsSnapshotImportRequest>,
            (document, request) => _selectionSetTransferService.ImportSnapshot(document, request));

        router.Register<ActivateSavedViewpointRequest>(
            HostCommandNames.ActivateSavedViewpoint,
            true,
            DeserializePayload<ActivateSavedViewpointRequest>,
            (document, request) => _commandService.ActivateSavedViewpoint(document, request));

        router.Register<SelectItemsRequest>(
            HostCommandNames.SelectItems,
            true,
            DeserializePayload<SelectItemsRequest>,
            (document, request) => _commandService.SelectItems(document, request, _matchSessionStore));

        router.Register<HideUnselectedRequest>(
            HostCommandNames.HideUnselected,
            true,
            DeserializePayload<HideUnselectedRequest>,
            (document, request) => _commandService.HideUnselected(document, request));

        router.Register<HideSelectedRequest>(
            HostCommandNames.HideSelected,
            true,
            DeserializePayload<HideSelectedRequest>,
            (document, request) => _commandService.HideSelected(document, request));

        router.Register<UnhideSelectedRequest>(
            HostCommandNames.UnhideSelected,
            true,
            DeserializePayload<UnhideSelectedRequest>,
            (document, request) => _commandService.UnhideSelected(document, request));

        router.Register<RevealSelectedRequest>(
            HostCommandNames.RevealSelected,
            true,
            DeserializePayload<RevealSelectedRequest>,
            (document, request) => _commandService.RevealSelected(document, request));

        router.Register<IsolateSelectedRequest>(
            HostCommandNames.IsolateSelected,
            true,
            DeserializePayload<IsolateSelectedRequest>,
            (document, request) => _commandService.IsolateSelected(document, request));

        router.Register<SectionBoxRequest>(
            HostCommandNames.SectionBox,
            true,
            DeserializePayload<SectionBoxRequest>,
            (document, request) => _sectionBoxService.Execute(document, request));

        router.Register<SectionPlanesRequest>(
            HostCommandNames.SectionPlanes,
            true,
            DeserializePayload<SectionPlanesRequest>,
            (document, request) => _sectionPlanesService.Execute(document, request));

        router.Register<GetCurrentSectionBoxRequest>(
            HostCommandNames.GetCurrentSectionBox,
            true,
            DeserializePayload<GetCurrentSectionBoxRequest>,
            (document, request) => _sectionBoxCaptureService.Capture(document, request));

        router.Register<IsolateByBoxRequest>(
            HostCommandNames.IsolateByBox,
            true,
            DeserializePayload<IsolateByBoxRequest>,
            (document, request) => _boxIsolationService.Isolate(document, request));

        router.Register<RequiredItemsRequest>(
            HostCommandNames.RequiredItems,
            true,
            DeserializePayload<RequiredItemsRequest>,
            (document, request) => RequiredItemsService.Execute(document, request));

        router.Register<ModelFilesRequest>(
            HostCommandNames.ModelFiles,
            true,
            DeserializePayload<ModelFilesRequest>,
            (document, request) =>
            {
                if (request.Apply && CollectActiveJobs().Count > 0)
                    throw new AgentCommandException(ErrorCodes.HostBusy, "Wait for background jobs to finish.");
                return _modelFiles.Execute(document, request, () =>
                {
                    try { _matchSessionStore.Clear(); }
                    finally { _searchService.InvalidateRootSearchIndex(); }
                });
            });

        router.Register<ResetItemOverridesRequest>(
            HostCommandNames.ResetItemOverrides,
            true,
            DeserializePayload<ResetItemOverridesRequest>,
            (document, request) => ResetItemOverridesService.Execute(document, request));

        router.Register<DocumentActionRequest>(
            HostCommandNames.DocumentAction,
            true,
            DeserializePayload<DocumentActionRequest>,
            (document, request) => RunDocumentAction(document, request));

        router.Register<SelectionResolutionRequest>(
            HostCommandNames.SelectionResolution,
            true,
            DeserializePayload<SelectionResolutionRequest>,
            (document, request) => SelectionResolutionService.Execute(request));

        router.Register<TransformItemsRequest>(
            HostCommandNames.TransformItems,
            true,
            DeserializePayload<TransformItemsRequest>,
            (document, request) => TransformItemsRoute.Execute(document, request));

        router.Register<ItemHyperlinksRequest>(
            HostCommandNames.ItemHyperlinks,
            true,
            DeserializePayload<ItemHyperlinksRequest>,
            (document, request) => ItemHyperlinksRoute.Execute(document, request, _matchSessionStore));

        router.Register<CompareItemsRequest>(
            HostCommandNames.CompareItems,
            true,
            DeserializePayload<CompareItemsRequest>,
            (document, request) => CompareItemsRoute.Execute(document, request, _matchSessionStore));

        router.Register<ShowAllRequest>(
            HostCommandNames.ShowAll,
            true,
            DeserializePayload<ShowAllRequest>,
            (document, request) => _commandService.ShowAll(document, request));

        router.Register<CreateSelectionSetRequest>(
            HostCommandNames.CreateSelectionSet,
            true,
            DeserializePayload<CreateSelectionSetRequest>,
            (document, request) => _commandService.CreateSelectionSet(document, request, _matchSessionStore));

        router.Register<CreateSelectionSetFromPathsRequest>(
            HostCommandNames.CreateSelectionSetFromPaths,
            true,
            DeserializePayload<CreateSelectionSetFromPathsRequest>,
            (document, request) => _pathSelectionSetService.Execute(document, request, _matchSessionStore));

        router.Register<CreateViewpointRequest>(
            HostCommandNames.CreateViewpoint,
            true,
            DeserializePayload<CreateViewpointRequest>,
            (document, request) => _commandService.CreateViewpoint(document, request));

        router.Register<HostStatusRequest>(
            HostCommandNames.GetViewDisplaySettings,
            true,
            payloadToken => new HostStatusRequest(),
            (document, request) => new ViewDisplaySettingsService().Read(document));

        router.Register<ViewDisplaySettingsRequest>(
            HostCommandNames.SetViewDisplaySettings,
            true,
            DeserializePayload<ViewDisplaySettingsRequest>,
            (document, request) => new ViewDisplaySettingsService().Set(document, request));

        router.Register<ViewpointSetCameraRequest>(
            HostCommandNames.ViewpointSetCamera,
            true,
            DeserializePayload<ViewpointSetCameraRequest>,
            (document, request) => _viewpointCameraService.SetCamera(document, request));

        router.Register<WorldMarkerOverlaySetRequest>(
            HostCommandNames.WorldMarkersSet,
            true,
            DeserializePayload<WorldMarkerOverlaySetRequest>,
            (document, request) => _worldMarkerOverlayService.Set(document, request));

        router.Register<WorldMarkerOverlayManageRequest>(
            HostCommandNames.WorldMarkersManage,
            true,
            DeserializePayload<WorldMarkerOverlayManageRequest>,
            (document, request) => _worldMarkerOverlayService.Manage(document, request));

        router.Register<WorldMarkerOverlayListRequest>(
            HostCommandNames.WorldMarkersList,
            false,
            DeserializePayload<WorldMarkerOverlayListRequest>,
            (document, request) => _worldMarkerOverlayService.List(document, request));

        router.Register<SaveDocumentRequest>(
            HostCommandNames.SaveDocument,
            true,
            DeserializePayload<SaveDocumentRequest>,
            (document, request) =>
            {
                var activeWarning = ClashBatchRunRules.BuildActiveJobsSaveWarning(CollectActiveJobs());
                var response = _commandService.SaveDocument(document, request);
                if (!string.IsNullOrWhiteSpace(activeWarning))
                    response.Warnings.Add(activeWarning);
                return response;
            });

        router.Register<SaveDocumentAsRequest>(
            HostCommandNames.SaveDocumentAs,
            true,
            DeserializePayload<SaveDocumentAsRequest>,
            (document, request) =>
            {
                var activeWarning = ClashBatchRunRules.BuildActiveJobsSaveWarning(CollectActiveJobs());
                var response = _commandService.SaveDocumentAs(document, request);
                if (!string.IsNullOrWhiteSpace(activeWarning))
                    response.Warnings.Add(activeWarning);
                return response;
            });

        router.Register<RefreshDocumentRequest>(
            HostCommandNames.RefreshDocument,
            true,
            DeserializePayload<RefreshDocumentRequest>,
            (document, request) =>
            {
                var activeWarning = ClashBatchRunRules.BuildActiveJobsSaveWarning(CollectActiveJobs());
                var response = _documentRefreshService.Refresh(document, request);
                if (response.Updated)
                {
                    _matchSessionStore.Clear();
                    _searchService.InvalidateRootSearchIndex();
                }
                if (!string.IsNullOrWhiteSpace(activeWarning))
                    response.Warnings.Add(activeWarning);
                return response;
            });

        router.Register<StartSaveDocumentRequest>(
            HostCommandNames.StartSaveDocument,
            true,
            DeserializePayload<StartSaveDocumentRequest>,
            (document, request) =>
            {
                var activeWarning = ClashBatchRunRules.BuildActiveJobsSaveWarning(CollectActiveJobs());
                var response = AttachInstanceId(_saveDocumentJobService.Start(document, request));
                if (!string.IsNullOrWhiteSpace(activeWarning))
                    response.Warnings.Add(activeWarning);
                return response;
            });

        router.Register<StartFbxLevelExportRequest>(
            HostCommandNames.StartFbxLevelExport,
            true,
            DeserializePayload<StartFbxLevelExportRequest>,
            (document, request) => AttachInstanceId(_fbxLevelExportJobService.Start(document, request, _matchSessionStore)));

        router.Register<CloseNavisworksRequest>(
            HostCommandNames.CloseNavisworks,
            false,
            DeserializePayload<CloseNavisworksRequest>,
            (document, request) => _applicationCloseService.Prepare(document, request));

        router.Register<BuildMtrViewpointsRequest>(
            HostCommandNames.BuildMtrViewpoints,
            true,
            DeserializePayload<BuildMtrViewpointsRequest>,
            (document, request) => _commandService.BuildMtrViewpoints(document, request));

        router.Register<SelectionSetsBuildViewpointsRequest>(
            HostCommandNames.SelectionSetsBuildViewpoints,
            true,
            DeserializePayload<SelectionSetsBuildViewpointsRequest>,
            (document, request) => _commandService.SelectionSetsBuildViewpoints(document, request));

        router.Register<MarkupSelectionRequest>(
            HostCommandNames.MarkupSelection,
            true,
            DeserializePayload<MarkupSelectionRequest>,
            (document, request) => _commandService.MarkupSelection(document, request));

        router.Register<LiveMarkersRequest>(
            HostCommandNames.LiveMarkers,
            true,
            DeserializePayload<LiveMarkersRequest>,
            (document, request) => _commandService.LiveMarkers(document, request));

        router.Register<ItemViewpointsRequest>(
            HostCommandNames.ViewpointsPerItem,
            true,
            DeserializePayload<ItemViewpointsRequest>,
            (document, request) => _itemViewpointsService.Execute(document, request, _matchSessionStore));

        router.Register<CreateViewpointsBatchRequest>(
            HostCommandNames.CreateViewpointsBatch,
            true,
            DeserializePayload<CreateViewpointsBatchRequest>,
            (document, request) => _viewpointBatchService.Execute(document, request, _matchSessionStore));

        router.Register<ViewpointAnimationRequest>(
            HostCommandNames.ViewpointAnimation,
            true,
            DeserializePayload<ViewpointAnimationRequest>,
            (document, request) => _viewpointAnimationService.Execute(document, request));

        router.Register<ViewpointAnimationExportRequest>(
            HostCommandNames.ViewpointAnimationExport,
            true,
            DeserializePayload<ViewpointAnimationExportRequest>,
            (document, request) => _viewpointAnimationExportService.Execute(document, request));

        router.Register<SectionBoxViewpointRequest>(
            HostCommandNames.SectionBoxViewpoint,
            true,
            DeserializePayload<SectionBoxViewpointRequest>,
            (document, request) => _commandService.SectionBoxViewpoint(document, request));

        router.Register<ZoomToSelectionRequest>(
            HostCommandNames.ZoomToSelection,
            true,
            DeserializePayload<ZoomToSelectionRequest>,
            (document, request) => _commandService.ZoomToSelection(document, request));

        router.Register<FocusOnSelectionRequest>(
            HostCommandNames.FocusOnSelection,
            true,
            DeserializePayload<FocusOnSelectionRequest>,
            (document, request) => _commandService.FocusOnSelection(document, request));

        router.Register<FitAllRequest>(
            HostCommandNames.FitAll,
            true,
            DeserializePayload<FitAllRequest>,
            (document, request) => _commandService.FitAll(document, request));

            return router;
        }
    }

    internal static class TransformItemsRoute
    {
        public static TransformItemsResponse Execute(Document document, TransformItemsRequest request)
        {
            bool Stop() => HostRequestDeadline.Current?.ShouldStop == true;
            TransformItemsResponse plan;
            System.Collections.Generic.List<ModelItem> roots;
            try
            {
                plan = TransformItemsCommand.Plan(request);
                roots = TransformItemsCommand.Roots(document.CurrentSelection.SelectedItems, item => item.Parent, Stop, plan);
            }
            catch (ArgumentException ex)
            {
                throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message);
            }
            var factor = UnitConversion.ScaleFactor(Units.Millimeters, document.Units);
            var m = plan.Linear;
            var t = plan.TranslationMm;
            if (factor <= 0 || t.Any(v => double.IsInfinity(v * factor) || double.IsNaN(v * factor)))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "Invalid translation in document units.");
            TransformItemsCommand.Execute(plan, request.Apply, Stop,
                write =>
                {
                    using (var tx = document.BeginTransaction("NavisHelper MCP transform_items"))
                    {
                        write();
                        tx.Commit();
                    }
                },
                () =>
                {
                    using (var matrix = new Matrix3(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8]))
                    using (var translation = new Vector3D(t[0] * factor, t[1] * factor, t[2] * factor))
                    using (var transform = new Transform3D(matrix, translation))
                        document.Models.OverridePermanentTransform(roots, transform, false);
                });
            return plan;
        }
    }

    internal static class ItemHyperlinksRoute
    {
        public static ItemHyperlinksResponse Execute(Document document, ItemHyperlinksRequest request, NavisHelper.Agent.Session.MatchSessionStore store)
        {
            if (string.IsNullOrWhiteSpace(request?.MatchHandle) ||
                !store.TryGet(request.MatchHandle, out var items, out var reason) || !ItemHyperlinksCommand.IsSingleTarget(items))
                throw new AgentCommandException(ErrorCodes.StaleMatchReference, "Supply one current handle resolving to exactly one item.");
            var item = items[0];

            System.Collections.Generic.List<ItemLink> Snapshot(HyperlinkCollection links)
            {
                if (links == null) return new System.Collections.Generic.List<ItemLink>();
                if (links.Count > 100) throw new AgentCommandException(ErrorCodes.TooHeavy, "Too many links on this item.");
                return links.Select(link => new ItemLink { Name = link.Name, Url = link.URL }).ToList();
            }

            System.Collections.Generic.List<ItemLink> Read()
            {
                using (var links = document.Hyperlinks.GetHyperlinks(item))
                    return Snapshot(links);
            }

            var before = Read();
            ItemHyperlinksResponse result;
            try { result = ItemHyperlinksCommand.Plan(request, before); }
            catch (ArgumentException ex) { throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message); }
            if (!request.Apply) return result;

            ItemHyperlinksCommand.CheckDeadline(HostRequestDeadline.Current?.ShouldStop == true);
            using (var tx = document.BeginTransaction("NavisHelper MCP item_hyperlinks"))
            using (var original = document.Hyperlinks.GetHyperlinks(item))
            using (var copy = original == null ? new HyperlinkCollection() : new HyperlinkCollection(original))
            using (var replacement = new Hyperlink(request.Name, request.Url))
            {
                ItemHyperlinksCommand.Verify(before, Snapshot(original));
                if (request.Operation == "edit")
                {
                    copy.RemoveAt(request.Index);
                    copy.Insert(request.Index, replacement);
                }
                else copy.Add(replacement);
                ItemHyperlinksCommand.CheckDeadline(HostRequestDeadline.Current?.ShouldStop == true);
                document.Hyperlinks.SetHyperlinks(item, copy);
                result.After = Read();
                ItemHyperlinksCommand.Verify(result.Proposed, result.After);
                ItemHyperlinksCommand.CheckDeadline(HostRequestDeadline.Current?.ShouldStop == true);
                tx.Commit();
            }
            result.Applied = true;
            return result;
        }
    }

    internal static class CompareItemsRoute
    {
        private static string Identity(Document document, ModelItem item)
        {
            // Native paths avoid enumerating every sibling for every comparison result.
            return string.Join("/", document.Models.CreateIndexPath(item));
        }

        public static CompareItemsResponse Execute(Document document, CompareItemsRequest request, NavisHelper.Agent.Session.MatchSessionStore store)
        {
            bool Stop() => HostRequestDeadline.Current?.ShouldStop == true;
            ModelItem Resolve(string handle)
            {
                if (!store.TryGet(handle, out var items, out var reason))
                    throw new AgentCommandException(ErrorCodes.StaleMatchReference, "Refresh the comparison handles.");
                return CompareItemsCommand.Resolve(items);
            }

            ModelItem left;
            ModelItem right;
            string[] criteria;
            try
            {
                criteria = CompareItemsCommand.Validate(request);
                if (request.OpeningReview != null)
                    return new CompareItemsResponse { Openings = OpeningReview.Execute(request.OpeningReview) };
                var pair = CompareItemsCommand.Inputs(request,
                    request.UseSelection ? document.CurrentSelection.SelectedItems.Take(3).ToList() : null,
                    document.Models.Count, index => document.Models[index].RootItem, Resolve);
                left = pair[0];
                right = pair[1];
                Identity(document, left);
                Identity(document, right);
            }
            catch (ArgumentException ex) { throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message); }

            if (!ReferenceEquals(document, Autodesk.Navisworks.Api.Application.ActiveDocument))
                throw new AgentCommandException(ErrorCodes.HostBusy, "Only the active document can be compared.");
            using (var engine = new Autodesk.Navisworks.Api.Interop.LcOpDiff())
            {
                engine.MatchName = request.MatchBy == "name";
                engine.MatchUniqueIds = request.MatchBy == "unique_id";
                engine.MatchGeometry = request.MatchBy == "geometry";
                engine.MatchType = engine.MatchTree = false;
                engine.DiffName = criteria.Contains("name");
                engine.DiffProperties = criteria.Contains("properties");
                engine.DiffGeometry = criteria.Contains("geometry");
                engine.DiffOverriddenMaterial = criteria.Contains("material");
                engine.DiffOverriddenTransform = criteria.Contains("transform");
                engine.DiffType = criteria.Contains("type");
                engine.DiffTree = engine.DiffUniqueIds = engine.DiffPath = engine.DiffInternalProperties = false;
                engine.MaxInfo = 20;
                if (Stop()) throw new OperationCanceledException();
                var state = Autodesk.Navisworks.Api.Interop.LcOpState.GetActiveInstance();
                if (state == null || !engine.DoDiff(state, left, right, 100))
                    throw new AgentCommandException(ErrorCodes.CommandFailed, "Native comparison did not complete.");
                if (Stop()) throw new OperationCanceledException();

                using (var a = engine.Result1)
                using (var b = engine.Result2)
                using (var matchedA = a.Matched)
                using (var matchedB = b.Matched)
                using (var differentA = a.Differences)
                using (var differentB = b.Differences)
                using (var unmatchedA = a.Unmatched)
                using (var unmatchedB = b.Unmatched)
                {
                    var result = new CompareItemsResponse
                    {
                        Criteria = criteria, MatchBy = request.MatchBy,
                        Matched = new[] { matchedA.Count, matchedB.Count },
                        Different = new[] { differentA.Count, differentB.Count },
                        Unmatched = new[] { unmatchedA.Count, unmatchedB.Count }
                    };
                    result.Left = new CompareItemRow { Identifier = Identity(document, left), Name = left.DisplayName, Handle = request.LeftHandle };
                    result.Right = new CompareItemRow { Identifier = Identity(document, right), Name = right.DisplayName, Handle = request.RightHandle };
                    var first = request.Select == "different" ? differentA : unmatchedA;
                    var second = request.Select == "different" ? differentB : unmatchedB;
                    try
                    {
                        if (request.ResultKind != "none")
                        {
                            var groups = new[] { matchedA, matchedB, differentA, differentB, unmatchedA, unmatchedB };
                            var pending = new System.Collections.Generic.List<ModelItem>();
                            var stamps = new[] { store.Generation, left.InstanceGuid.ToString(), right.InstanceGuid.ToString() }
                                .Concat(document.Models.Select(model => model.Guid.ToString()));
                            CompareItemsCommand.Inspect(request, result, stamps, (group, index) =>
                            {
                                if (Stop()) throw new OperationCanceledException();
                                var item = groups[group][index];
                                return Identity(document, item) + "|" + item.InstanceGuid;
                            }, (group, index) =>
                            {
                                if (Stop()) throw new OperationCanceledException();
                                var item = groups[group][index];
                                pending.Add(item);
                                return new CompareItemRow { Identifier = Identity(document, item), Name = item.DisplayName };
                            });
                            if (Stop()) throw new OperationCanceledException();
                            for (int i = 0; i < pending.Count; i++)
                                result.Rows[i].Handle = store.Add(new[] { pending[i] });
                            return result;
                        }
                        result.Selected = CompareItemsCommand.Select(request.Apply, (long)first.Count + second.Count, Stop, () =>
                        {
                            using (var items = new ModelItemCollection(first))
                            {
                                items.AddRange(second);
                                if (Stop()) throw new OperationCanceledException();
                                document.CurrentSelection.CopyFrom(items);
                            }
                            return document.CurrentSelection.SelectedItems.Count;
                        });
                    }
                    catch (ArgumentException ex) { throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message); }
                    catch (InvalidOperationException ex) { throw new AgentCommandException(ErrorCodes.StaleMatchReference, ex.Message); }
                    return result;
                }
            }
        }
    }

    internal static class QuantificationRoute
    {
        internal static QuantificationResponse List(Document document, QuantificationRequest request)
        {
            if (document == null || document.IsClear)
                throw new AgentCommandException(ErrorCodes.NoActiveDocument, "Quantification requires an active document.");
            try { return QuantificationWorkbook.List(document, request); }
            catch (ArgumentException ex) { throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message); }
        }
    }

    internal static class TimelinerRoute
    {
        internal static TimelinerListResponse List(Document document, TimelinerListRequest request)
        {
            try { TimelinerQuery.ValidateRequest(request); }
            catch (ArgumentException ex) { throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message); }
            var snapshot = Read(document);
            var digest = snapshot.Available ? TimelinerCsv.Fingerprint(snapshot) : null;
            try { return TimelinerQuery.List(snapshot, request, digest); }
            catch (ArgumentException ex) { throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message); }
        }

        internal static TimelinerExportResponse Export(Document document, TimelinerExportRequest request)
        {
            var snapshot = Read(document);
            try { return TimelinerCsv.Export(snapshot, request); }
            catch (ArgumentException ex) { throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message); }
        }

        private static TimelinerSnapshot Read(Document document)
        {
            if (document == null || document.IsClear)
                throw new AgentCommandException(ErrorCodes.NoActiveDocument, "Timeliner requires an active document.");
            return TimelinerReader.Read(document);
        }
    }

    internal static class PrintCurrentViewRoute
    {
        internal static PrintCurrentViewResponse Execute(Document document, PrintCurrentViewRequest request)
        {
            if (document == null || document.IsClear)
                throw new AgentCommandException(ErrorCodes.NoActiveDocument, "Printing requires an active document.");
            if (document.ActiveView == null)
                throw new AgentCommandException(ErrorCodes.NoActiveView, "Printing requires an active view.");
            try
            {
                return new PrintCurrentViewService().Execute(request, true, true,
                    () => System.Drawing.Printing.PrinterSettings.InstalledPrinters.Cast<string>(),
                    printer => Autodesk.Navisworks.Api.Application.Automation.Print(printer));
            }
            catch (ArgumentException ex) { throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message); }
        }
    }

    internal static class CustomPropertiesSetRoute
    {
        internal static CustomPropertiesSetResponse Execute(Document document, CustomPropertiesSetRequest request)
        {
            return CustomPropertiesSetBatch.Execute(request, document.Models.RootItemDescendantsAndSelf, ReadKey,
                new NavisworksCustomPropertyStore(ComApiBridge.State));
        }
        private static string ReadKey(ModelItem item, CustomPropertiesSetRequest request)
        {
            if (request.KeyCategory == null) return item.DisplayName;
            var categories = item.PropertyCategories.Where(c => c.DisplayName == request.KeyCategory).ToList();
            if (categories.Count == 0) return null;
            if (categories.Count != 1) throw new ArgumentException("Ambiguous key category display name.");
            var properties = categories[0].Properties.Where(p => p.DisplayName == request.KeyProperty).ToList();
            if (properties.Count == 0) return null;
            if (properties.Count != 1) throw new ArgumentException("Ambiguous key property display name.");
            var value = properties[0].Value;
            if (value == null) return null;
            return value.IsDisplayString ? value.ToDisplayString() : value.IsIdentifierString ? value.ToIdentifierString() : null;
        }
    }
}
