using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.DocumentParts;
using NavisHelper.Agent.Contracts;
using NavisHelper.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace NavisHelper.Agent.Services
{
    internal sealed class SavedViewpointTransferService
    {
        private const string DisabledClipPlanesJson = "{\"Type\":\"ClipPlaneSet\",\"Version\":1,\"Enabled\":false}";
        private const string EmptyRedlinesJson = "{\"Type\":\"RedlineCollection\",\"Version\":1,\"Values\":[]}";
        private static readonly TransferItemIndexSkipMemo<ClashIsolationDocumentIdentity> DryRunIndexSkipMemo =
            new TransferItemIndexSkipMemo<ClashIsolationDocumentIdentity>();
        private static readonly Stopwatch DryRunIndexMemoClock = Stopwatch.StartNew();

        public SavedViewpointsSnapshotExportResponse ExportSnapshot(Document document, SavedViewpointsSnapshotExportRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            request = request ?? new SavedViewpointsSnapshotExportRequest();
            if (document.SavedViewpoints == null || document.SavedViewpoints.RootItem == null)
                throw new AgentCommandException(ErrorCodes.SavedViewpointNotFound, "The source document has no saved viewpoints.");

            var includeSectioning = request.IncludeSectioning.GetValueOrDefault(true);
            var includeRedlines = request.IncludeRedlines.GetValueOrDefault(true);
            var includeComments = request.IncludeComments.GetValueOrDefault(true);
            var includeOverrides = request.IncludeOverrides.GetValueOrDefault(true);
            var maxOverrides = Math.Max(1, Math.Min(
                SavedViewpointTransferConstants.HardMaxOverrideItemsPerViewpoint,
                request.MaxOverrideItemsPerViewpoint.GetValueOrDefault(SavedViewpointTransferConstants.DefaultMaxOverrideItemsPerViewpoint)));

            var folderFilter = SavedViewpointTransferHelper.NormalizeRelativePath(request.FolderPath);
            GroupItem startGroup = document.SavedViewpoints.RootItem;
            if (!string.IsNullOrEmpty(folderFilter))
            {
                startGroup = FindGroupByPath(document.SavedViewpoints.RootItem, folderFilter);
                if (startGroup == null)
                    throw new AgentCommandException(ErrorCodes.SavedViewpointNotFound, "Source saved viewpoints folder was not found: " + folderFilter);
            }

            var hasViewFilter = (request.ViewpointNames != null && request.ViewpointNames.Count > 0) ||
                !string.IsNullOrWhiteSpace(request.NamePrefix);

            var response = new SavedViewpointsSnapshotExportResponse
            {
                SourceDocument = document.FileName ?? string.Empty,
                Package = new SavedViewpointTransferPackage
                {
                    CreatedAtUtc = DateTime.UtcNow,
                    SourceDocument = document.FileName ?? string.Empty,
                    SourceUnits = FormatDocumentUnits(document.Units),
                },
            };

            var canReadView = (includeSectioning || includeRedlines) && document.ActiveView != null && document.CurrentViewpoint != null;
            Viewpoint originalViewpoint = null;
            string originalClipPlanes = null;
            string originalRedlines = null;
            var viewTouched = false;
            var modelState = new SavedViewpointExportModelState();
            var pathCache = new Dictionary<ModelItem, string>();
            var processedCount = 0;

            try
            {
                if (canReadView)
                {
                    originalViewpoint = document.CurrentViewpoint.CreateCopy();
                    TrySafe(() => originalClipPlanes = document.ActiveView.GetClippingPlanes());
                    TrySafe(() => originalRedlines = document.ActiveView.GetRedlines());
                }

                if (includeRedlines && canReadView)
                {
                    PlanExportActivationCaptures(
                        startGroup,
                        string.Empty,
                        hasViewFilter,
                        request.ViewpointNames,
                        request.NamePrefix,
                        modelState);
                }

                CollectExportNodes(
                    document,
                    startGroup,
                    string.Empty,
                    hasViewFilter,
                    request.ViewpointNames,
                    request.NamePrefix,
                    includeSectioning && canReadView,
                    includeRedlines && canReadView,
                    includeComments,
                    includeOverrides,
                    maxOverrides,
                    pathCache,
                    response,
                    modelState,
                    ref viewTouched,
                    ref processedCount);
            }
            finally
            {
                modelState.Restore(document);
                if (viewTouched && canReadView)
                    RestoreViewState(document, originalViewpoint, originalClipPlanes, originalRedlines);
                if ((viewTouched || modelState.VisibilityTouched || modelState.AppearanceTouched) && document.ActiveView != null)
                    TrySafe(() => document.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All));
                modelState.Dispose();
                SavedViewpointExportModelState.TryDispose(originalViewpoint);
            }

            response.Package.FolderCount = response.FolderCount;
            response.Package.ViewpointCount = response.ViewpointCount;
            return response;
        }

        public SavedViewpointsSnapshotImportResponse ImportSnapshot(Document document, SavedViewpointsSnapshotImportRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            request = request ?? new SavedViewpointsSnapshotImportRequest();
            if (document.SavedViewpoints == null || document.SavedViewpoints.RootItem == null)
                throw new AgentCommandException(ErrorCodes.SavedViewpointNotFound, "The target document has no saved viewpoints collection.");

            var validationError = SavedViewpointTransferHelper.ValidatePackage(request.Package);
            if (!string.IsNullOrEmpty(validationError))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, validationError);

            var conflictPolicy = SavedViewpointTransferHelper.NormalizeConflictPolicy(request.ConflictPolicy);
            if (conflictPolicy == null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "conflictPolicy must be skip, overwrite, or duplicate.");

            var apply = request.Apply == true;
            var includeSectioning = request.IncludeSectioning.GetValueOrDefault(true);
            var includeRedlines = request.IncludeRedlines.GetValueOrDefault(true);
            var includeComments = request.IncludeComments.GetValueOrDefault(true);
            var includeOverrides = request.IncludeOverrides.GetValueOrDefault(true);
            var previewLimit = Math.Max(1, Math.Min(
                SavedViewpointTransferConstants.MaxPreviewLimit,
                request.PreviewLimit.GetValueOrDefault(SavedViewpointTransferConstants.DefaultPreviewLimit)));
            var targetFolderPath = SavedViewpointTransferHelper.NormalizeRelativePath(request.TargetFolderPath);

            var response = new SavedViewpointsSnapshotImportResponse
            {
                Apply = apply,
                Applied = false,
                TargetDocument = document.FileName ?? string.Empty,
                TargetFolderPath = targetFolderPath,
                ConflictPolicy = conflictPolicy,
            };

            var unitScale = ResolveUnitScale(request.Package.SourceUnits, document.Units, response.Warnings);
            var nodes = request.Package.Nodes ?? new List<SavedViewpointTransferNode>();
            var needsItemIndex = includeOverrides && nodes.Any(n =>
                n != null &&
                string.Equals(n.Type, "view", StringComparison.OrdinalIgnoreCase) &&
                ((n.HiddenItems != null && n.HiddenItems.Count > 0) ||
                 (n.MaterialOverrides != null && n.MaterialOverrides.Count > 0)));

            TransferItemIndex<ModelItem> itemIndex = null;
            if (needsItemIndex)
                itemIndex = BuildTargetItemIndex(document, apply, response.Warnings, OverrideReferences(nodes));

            var canUseActiveView = document.ActiveView != null && document.CurrentViewpoint != null;
            Viewpoint originalViewpoint = null;
            string originalClipPlanes = null;
            string originalRedlines = null;
            var viewTouched = false;

            var total = nodes.Count;
            var processedCount = 0;
            string stopReason = null;

            try
            {
                if (apply && canUseActiveView)
                {
                    originalViewpoint = document.CurrentViewpoint.CreateCopy();
                    TrySafe(() => originalClipPlanes = document.ActiveView.GetClippingPlanes());
                    TrySafe(() => originalRedlines = document.ActiveView.GetRedlines());
                }

                if (apply && !string.IsNullOrEmpty(targetFolderPath))
                {
                    ThrowIfCancelled("saved viewpoints transfer import");
                    ResolveOrCreateFolder(document.SavedViewpoints, targetFolderPath, true, out var createdCount);
                    response.CreatedFolderCount += createdCount;
                }

                for (var i = 0; i < total; i++)
                {
                    if (TryGetStopReason(out var reason))
                    {
                        if (!apply || !TransferImportPartialHelper.HasViewpointMutations(response))
                            ThrowIfCancelled("saved viewpoints transfer import");
                        stopReason = reason;
                        break;
                    }
                    HostRequestDeadline.Current?.ReportProgress(i + 1, total);

                    var node = nodes[i];
                    if (node == null) { processedCount = i + 1; continue; }

                    var fullTargetPath = SavedViewpointTransferHelper.CombinePath(targetFolderPath, node.RelativePath);
                    if (string.Equals(node.Type, "folder", StringComparison.OrdinalIgnoreCase))
                    {
                        response.PlannedFolderCount++;
                        var exists = FindGroupByPath(document.SavedViewpoints.RootItem, fullTargetPath) != null;
                        var action = exists ? "reuse_folder" : "create_folder";
                        if (apply && !exists)
                        {
                            var createdFolder = ResolveOrCreateFolder(document.SavedViewpoints, fullTargetPath, true, out var createdCount);
                            response.CreatedFolderCount += createdCount;
                            if (includeComments && createdFolder != null && node.Comments != null && node.Comments.Count > 0)
                                response.CommentsAppliedCount += ApplyComments(document, createdFolder, node.Comments);
                        }
                        AddPreview(response, node, fullTargetPath, action, false, false, false, null, previewLimit);
                        processedCount = i + 1;
                        continue;
                    }

                    if (!string.Equals(node.Type, "view", StringComparison.OrdinalIgnoreCase)) { processedCount = i + 1; continue; }

                    response.PlannedViewpointCount++;
                    ProcessViewpointImport(
                        document,
                        node,
                        targetFolderPath,
                        fullTargetPath,
                        conflictPolicy,
                        apply,
                        includeSectioning,
                        includeRedlines,
                        includeComments,
                        includeOverrides,
                        unitScale,
                        itemIndex,
                        canUseActiveView,
                        previewLimit,
                        response,
                        ref viewTouched);
                    processedCount = i + 1;
                }
            }
            catch (AgentCommandException ex) when (apply && TransferImportPartialHelper.ClassifyErrorCode(ex.ErrorCode) != null)
            {
                if (!TransferImportPartialHelper.HasViewpointMutations(response))
                    throw;
                stopReason = TransferImportPartialHelper.ClassifyErrorCode(ex.ErrorCode);
            }
            finally
            {
                if (viewTouched && canUseActiveView)
                    RestoreViewState(document, originalViewpoint, originalClipPlanes, originalRedlines);
            }

            response.Applied = apply;
            response.Changed = apply
                ? (bool?)(response.CreatedFolderCount > 0 || response.CreatedViewpointCount > 0 || response.OverwrittenViewpointCount > 0)
                : null;
            response.Message = apply
                ? string.Format(
                    CultureInfo.InvariantCulture,
                    "Transferred {0} viewpoint(s) ({1} created, {2} overwritten, {3} skipped, {4} failed) and {5} folder(s).",
                    response.CreatedViewpointCount + response.OverwrittenViewpointCount,
                    response.CreatedViewpointCount,
                    response.OverwrittenViewpointCount,
                    response.SkippedViewpointCount,
                    response.FailedViewpointCount,
                    response.CreatedFolderCount)
                : string.Format(
                    CultureInfo.InvariantCulture,
                    "Dry-run only (apply=false): planned {0} viewpoint(s) and {1} folder(s). {2} override item(s) need manual remap.",
                    response.PlannedViewpointCount,
                    response.PlannedFolderCount,
                    response.TotalNeedsRemapCount);
            if (stopReason != null)
                TransferImportPartialHelper.ApplyPartialOutcome(response, stopReason, processedCount, total);
            return response;
        }

        private bool CollectExportNodes(
            Document document,
            GroupItem group,
            string parentRelPath,
            bool hasViewFilter,
            ICollection<string> viewpointNames,
            string namePrefix,
            bool includeSectioning,
            bool includeRedlines,
            bool includeComments,
            bool includeOverrides,
            int maxOverrides,
            Dictionary<ModelItem, string> pathCache,
            SavedViewpointsSnapshotExportResponse response,
            SavedViewpointExportModelState modelState,
            ref bool viewTouched,
            ref int processedCount)
        {
            var matchedAny = false;
            foreach (SavedItem child in group.Children)
            {
                ThrowIfCancelled("saved viewpoints snapshot export");
                if (child is GroupItem folder)
                {
                    var name = folder.DisplayName ?? string.Empty;
                    var relPath = SavedViewpointTransferHelper.CombinePath(parentRelPath, name);
                    var folderNode = new SavedViewpointTransferNode
                    {
                        Type = "folder",
                        Name = name,
                        RelativeFolderPath = parentRelPath,
                        RelativePath = relPath,
                    };
                    if (includeComments)
                        ReadComments(folder, folderNode.Comments);

                    var insertIndex = response.Package.Nodes.Count;
                    if (!hasViewFilter)
                    {
                        response.Package.Nodes.Add(folderNode);
                        response.FolderCount++;
                    }

                    var childMatched = CollectExportNodes(
                        document, folder, relPath, hasViewFilter, viewpointNames, namePrefix,
                        includeSectioning, includeRedlines, includeComments, includeOverrides,
                        maxOverrides, pathCache, response, modelState, ref viewTouched, ref processedCount);

                    if (hasViewFilter && childMatched)
                    {
                        response.Package.Nodes.Insert(insertIndex, folderNode);
                        response.FolderCount++;
                        matchedAny = true;
                    }
                    else if (!hasViewFilter)
                    {
                        matchedAny = true;
                    }
                }
                else if (child is SavedViewpoint saved)
                {
                    var name = saved.DisplayName ?? string.Empty;
                    var relPath = SavedViewpointTransferHelper.CombinePath(parentRelPath, name);
                    if (hasViewFilter && !SavedViewpointTransferHelper.MatchesViewpointFilter(name, relPath, viewpointNames, namePrefix))
                        continue;

                    processedCount++;
                    HostRequestDeadline.Current?.ReportProgress(processedCount, 0);

                    var node = BuildExportViewpointNode(
                        document, saved, name, parentRelPath, relPath,
                        includeSectioning, includeRedlines, includeComments, includeOverrides,
                        maxOverrides, pathCache, response, modelState, ref viewTouched);
                    if (node != null)
                    {
                        response.Package.Nodes.Add(node);
                        response.ViewpointCount++;
                        matchedAny = true;
                    }
                }
            }

            return matchedAny;
        }

        private SavedViewpointTransferNode BuildExportViewpointNode(
            Document document,
            SavedViewpoint saved,
            string name,
            string parentRelPath,
            string relPath,
            bool includeSectioning,
            bool includeRedlines,
            bool includeComments,
            bool includeOverrides,
            int maxOverrides,
            Dictionary<ModelItem, string> pathCache,
            SavedViewpointsSnapshotExportResponse response,
            SavedViewpointExportModelState modelState,
            ref bool viewTouched)
        {
            var camera = ReadCamera(saved.Viewpoint);
            if (camera == null)
            {
                AddWarning(response.Warnings, "Skipped viewpoint '" + relPath + "': camera could not be read.");
                return null;
            }

            var node = new SavedViewpointTransferNode
            {
                Type = "view",
                Name = name,
                RelativeFolderPath = parentRelPath,
                RelativePath = relPath,
                Camera = camera,
                ContainsVisibilityOverrides = saved.ContainsVisibilityOverrides,
                ContainsAppearanceOverrides = saved.ContainsAppearanceOverrides,
            };

            if (includeSectioning)
            {
                try
                {
                    document.CurrentViewpoint.CopyFrom(saved.Viewpoint);
                    viewTouched = true;
                    var clip = document.ActiveView.GetClippingPlanes();
                    if (IsClippingPlanesEnabled(clip))
                    {
                        node.ClipPlanesJson = clip;
                        response.ViewpointsWithSectioning++;
                    }
                }
                catch (Exception ex) { Logger.Warn("SavedViewpointTransferService: " + ex.Message); }
            }

            if (includeRedlines && HasRedlines(saved))
            {
                if (modelState.PrepareForActivation(document, saved, ThrowIfCancelled))
                {
                    try
                    {
                        document.SavedViewpoints.CurrentSavedViewpoint = saved;
                        viewTouched = true;
                        var redlines = document.ActiveView.GetRedlines();
                        if (HasNonEmptyRedlinesJson(redlines))
                        {
                            node.RedlinesJson = redlines;
                            response.ViewpointsWithRedlines++;
                        }
                    }
                    catch (Exception ex) { Logger.Warn("SavedViewpointTransferService: " + ex.Message); }
                }
                else
                {
                    AddWarning(response.Warnings, "Skipped redline read for viewpoint '" + relPath + "': could not snapshot model override state safely.");
                }
            }

            if (includeComments)
            {
                ReadComments(saved, node.Comments);
                if (node.Comments.Count > 0)
                    response.ViewpointsWithComments++;
            }

            if (includeOverrides && (saved.ContainsVisibilityOverrides || saved.ContainsAppearanceOverrides))
            {
                ExtractOverrides(saved, relPath, maxOverrides, pathCache, node, response.Warnings);
                if (node.HiddenItems.Count > 0 || node.MaterialOverrides.Count > 0)
                    response.ViewpointsWithOverrides++;
            }

            return node;
        }

        private void ProcessViewpointImport(
            Document document,
            SavedViewpointTransferNode node,
            string targetFolderPath,
            string fullTargetPath,
            string conflictPolicy,
            bool apply,
            bool includeSectioning,
            bool includeRedlines,
            bool includeComments,
            bool includeOverrides,
            double unitScale,
            TransferItemIndex<ModelItem> itemIndex,
            bool canUseActiveView,
            int previewLimit,
            SavedViewpointsSnapshotImportResponse response,
            ref bool viewTouched)
        {
            var parentFolderPath = SavedViewpointTransferHelper.CombinePath(targetFolderPath, node.RelativeFolderPath);
            var existingFolder = FindGroupByPath(document.SavedViewpoints.RootItem, parentFolderPath);
            var existingIndex = existingFolder != null ? FindChildViewpointIndex(existingFolder, node.Name) : -1;
            var hasConflict = existingIndex >= 0;

            if (hasConflict && conflictPolicy == SavedViewpointTransferConstants.ConflictSkip)
            {
                response.SkippedViewpointCount++;
                AddPreview(response, node, fullTargetPath, "skip", false, false, false, "Skipped: viewpoint already exists.", previewLimit);
                return;
            }

            var viewpoint = BuildViewpoint(node.Camera, unitScale, out var cameraError);
            if (viewpoint == null)
            {
                response.FailedViewpointCount++;
                AddWarning(response.Warnings, "Viewpoint '" + fullTargetPath + "' skipped: " + cameraError);
                AddPreview(response, node, fullTargetPath, "failed", false, false, false, cameraError, previewLimit);
                return;
            }

            string scaledClipPlanes = null;
            if (includeSectioning && !string.IsNullOrWhiteSpace(node.ClipPlanesJson))
                scaledClipPlanes = ScaleClippingPlanesJson(node.ClipPlanesJson, unitScale, response.Warnings, fullTargetPath);

            var redlinesJson = includeRedlines && !string.IsNullOrWhiteSpace(node.RedlinesJson) ? node.RedlinesJson : null;

            var resolvedHidden = new List<ModelItem>();
            var resolvedMaterials = new List<Tuple<ModelItem, SavedViewpointTransferMaterialOverride>>();
            if (includeOverrides && itemIndex != null)
                ResolveViewpointOverrides(node, fullTargetPath, itemIndex, resolvedHidden, resolvedMaterials, response);

            var hasSectioning = !string.IsNullOrWhiteSpace(scaledClipPlanes);
            var hasRedlines = !string.IsNullOrWhiteSpace(redlinesJson);
            var hasResolvedOverrides = resolvedHidden.Count > 0 || resolvedMaterials.Count > 0;
            var action = hasConflict && conflictPolicy == SavedViewpointTransferConstants.ConflictOverwrite ? "overwrite" : "create";

            if (!apply)
            {
                AddPreview(response, node, fullTargetPath, action, hasSectioning, hasRedlines, hasResolvedOverrides, null, previewLimit);
                return;
            }

            var targetFolder = ResolveOrCreateFolder(document.SavedViewpoints, parentFolderPath, true, out var createdFolders);
            response.CreatedFolderCount += createdFolders;
            existingIndex = FindChildViewpointIndex(targetFolder, node.Name);

            SavedViewpoint inserted;
            var sectioningApplied = false;
            var redlinesApplied = 0;
            if ((hasSectioning || hasRedlines || hasResolvedOverrides) && canUseActiveView)
            {
                inserted = CreateRichViewpoint(
                    document, targetFolder, parentFolderPath, node.Name, viewpoint,
                    scaledClipPlanes, redlinesJson, resolvedHidden, resolvedMaterials,
                    fullTargetPath, response, ref viewTouched, out sectioningApplied, out redlinesApplied);
            }
            else
            {
                if ((hasSectioning || hasRedlines || hasResolvedOverrides) && !canUseActiveView)
                    AddWarning(response.Warnings, "ActiveView unavailable: imported camera only for '" + fullTargetPath + "'.");
                var sv = new SavedViewpoint(viewpoint) { DisplayName = node.Name };
                document.SavedViewpoints.AddCopy(targetFolder, sv);
                inserted = FindLastSavedViewpoint(targetFolder, node.Name);
            }

            if (inserted == null)
            {
                response.FailedViewpointCount++;
                AddPreview(response, node, fullTargetPath, "failed", sectioningApplied, hasRedlines, hasResolvedOverrides,
                    "Created viewpoint could not be located.", previewLimit);
                return;
            }

            if (hasConflict && conflictPolicy == SavedViewpointTransferConstants.ConflictOverwrite && existingIndex >= 0)
            {
                // Remove previous viewpoint and move newly created copy to its exact index.
                var insertedIndex = targetFolder.Children.IndexOf(inserted);
                if (insertedIndex > existingIndex)
                {
                    document.SavedViewpoints.RemoveAt(targetFolder, existingIndex);
                    var currentIndex = targetFolder.Children.IndexOf(inserted);
                    if (currentIndex >= 0 && currentIndex != existingIndex)
                        document.SavedViewpoints.Move(targetFolder, currentIndex, targetFolder, existingIndex);
                }
                response.OverwrittenViewpointCount++;
            }
            else
            {
                response.CreatedViewpointCount++;
            }

            if (includeComments && node.Comments != null && node.Comments.Count > 0)
                response.CommentsAppliedCount += ApplyComments(document, inserted, node.Comments);

            if (sectioningApplied) response.SectioningAppliedCount++;
            if (redlinesApplied > 0) response.RedlinesAppliedCount++;
            if (hasResolvedOverrides && canUseActiveView) response.OverridesAppliedViewpointCount++;

            AddPreview(response, node, fullTargetPath, action, sectioningApplied, hasRedlines, hasResolvedOverrides, null, previewLimit);
        }

        private static SavedViewpoint CreateRichViewpoint(
            Document document,
            GroupItem targetFolder,
            string parentFolderPath,
            string name,
            Viewpoint viewpoint,
            string clipPlanesJson,
            string redlinesJson,
            List<ModelItem> resolvedHidden,
            List<Tuple<ModelItem, SavedViewpointTransferMaterialOverride>> resolvedMaterials,
            string fullTargetPath,
            SavedViewpointsSnapshotImportResponse response,
            ref bool viewTouched,
            out bool sectioningApplied,
            out int redlinesApplied)
        {
            sectioningApplied = false;
            redlinesApplied = 0;
            document.CurrentViewpoint.CopyFrom(viewpoint);
            viewTouched = true;

            if (!string.IsNullOrWhiteSpace(clipPlanesJson))
            {
                sectioningApplied = document.ActiveView.TrySetClippingPlanes(clipPlanesJson);
                if (!sectioningApplied)
                    AddWarning(response.Warnings, "Target Navisworks rejected clipping planes for viewpoint '" + fullTargetPath + "'.");
            }
            else
            {
                TrySafe(() => document.ActiveView.TrySetClippingPlanes(DisabledClipPlanesJson));
            }

            if (!string.IsNullOrWhiteSpace(redlinesJson))
                redlinesApplied = RedlineJsonSanitizer.SetSupportedRedlines(document.ActiveView, redlinesJson, response.Warnings);
            else
                TrySafe(() => document.ActiveView.SetRedlines(EmptyRedlinesJson));

            var hasHidden = resolvedHidden.Count > 0;
            var hasMaterials = resolvedMaterials.Count > 0;
            if (!hasHidden && !hasMaterials)
            {
                var sv = new SavedViewpoint(viewpoint) { DisplayName = name };
                document.SavedViewpoints.AddCopy(targetFolder, sv);
                var inserted = FindLastSavedViewpoint(targetFolder, name);
                if (inserted != null)
                    document.SavedViewpoints.ReplaceFromCurrentView(inserted);
                return inserted;
            }

            var newlyHidden = new List<ModelItem>();
            var coloredItems = new List<ModelItem>();
            var priorMaterials = new List<Tuple<ModelItem, Color, double?>>();
            try
            {
                if (hasHidden)
                {
                    foreach (var item in resolvedHidden)
                    {
                        if (!item.IsHidden)
                            newlyHidden.Add(item);
                    }
                    if (newlyHidden.Count > 0)
                        document.Models.SetHidden(newlyHidden, true);
                }

                if (hasMaterials)
                {
                    foreach (var entry in resolvedMaterials)
                    {
                        var item = entry.Item1;
                        CapturePriorTemporaryMaterial(item, priorMaterials);
                        coloredItems.Add(item);
                        var single = new[] { item };
                        var spec = entry.Item2;
                        if (spec.HasColor)
                            document.Models.OverrideTemporaryColor(single, new Color(spec.ColorR, spec.ColorG, spec.ColorB));
                        if (spec.Transparency.HasValue)
                            document.Models.OverrideTemporaryTransparency(single, Math.Max(0, Math.Min(1, spec.Transparency.Value)));
                    }
                }

                return SavedViewpointAppearanceHelper.SaveCurrentViewWithAppearanceOverrides(
                    document,
                    targetFolder,
                    SavedViewpointFolderPath.Parse(parentFolderPath),
                    name,
                    hasMaterials,
                    hasHidden);
            }
            finally
            {
                if (coloredItems.Count > 0)
                {
                    TrySafe(() => document.Models.ResetTemporaryMaterials(coloredItems));
                    foreach (var prior in priorMaterials)
                    {
                        var single = new[] { prior.Item1 };
                        if (prior.Item2 != null)
                            TrySafe(() => document.Models.OverrideTemporaryColor(single, prior.Item2));
                        if (prior.Item3.HasValue)
                            TrySafe(() => document.Models.OverrideTemporaryTransparency(single, prior.Item3.Value));
                    }
                }
                if (newlyHidden.Count > 0)
                    TrySafe(() => document.Models.SetHidden(newlyHidden, false));
            }
        }

        private static void CapturePriorTemporaryMaterial(ModelItem item, List<Tuple<ModelItem, Color, double?>> priorMaterials)
        {
            if (item == null || !item.HasGeometry)
                return;
            try
            {
                var geom = item.Geometry;
                if (geom == null)
                    return;
                Color priorColor = null;
                if (geom.ActiveColor != null && (geom.PermanentColor == null || !geom.ActiveColor.Equals(geom.PermanentColor)))
                    priorColor = geom.ActiveColor;
                double? priorTransp = null;
                if (Math.Abs(geom.ActiveTransparency - geom.PermanentTransparency) > 1e-6)
                    priorTransp = geom.ActiveTransparency;
                if (priorColor != null || priorTransp.HasValue)
                    priorMaterials.Add(Tuple.Create(item, priorColor, priorTransp));
            }
            catch (Exception ex)
            {
                Logger.Warn("SavedViewpointTransferService: failed to capture prior temporary material: " + ex.Message);
            }
        }

        private static void ResolveViewpointOverrides(
            SavedViewpointTransferNode node,
            string fullTargetPath,
            TransferItemIndex<ModelItem> itemIndex,
            List<ModelItem> resolvedHidden,
            List<Tuple<ModelItem, SavedViewpointTransferMaterialOverride>> resolvedMaterials,
            SavedViewpointsSnapshotImportResponse response)
        {
            if (node.HiddenItems != null)
            {
                var seenHidden = new HashSet<ModelItem>();
                foreach (var itemRef in node.HiddenItems)
                {
                    var res = itemIndex.Resolve(itemRef);
                    response.OverrideMatchStats.Record(res.MatchKind);
                    if (res.Matched && res.MatchedItem != null)
                    {
                        if (seenHidden.Add(res.MatchedItem))
                            resolvedHidden.Add(res.MatchedItem);
                    }
                    else
                    {
                        RecordRemapWarning(response, fullTargetPath, "visibility_override", itemRef, res);
                    }
                }
            }

            if (node.MaterialOverrides != null)
            {
                foreach (var mat in node.MaterialOverrides)
                {
                    if (mat == null || mat.Item == null)
                        continue;
                    var res = itemIndex.Resolve(mat.Item);
                    response.OverrideMatchStats.Record(res.MatchKind);
                    if (res.Matched && res.MatchedItem != null)
                        resolvedMaterials.Add(Tuple.Create(res.MatchedItem, mat));
                    else
                        RecordRemapWarning(response, fullTargetPath, "appearance_override", mat.Item, res);
                }
            }
        }

        private static void ExtractOverrides(
            SavedViewpoint saved,
            string relPath,
            int maxOverrides,
            Dictionary<ModelItem, string> pathCache,
            SavedViewpointTransferNode node,
            List<string> warnings)
        {
            var captured = 0;
            if (saved.ContainsVisibilityOverrides)
            {
                TrySafe(() =>
                {
                    var vis = saved.GetVisibilityOverrides();
                    if (vis != null && vis.Hidden != null)
                    {
                        foreach (ModelItem item in vis.Hidden)
                        {
                            if (captured >= maxOverrides)
                            {
                                node.OverridesTruncated = true;
                                break;
                            }
                            node.HiddenItems.Add(BuildModelItemRef(item, pathCache));
                            captured++;
                        }
                    }
                });
            }

            if (saved.ContainsAppearanceOverrides)
            {
                TrySafe(() =>
                {
                    var app = saved.GetAppearanceOverrides();
                    if (app != null && app.MaterialOverrides != null)
                    {
                        foreach (var mat in app.MaterialOverrides)
                        {
                            if (mat == null || mat.Item == null)
                                continue;
                            if (captured >= maxOverrides)
                            {
                                node.OverridesTruncated = true;
                                break;
                            }
                            var dto = new SavedViewpointTransferMaterialOverride
                            {
                                Item = BuildModelItemRef(mat.Item, pathCache),
                                Transparency = mat.Transparency,
                            };
                            if (mat.Color != null)
                            {
                                dto.HasColor = true;
                                dto.ColorR = mat.Color.R;
                                dto.ColorG = mat.Color.G;
                                dto.ColorB = mat.Color.B;
                            }
                            node.MaterialOverrides.Add(dto);
                            captured++;
                        }
                    }
                });
            }

            if (node.OverridesTruncated)
                AddWarning(warnings, "Viewpoint '" + relPath + "' overrides exceeded maxOverrideItemsPerViewpoint (" + maxOverrides + ") and were truncated.");
        }

        private static IEnumerable<TransferModelItemRef> OverrideReferences(IEnumerable<SavedViewpointTransferNode> nodes)
        {
            foreach (var node in nodes)
            {
                if (node?.HiddenItems != null)
                    foreach (var item in node.HiddenItems) yield return item;
                if (node?.MaterialOverrides != null)
                    foreach (var material in node.MaterialOverrides) yield return material?.Item;
            }
        }

        private static TransferItemIndex<ModelItem> ExactIndex(Document document, IEnumerable<TransferModelItemRef> references)
        {
            if (references == null || document?.Models == null) return null;
            return TransferPathIndex.TryBuild(references,
                document.Models.Cast<Model>().Where(m => m?.RootItem != null).Select(m => m.RootItem),
                item => item.Children.Cast<ModelItem>(), item => item.DisplayName, DescribeTarget,
                () => ThrowIfCancelled("matching exact target item paths"));
        }

        private static TransferItemIndex<ModelItem> RootIndex(Document document)
        {
            return TransferItemIndex<ModelItem>.CreateRootsOnly(
                document.Models.Cast<Model>().Where(m => m?.RootItem != null).Select(m => m.RootItem),
                item => new TransferItemCandidate<ModelItem> { Item = item, Name = item.DisplayName, Path = item.DisplayName },
                () => ThrowIfCancelled("matching target roots"));
        }

        /// <summary>
        /// Apply uses the host budget. A dry-run caps the exact search and fallback together at
        /// <see cref="TransferItemIndexBudget.DryRunBudgetMs"/> (#656): when that runs out it returns
        /// an index that answers not_evaluated, warns, and skips the walk on the same document for
        /// a while so the next parts of one transfer do not spend the budget again.
        /// </summary>
        internal static TransferItemIndex<ModelItem> BuildTargetItemIndex(Document document, bool apply, List<string> warnings,
            IEnumerable<TransferModelItemRef> references = null, bool rootsOnly = false)
        {
            if (rootsOnly && apply)
                return RootIndex(document);
            if (apply)
                return ExactIndex(document, references) ?? BuildTargetItemIndex(document);

            // Same Document object, file name and model GUIDs/files: a replaced or other target is not skipped.
            if (!rootsOnly && DryRunIndexSkipMemo.ShouldSkip(id => id.Matches(document), DryRunIndexMemoClock.ElapsedMilliseconds))
            {
                AddWarning(warnings, TransferItemIndexBudget.DryRunSkippedWarning(-1));
                return TransferItemIndex<ModelItem>.CreateNotEvaluated();
            }

            var outer = HostRequestDeadline.Current;
            var index = new TransferItemIndex<ModelItem>();
            try
            {
                if (rootsOnly)
                {
                    using (HostRequestDeadline.BeginWithCap(TransferItemIndexBudget.DryRunBudgetMs))
                        return RootIndex(document);
                }
                using (HostRequestDeadline.BeginWithCap(TransferItemIndexBudget.DryRunBudgetMs))
                {
                    var exact = ExactIndex(document, references);
                    if (exact != null) return exact;
                    FillTargetItemIndex(document, index);
                }
                return index;
            }
            catch (AgentCommandException ex) when (
                ex.ErrorCode == ErrorCodes.RequestTimeout && (outer == null || !outer.ShouldStop))
            {
                // Only the dry-run cap ran out; the request itself still has time to preview the rest.
                if (!rootsOnly)
                    DryRunIndexSkipMemo.Remember(
                        ClashIsolationDocumentIdentity.Capture(document),
                        DryRunIndexMemoClock.ElapsedMilliseconds);
                AddWarning(warnings, TransferItemIndexBudget.DryRunSkippedWarning(index.Count));
                return TransferItemIndex<ModelItem>.CreateNotEvaluated();
            }
        }

        internal static TransferItemIndex<ModelItem> BuildTargetItemIndex(Document document)
        {
            var index = new TransferItemIndex<ModelItem>();
            FillTargetItemIndex(document, index);
            return index;
        }

        private static void FillTargetItemIndex(Document document, TransferItemIndex<ModelItem> index)
        {
            if (document == null || document.Models == null)
                return;

            // Children count too: one parent with a huge child list must not run past the deadline unchecked.
            var steps = 0;
            var stack = new Stack<Tuple<ModelItem, string>>();
            foreach (Model model in document.Models)
            {
                if (model != null && model.RootItem != null)
                    stack.Push(Tuple.Create(model.RootItem, model.RootItem.DisplayName ?? string.Empty));
            }

            while (stack.Count > 0)
            {
                if (++steps % TransferItemIndexBudget.DeadlineCheckInterval == 0)
                    ThrowIfCancelled("building target model item index");

                var current = stack.Pop();
                var item = current.Item1;
                var path = current.Item2;
                index.Add(DescribeTarget(item, path));

                foreach (ModelItem child in item.Children)
                {
                    if (++steps % TransferItemIndexBudget.DeadlineCheckInterval == 0)
                        ThrowIfCancelled("building target model item index");
                    var childName = child.DisplayName ?? string.Empty;
                    var childPath = string.IsNullOrEmpty(path) ? childName : path + "/" + childName;
                    stack.Push(Tuple.Create(child, childPath));
                }
            }
        }

        private static TransferItemCandidate<ModelItem> DescribeTarget(ModelItem item, string path)
        {
            return new TransferItemCandidate<ModelItem>
            {
                InstanceGuid = FormatInstanceGuid(item),
                ElementId = TryExtractElementId(item),
                Path = path,
                Name = item.DisplayName ?? string.Empty,
                ClassName = item.ClassName ?? string.Empty,
                Item = item,
            };
        }

        internal static TransferModelItemRef BuildModelItemRef(ModelItem item, Dictionary<ModelItem, string> pathCache)
        {
            return new TransferModelItemRef
            {
                InstanceGuid = FormatInstanceGuid(item),
                ElementId = TryExtractElementId(item),
                Path = GetModelItemPath(item, pathCache),
                Name = item.DisplayName ?? string.Empty,
                ClassName = item.ClassName ?? string.Empty,
            };
        }

        private static string GetModelItemPath(ModelItem item, Dictionary<ModelItem, string> cache)
        {
            if (item == null)
                return string.Empty;
            if (cache.TryGetValue(item, out var cached))
                return cached;

            var segments = new Stack<string>();
            var cursor = item;
            while (cursor != null)
            {
                if (cache.TryGetValue(cursor, out var knownPrefix))
                {
                    if (!string.IsNullOrEmpty(knownPrefix))
                        segments.Push(knownPrefix);
                    break;
                }
                segments.Push(cursor.DisplayName ?? string.Empty);
                cursor = cursor.Parent;
            }

            var path = string.Join("/", segments.ToArray());
            cache[item] = path;
            return path;
        }

        private static string FormatInstanceGuid(ModelItem item)
        {
            if (item == null)
                return null;
            try
            {
                var g = item.InstanceGuid;
                return g == Guid.Empty ? null : g.ToString("D");
            }
            catch
            {
                return null;
            }
        }

        private static string TryExtractElementId(ModelItem item)
        {
            if (item == null)
                return null;
            try
            {
                var categories = item.PropertyCategories;
                if (categories == null)
                    return null;

                var prop = categories.FindPropertyByName("LcRevitData_Element", "LcRevitPropertyElementId")
                    ?? categories.FindPropertyByDisplayName("Element ID", "Value")
                    ?? categories.FindPropertyByDisplayName("Element", "Id")
                    ?? categories.FindPropertyByName("LcOpDwgEntityAttrib", "LcOpDwgEntityHandle")
                    ?? categories.FindPropertyByDisplayName("AutoCAD", "Entity Handle")
                    ?? categories.FindPropertyByDisplayName("PDMS", "RefNo");

                if (prop == null || prop.Value == null)
                    return null;
                var val = prop.Value.IsDisplayString ? prop.Value.ToDisplayString() : prop.Value.ToString();
                if (string.IsNullOrWhiteSpace(val))
                    return null;
                return val.Trim();
            }
            catch
            {
                return null;
            }
        }

        internal static SavedViewpointTransferCamera ReadCamera(Viewpoint viewpoint)
        {
            if (viewpoint == null)
                return null;
            var cam = new SavedViewpointTransferCamera { RotationA = 1 };
            var hasPose = false;
            TrySafe(() =>
            {
                var pos = viewpoint.Position;
                var rot = viewpoint.Rotation;
                cam.PositionX = pos.X; cam.PositionY = pos.Y; cam.PositionZ = pos.Z;
                cam.RotationA = rot.A; cam.RotationB = rot.B; cam.RotationC = rot.C; cam.RotationD = rot.D;
                hasPose = true;
            });
            if (!hasPose)
                return null;

            TrySafe(() => cam.Projection = viewpoint.Projection == ViewpointProjection.Orthographic ? "orthographic" : "perspective");
            TrySafe(() => cam.NearPlaneDistance = viewpoint.NearPlaneDistance);
            TrySafe(() => cam.FarPlaneDistance = viewpoint.FarPlaneDistance);
            TrySafe(() => cam.AspectRatio = viewpoint.AspectRatio);
            TrySafe(() => cam.HeightField = viewpoint.HeightField);
            TrySafe(() => { if (viewpoint.HasFocalDistance) cam.FocalDistance = viewpoint.FocalDistance; });
            TrySafe(() => { if (viewpoint.HasLinearSpeed) cam.LinearSpeed = viewpoint.LinearSpeed; });
            TrySafe(() => { if (viewpoint.HasAngularSpeed) cam.AngularSpeed = viewpoint.AngularSpeed; });
            TrySafe(() =>
            {
                if (!viewpoint.HasWorldUpVector) return;
                var up = viewpoint.WorldUpVector;
                cam.WorldUpX = up.X; cam.WorldUpY = up.Y; cam.WorldUpZ = up.Z;
                cam.HasWorldUpVector = true;
            });
            TrySafe(() => { if (viewpoint.HasRenderStyle) cam.RenderStyle = viewpoint.RenderStyle.ToString(); });
            TrySafe(() => { if (viewpoint.HasLighting) cam.Lighting = viewpoint.Lighting.ToString(); });
            TrySafe(() =>
            {
                if (!viewpoint.HasViewer) return;
                cam.ViewerCameraMode = viewpoint.ViewerCameraMode == CameraMode.ThirdPerson ? "ThirdPerson" : "FirstPerson";
                cam.ViewerAvatar = viewpoint.ViewerAvatar;
            });
            return cam;
        }

        internal static Viewpoint BuildViewpoint(SavedViewpointTransferCamera cam, double scale, out string error)
        {
            error = null;
            if (cam == null)
            {
                error = "Missing camera payload.";
                return null;
            }
            try
            {
                var isOrtho = string.Equals(cam.Projection, "orthographic", StringComparison.OrdinalIgnoreCase);
                var vp = new Viewpoint
                {
                    Position = new Point3D(cam.PositionX * scale, cam.PositionY * scale, cam.PositionZ * scale),
                    Rotation = new Rotation3D(cam.RotationA, cam.RotationB, cam.RotationC, cam.RotationD),
                    Projection = isOrtho ? ViewpointProjection.Orthographic : ViewpointProjection.Perspective,
                };
                if (cam.NearPlaneDistance.HasValue && cam.NearPlaneDistance.Value > 0) TrySafe(() =>
                    vp.NearPlaneDistance = cam.NearPlaneDistance.Value * scale);
                if (cam.FarPlaneDistance.HasValue && cam.FarPlaneDistance.Value > 0) TrySafe(() => vp.FarPlaneDistance = cam.FarPlaneDistance.Value * scale);
                if (cam.AspectRatio.HasValue && cam.AspectRatio.Value > 0) TrySafe(() => vp.AspectRatio = cam.AspectRatio.Value);
                if (cam.HeightField.HasValue && cam.HeightField.Value > 0)
                    TrySafe(() => vp.HeightField = isOrtho ? cam.HeightField.Value * scale : cam.HeightField.Value);
                if (cam.FocalDistance.HasValue && cam.FocalDistance.Value > 0) TrySafe(() => vp.FocalDistance = cam.FocalDistance.Value * scale);
                if (cam.LinearSpeed.HasValue && cam.LinearSpeed.Value > 0) TrySafe(() => vp.LinearSpeed = cam.LinearSpeed.Value * scale);
                if (cam.AngularSpeed.HasValue && cam.AngularSpeed.Value > 0) TrySafe(() => vp.AngularSpeed = cam.AngularSpeed.Value);
                if (cam.HasWorldUpVector)
                    TrySafe(() => vp.WorldUpVector = new UnitVector3D(cam.WorldUpX, cam.WorldUpY, cam.WorldUpZ));
                if (!string.IsNullOrWhiteSpace(cam.RenderStyle) && Enum.TryParse(cam.RenderStyle, true, out ViewpointRenderStyle rs))
                    TrySafe(() => vp.RenderStyle = rs);
                if (!string.IsNullOrWhiteSpace(cam.Lighting) && Enum.TryParse(cam.Lighting, true, out ViewpointLighting lt))
                    TrySafe(() => vp.Lighting = lt);
                if (!string.IsNullOrWhiteSpace(cam.ViewerCameraMode) && Enum.TryParse(cam.ViewerCameraMode, true, out CameraMode cm))
                    TrySafe(() => vp.ViewerCameraMode = cm);
                if (!string.IsNullOrWhiteSpace(cam.ViewerAvatar))
                    TrySafe(() => vp.ViewerAvatar = cam.ViewerAvatar);
                return vp;
            }
            catch (Exception ex)
            {
                error = "Invalid camera data: " + ex.Message;
                return null;
            }
        }

        private static readonly PropertyInfo SavedViewpointRedlinesProperty = typeof(SavedViewpoint).GetProperty("Redlines");
        private static readonly ConstructorInfo CommentAuthorCtor = typeof(Comment)
            .GetConstructors()
            .FirstOrDefault(c => c.GetParameters().Length == 3);

        private static bool HasRedlines(SavedViewpoint saved)
        {
            if (saved == null)
                return false;
            if (SavedViewpointRedlinesProperty == null)
                return true; // Navisworks 2027+: probe via ActiveView.GetRedlines()
            try
            {
                var list = SavedViewpointRedlinesProperty.GetValue(saved, null);
                if (list == null)
                    return false;
                var sizeMethod = list.GetType().GetMethod("Size", Type.EmptyTypes);
                if (sizeMethod == null)
                    return true;
                var sizeObj = sizeMethod.Invoke(list, null);
                return sizeObj != null && Convert.ToInt32(sizeObj, CultureInfo.InvariantCulture) > 0;
            }
            catch
            {
                return false;
            }
        }

        private static bool HasNonEmptyRedlinesJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return false;
            try
            {
                var obj = JObject.Parse(json);
                var values = obj["Values"] as JArray;
                return values != null && values.Count > 0;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsClippingPlanesEnabled(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return false;
            try
            {
                var obj = JObject.Parse(json);
                if (obj["Enabled"] != null && obj["Enabled"].Value<bool>())
                    return true;
                var planes = obj["Planes"] as JArray;
                return planes != null && planes.Any(p => p["Enabled"] != null && p["Enabled"].Value<bool>());
            }
            catch
            {
                return false;
            }
        }

        private static string ScaleClippingPlanesJson(string json, double scale, List<string> warnings, string targetPath)
        {
            if (Math.Abs(scale - 1.0) <= 1e-9)
                return json;
            try
            {
                var root = JObject.Parse(json);
                var box = root["OrientedBox"]?["Box"] as JArray;
                if (box != null)
                {
                    foreach (var corner in box.OfType<JArray>())
                    {
                        for (var i = 0; i < corner.Count; i++)
                            corner[i] = corner[i].Value<double>() * scale;
                    }
                }
                var planes = root["Planes"] as JArray;
                if (planes != null)
                {
                    foreach (var plane in planes.OfType<JObject>())
                    {
                        if (plane["Distance"] != null)
                            plane["Distance"] = plane["Distance"].Value<double>() * scale;
                    }
                }
                return root.ToString(Formatting.None);
            }
            catch (Exception ex)
            {
                AddWarning(warnings, "Could not unit-scale sectioning for '" + targetPath + "': " + ex.Message);
                return json;
            }
        }

        internal static void ReadComments(SavedItem item, List<SavedViewpointTransferComment> target)
        {
            if (item == null || item.Comments == null)
                return;
            foreach (Comment comment in item.Comments)
            {
                if (comment == null)
                    continue;
                target.Add(new SavedViewpointTransferComment
                {
                    Body = comment.Body ?? string.Empty,
                    Status = comment.Status.ToString(),
                    Author = ReadCommentAuthor(comment),
                    CreationDateUtc = comment.CreationDate == DateTime.MinValue ? (DateTime?)null : comment.CreationDate.ToUniversalTime(),
                });
            }
        }

        private static string ReadCommentAuthor(Comment comment)
        {
            object author = comment.Author;
            if (author == null)
                return string.Empty;
            if (author is string s)
                return s;
            var displayProp = author.GetType().GetProperty("DisplayName");
            if (displayProp != null)
            {
                var display = displayProp.GetValue(author, null) as string;
                if (!string.IsNullOrWhiteSpace(display))
                    return display;
            }
            return author.ToString() ?? string.Empty;
        }

        private static int ApplyComments(Document document, SavedItem targetItem, List<SavedViewpointTransferComment> comments)
        {
            var added = 0;
            foreach (var c in comments)
            {
                if (c == null)
                    continue;
                if (!Enum.TryParse(c.Status, true, out CommentStatus status))
                    status = CommentStatus.New;
                var comment = CreateComment(c.Body ?? string.Empty, status, c.Author);
                document.SavedViewpoints.AddComment(targetItem, comment);
                added++;
            }
            return added;
        }

        internal static Comment CreateComment(string body, CommentStatus status, string author)
        {
            if (!string.IsNullOrWhiteSpace(author) && CommentAuthorCtor != null)
            {
                try
                {
                    var thirdParam = CommentAuthorCtor.GetParameters()[2].ParameterType;
                    if (thirdParam == typeof(string))
                        return (Comment)CommentAuthorCtor.Invoke(new object[] { body, status, author });
                    var assignee = Activator.CreateInstance(thirdParam, new object[] { author });
                    return (Comment)CommentAuthorCtor.Invoke(new object[] { body, status, assignee });
                }
                catch (Exception ex)
                {
                    Logger.Warn("SavedViewpointTransferService: failed to set comment author: " + ex.Message);
                }
            }
            return new Comment(body, status);
        }

        private static GroupItem FindGroupByPath(GroupItem root, string normalizedPath)
        {
            if (root == null)
                return null;
            if (string.IsNullOrEmpty(normalizedPath))
                return root;

            var current = root;
            foreach (var segment in normalizedPath.Split('/'))
            {
                GroupItem next = null;
                foreach (SavedItem child in current.Children)
                {
                    if (child is GroupItem g && string.Equals(g.DisplayName, segment, StringComparison.OrdinalIgnoreCase))
                    {
                        next = g;
                        break;
                    }
                }
                if (next == null)
                    return null;
                current = next;
            }
            return current;
        }

        private static GroupItem ResolveOrCreateFolder(DocumentSavedViewpoints savedViewpoints, string normalizedPath, bool createMissing, out int createdCount)
        {
            createdCount = 0;
            GroupItem current = savedViewpoints.RootItem;
            if (string.IsNullOrEmpty(normalizedPath))
                return current;

            foreach (var segment in normalizedPath.Split('/'))
            {
                GroupItem next = null;
                foreach (SavedItem child in current.Children)
                {
                    if (child is GroupItem g && string.Equals(g.DisplayName, segment, StringComparison.OrdinalIgnoreCase))
                    {
                        next = g;
                        break;
                    }
                }
                if (next == null)
                {
                    if (!createMissing)
                        return null;
                    var folder = new FolderItem { DisplayName = segment };
                    savedViewpoints.AddCopy(current, folder);
                    createdCount++;
                    next = current.Children.OfType<GroupItem>().LastOrDefault(g => string.Equals(g.DisplayName, segment, StringComparison.OrdinalIgnoreCase));
                    if (next == null)
                        throw new AgentCommandException(ErrorCodes.CommandFailed, "Failed to create saved viewpoints folder: " + segment);
                }
                current = next;
            }
            return current;
        }

        private static int FindChildViewpointIndex(GroupItem folder, string name)
        {
            if (folder == null)
                return -1;
            for (var i = 0; i < folder.Children.Count; i++)
            {
                if (folder.Children[i] is SavedViewpoint sv && string.Equals(sv.DisplayName, name, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        private static SavedViewpoint FindLastSavedViewpoint(GroupItem folder, string name)
        {
            return folder?.Children.OfType<SavedViewpoint>()
                .LastOrDefault(v => string.Equals(v.DisplayName, name, StringComparison.OrdinalIgnoreCase));
        }

        internal static double ResolveUnitScale(string sourceUnits, Units targetUnits, List<string> warnings)
        {
            if (string.IsNullOrWhiteSpace(sourceUnits))
                return 1.0;
            if (!TryParseDocumentUnits(sourceUnits, out var parsedSource))
            {
                AddWarning(warnings, "Unrecognized sourceUnits '" + sourceUnits + "'; coordinates imported without unit conversion.");
                return 1.0;
            }
            if (parsedSource == targetUnits)
                return 1.0;
            var factor = UnitConversion.ScaleFactor(parsedSource, targetUnits);
            AddWarning(warnings, "Converted coordinates from " + sourceUnits + " to " + FormatDocumentUnits(targetUnits) + " (scale=" + factor.ToString("G6",
                CultureInfo.InvariantCulture) + ").");
            return factor;
        }

        internal static string FormatDocumentUnits(Units units)
        {
            switch (units)
            {
                case Units.Meters: return "m";
                case Units.Centimeters: return "cm";
                case Units.Millimeters: return "mm";
                case Units.Feet: return "ft";
                case Units.Inches: return "in";
                default: return units.ToString();
            }
        }

        private static bool TryParseDocumentUnits(string value, out Units units)
        {
            switch ((value ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "m":
                case "meters": units = Units.Meters; return true;
                case "cm":
                case "centimeters": units = Units.Centimeters; return true;
                case "mm":
                case "millimeters": units = Units.Millimeters; return true;
                case "ft":
                case "feet": units = Units.Feet; return true;
                case "in":
                case "inches": units = Units.Inches; return true;
                default: return Enum.TryParse(value, true, out units);
            }
        }

        private static void PlanExportActivationCaptures(
            GroupItem group,
            string parentRelPath,
            bool hasViewFilter,
            List<string> viewpointNames,
            string namePrefix,
            SavedViewpointExportModelState state)
        {
            if (group == null || state == null)
                return;
            if (state.PlannedCaptureVisibility && state.PlannedCaptureAppearance)
                return;

            foreach (SavedItem child in group.Children)
            {
                if (state.PlannedCaptureVisibility && state.PlannedCaptureAppearance)
                    return;

                if (child is GroupItem folder)
                {
                    var relPath = SavedViewpointTransferHelper.CombinePath(parentRelPath, folder.DisplayName ?? string.Empty);
                    PlanExportActivationCaptures(folder, relPath, hasViewFilter, viewpointNames, namePrefix, state);
                }
                else if (child is SavedViewpoint saved)
                {
                    ThrowIfCancelled("planning saved viewpoints snapshot export");
                    var name = saved.DisplayName ?? string.Empty;
                    var relPath = SavedViewpointTransferHelper.CombinePath(parentRelPath, name);
                    if (hasViewFilter && !SavedViewpointTransferHelper.MatchesViewpointFilter(name, relPath, viewpointNames, namePrefix))
                        continue;
                    if (!HasRedlines(saved))
                        continue;
                    if (!saved.ContainsVisibilityOverrides && !saved.ContainsAppearanceOverrides)
                        continue;
                    if (saved.Viewpoint == null)
                        continue;

                    if (saved.ContainsVisibilityOverrides)
                        state.PlannedCaptureVisibility = true;
                    if (saved.ContainsAppearanceOverrides)
                        state.PlannedCaptureAppearance = true;
                }
            }
        }

        private static void RestoreViewState(Document document, Viewpoint originalViewpoint, string originalClipPlanes, string originalRedlines)
        {
            if (originalViewpoint != null)
                TrySafe(() => document.CurrentViewpoint.CopyFrom(originalViewpoint));
            if (!string.IsNullOrEmpty(originalClipPlanes))
                TrySafe(() => document.ActiveView.TrySetClippingPlanes(originalClipPlanes));
            if (!string.IsNullOrEmpty(originalRedlines))
                TrySafe(() => document.ActiveView.SetRedlines(originalRedlines));
        }

        private static void RecordRemapWarning(
            SavedViewpointsSnapshotImportResponse response,
            string ownerPath,
            string context,
            TransferModelItemRef itemRef,
            TransferItemResolution<ModelItem> res)
        {
            response.TotalNeedsRemapCount++;
            if (response.NeedsRemap.Count >= SavedViewpointTransferConstants.MaxNeedsRemapWarnings)
            {
                response.NeedsRemapTruncated = true;
                return;
            }
            response.NeedsRemap.Add(new TransferItemRemapWarning
            {
                OwnerPath = ownerPath,
                Context = context,
                Reason = res.MatchKind,
                SourceGuid = itemRef?.InstanceGuid,
                SourceElementId = itemRef?.ElementId,
                SourcePath = itemRef?.Path,
                SourceName = itemRef?.Name,
                CandidateCount = res.CandidateCount,
            });
        }

        private static void AddPreview(
            SavedViewpointsSnapshotImportResponse response,
            SavedViewpointTransferNode node,
            string targetPath,
            string action,
            bool hasSectioning,
            bool hasRedlines,
            bool hasOverrides,
            string warning,
            int previewLimit)
        {
            if (response.Preview.Count >= previewLimit)
            {
                response.PreviewTruncated = true;
                return;
            }
            response.Preview.Add(new SavedViewpointTransferItemOutcome
            {
                Type = node.Type,
                Name = node.Name,
                SourcePath = node.RelativePath,
                TargetPath = targetPath,
                Action = action,
                HasSectioning = hasSectioning,
                HasRedlines = hasRedlines,
                CommentCount = node.Comments == null ? 0 : node.Comments.Count,
                HasOverrides = hasOverrides,
                Warning = warning,
            });
        }

        private static void AddWarning(List<string> warnings, string message)
        {
            if (warnings != null && !string.IsNullOrWhiteSpace(message) && !warnings.Contains(message))
                warnings.Add(message);
        }

        private static bool TryGetStopReason(out string stopReason)
        {
            var d = HostRequestDeadline.Current;
            stopReason = d != null &&
                d.ShouldStop ? (d.IsCancelled ? TransferImportPartialHelper.StopReasonCancelled : TransferImportPartialHelper.StopReasonTimeout) : null;
            return stopReason != null;
        }

        private static void ThrowIfCancelled(string stage)
        {
            var deadline = HostRequestDeadline.Current;
            if (deadline == null || !deadline.ShouldStop)
                return;
            if (deadline.IsCancelled)
                throw new AgentCommandException(ErrorCodes.OperationCancelled, stage + " was cancelled.");
            throw new AgentCommandException(ErrorCodes.RequestTimeout, stage + " exceeded the host time budget.");
        }

        private static void TrySafe(Action action)
        {
            try { action(); }
            catch (Exception ex) { Logger.Warn("SavedViewpointTransferService: " + ex.Message); }
        }
    }
}
