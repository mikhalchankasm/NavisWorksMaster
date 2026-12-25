using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Interop;
using NavisHelper.Agent.Contracts;
using NavisHelper.Core;
using Newtonsoft.Json.Linq;

namespace NavisHelper.Agent.Services
{
    internal sealed partial class DocumentCommandService
    {
        private const string MarkupSelectionCurrentSelectionSource = "current_selection";

        public MarkupSelectionResponse MarkupSelection(Document document, MarkupSelectionRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            if (document.ActiveView == null || document.CurrentViewpoint == null)
                throw new AgentCommandException(ErrorCodes.NoActiveView, "There is no active view.");
            if (document.SavedViewpoints == null || document.SavedViewpoints.RootItem == null)
                throw new AgentCommandException(ErrorCodes.SavedViewpointNotFound, "The active document has no saved viewpoints collection.");

            var source = NormalizeMarkupSelectionSource(request.Source);
            var name = NormalizeMarkupViewpointName(request.Name);
            if (string.IsNullOrWhiteSpace(name))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "Viewpoint name is required.");

            string labelText;
            try { labelText = MarkupLabelTextHelper.Validate(request.LabelText); }
            catch (ArgumentException ex) { throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message); }

            var worldBoxes = ValidateMarkupWorldBoxes(request);
            var hasWorldBoxes = worldBoxes.Count > 0;
            var selectedItems = document.CurrentSelection.SelectedItems;
            var selectionItems = selectedItems == null || selectedItems.Count == 0
                ? new List<ModelItem>()
                : selectedItems.Cast<ModelItem>().ToList();
            if (selectionItems.Count == 0 && !hasWorldBoxes)
                throw new AgentCommandException(ErrorCodes.NoSelection, "There is no active selection to mark up.");

            var apply = request.Apply == true;
            var overwrite = request.Overwrite == true;
            var autoTopView = request.AutoTopView.GetValueOrDefault(true);
            var currentViewWorldBoxes = hasWorldBoxes && !autoTopView;
            var fitToSelection = !currentViewWorldBoxes && request.FitToSelection.GetValueOrDefault(true);
            var minScreenRadiusPixels = request.MinScreenRadiusPixels.GetValueOrDefault(8);
            if (minScreenRadiusPixels < 1 || minScreenRadiusPixels > 200)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "minScreenRadiusPixels must be from 1 to 200.");
            var fitMarginFactor = NormalizeMarkupFitMarginFactor(request.FitMarginFactor);
            var folderPath = NormalizeFolderPath(request.FolderPath);
            var style = SelectionMarkupViewpointService.CreateStyle(
                request.EllipseColor,
                request.Thickness,
                request.PaddingFactor,
                request.MinRadiusPixels,
                request.MinMarkSizeMm,
                request.MarkSoloMinSizeMm,
                request.MarkMergeGapMm,
                request.MarkStyle,
                request.ArrowCallout,
                request.ArrowLengthMm,
                request.TargetCrosshair,
                request.HatchAngleDeg,
                request.HatchSpacingPx,
                request.HatchSpacingMm,
                request.HatchThickness,
                request.HatchLinesPerZone,
                request.MinHatchLinesPerZone);
            style.LabelText = labelText;
            var clusterPlan = SelectionViewpointClusterService.Build(selectionItems, request);
            if (!hasWorldBoxes && (clusterPlan.Clusters.Count == 0 || clusterPlan.Clusters.Any(cluster => cluster.Bounds == null)))
                throw new AgentCommandException(ErrorCodes.NoSelection, "Unable to determine the bounding box of the active selection.");
            if (hasWorldBoxes && clusterPlan.Clusters.Count == 0)
            {
                // A box-only plan: Build returned before assigning a mode, and validation
                // already required none, so report the mode that actually ran.
                clusterPlan.Clusters.Add(new SelectionViewpointCluster());
                clusterPlan.ClusterBy = SelectionClusterModes.None;
            }
            foreach (var cluster in clusterPlan.Clusters)
                SelectionMarkupViewpointService.ValidateGroupingSafety(cluster.Items, style);
            var clusterCapApplied = clusterPlan.ClusterCapApplied;
            var usesArrowCallouts = style.ArrowCallout || string.Equals(style.MarkStyle, MarkupRedlineJsonBuilder.ArrowStyle, StringComparison.Ordinal);
            var effectiveFitMarginFactor = fitMarginFactor;
            if (fitToSelection && usesArrowCallouts)
            {
                // Reserve enough frame space for the padded mark plus the callout.
                // Explicit lengths may be clamped as high as 15% of HeightField.
                var arrowHeightFraction = style.ArrowLengthMm <= 1e-9 ? 0.08 : 0.15;
                var requiredFitMargin = (1.0 + style.PaddingFactor) / (0.97 - 2.0 * arrowHeightFraction) - 1.0;
                effectiveFitMarginFactor = Math.Max(effectiveFitMarginFactor, Math.Min(requiredFitMargin, 5.0));
            }

            var viewpointNames = clusterPlan.Clusters
                .Select((cluster, index) => BuildClusterViewpointName(name, index + 1, clusterPlan.Clusters.Count))
                .ToList();

            GroupItem targetFolder;
            bool folderExists;
            int createdFolderCount;
            SavedViewpointNode targetNode = null;
            if (!string.IsNullOrEmpty(request.ItemId))
            {
                var matches = BuildSavedViewpointNodes(document.SavedViewpoints.RootItem)
                    .Where(node => string.Equals(node.Info.ItemId, request.ItemId, StringComparison.Ordinal)
                        || (node.Item is SavedViewpoint && request.ItemId.StartsWith("sv-guid:", StringComparison.Ordinal)
                            && MarkupViewpointRules.StableId(node.Item.Guid) == request.ItemId)).Take(2).ToList();
                if (matches.Count > 1)
                    throw new AgentCommandException(ErrorCodes.SavedItemAmbiguous, "The saved viewpoint identifier is not unique.");
                targetNode = matches.SingleOrDefault();
                var error = MarkupViewpointRules.TargetError(overwrite, clusterPlan.Clusters.Count, name, folderPath, targetNode?.Info);
                if (error != null)
                    throw new AgentCommandException(error, "itemId requires overwrite, one cluster and an existing SavedViewpoint with exact name/folderPath. Refresh list_saved_viewpoints.");
                targetFolder = targetNode.Parent;
                folderExists = true;
                createdFolderCount = 0;
            }
            else
            {
                ValidateMarkupFolder(document.SavedViewpoints.RootItem, folderPath);
                if (!TryResolveSavedViewpointFolder(document.SavedViewpoints, folderPath, false,
                    out targetFolder, out folderExists, out createdFolderCount))
                    targetFolder = document.SavedViewpoints.RootItem;
            }

            var nameConflict = folderExists && viewpointNames.Any(viewpointName => SavedItemExists(targetFolder, viewpointName));
            if (targetNode == null && overwrite && folderExists)
                ValidateOverwriteTargets(targetFolder, viewpointNames);
            if (apply && nameConflict && !overwrite)
                throw new AgentCommandException(ErrorCodes.ViewpointNameConflict, "Viewpoint with the same name already exists in the target folder.");

            var response = new MarkupSelectionResponse
            {
                LabelText = labelText,
                LabelCount = apply && labelText != null ? (int?)0 : null,
                Apply = apply,
                Name = name,
                FolderPath = folderPath,
                Path = string.IsNullOrWhiteSpace(folderPath) ? name : folderPath + "/" + name,
                Source = source,
                AutoTopView = autoTopView,
                FitToSelection = fitToSelection,
                FitMarginFactor = effectiveFitMarginFactor,
                MarkStyle = style.MarkStyle,
                ArrowCallout = style.ArrowCallout,
                ArrowLengthMm = style.ArrowLengthMm,
                TargetCrosshair = style.TargetCrosshair,
                MarkSoloMinSizeMm = style.MarkSoloMinSizeMm,
                MarkMergeGapMm = style.MarkMergeGapMm,
                SelectedItemCount = selectionItems.Count,
                NameConflict = nameConflict,
                Overwrite = overwrite,
                FolderExists = folderExists,
                ClusterBy = clusterPlan.ClusterBy,
                ClusterCount = clusterPlan.Clusters.Count,
                DroppedClusterCount = clusterPlan.DroppedClusterCount,
                UncoveredItemCount = clusterPlan.UncoveredItemCount,
            };
            AddSelectionClusterInfo(response.Clusters, clusterPlan.Clusters, viewpointNames, folderPath);
            foreach (var warning in clusterPlan.Warnings)
                response.Warnings.Add(warning);
            if (currentViewWorldBoxes && request.FitToSelection == true)
                response.Warnings.Add("fitToSelection was ignored for current-view worldBoxes to preserve the active camera.");
            if (clusterCapApplied)
                response.Warnings.Add("Cluster output was capped; the arrowCallout setting was preserved without automatic override.");
            if (effectiveFitMarginFactor > fitMarginFactor + 1e-9)
                response.Warnings.Add("fitMarginFactor was increased to reserve visible frame space for arrow callouts.");

            if (!apply)
            {
                if (currentViewWorldBoxes)
                {
                    var preview = SelectionMarkupViewpointService.BuildGeometry(clusterPlan.Clusters[0].Items,
                        document.CurrentViewpoint.CreateCopy(), document.ActiveView, style, worldBoxes, true, minScreenRadiusPixels);
                    response.WorldBoxProjections = preview.WorldBoxProjections;
                    foreach (var warning in preview.Warnings) AddUniqueWarning(response.Warnings, warning);
                    response.Warnings.Add("Dry-run projected current-view world boxes without changing the view or saving markup.");
                }
                else
                    response.Warnings.Add("Dry-run did not change the active view or calculate projected frame geometry. Pass apply=true to create the markup viewpoint.");
                if (nameConflict && !overwrite)
                    response.Warnings.Add("A viewpoint with the same name already exists in the target folder; apply=true will fail.");
                else if (nameConflict)
                    response.Warnings.Add("An existing viewpoint with the same name will be updated in place because overwrite=true.");
                return response;
            }

            if (targetNode == null && !currentViewWorldBoxes && !TryResolveSavedViewpointFolder(document.SavedViewpoints, folderPath, true,
                out targetFolder, out folderExists, out createdFolderCount))
                throw new AgentCommandException(ErrorCodes.CommandFailed, "Unable to resolve the target viewpoint folder.");

            BoundingBox3D worldBoxesBounds = null;
            if (hasWorldBoxes && !currentViewWorldBoxes)
            {
                worldBoxesBounds = new BoundingBox3D(
                    new Point3D(worldBoxes.Min(box => box.Min.X), worldBoxes.Min(box => box.Min.Y), worldBoxes.Min(box => box.Min.Z)),
                    new Point3D(worldBoxes.Max(box => box.Max.X), worldBoxes.Max(box => box.Max.Y), worldBoxes.Max(box => box.Max.Z)));
            }

            for (var index = 0; index < clusterPlan.Clusters.Count; index++)
            {
                var cluster = clusterPlan.Clusters[index];
                if (!currentViewWorldBoxes)
                    ApplyMarkupSelectionCamera(document, MergeBounds(cluster.Bounds, worldBoxesBounds), autoTopView, fitToSelection, effectiveFitMarginFactor);
                if (autoTopView && request.PreserveSectioning != true)
                    SectionBoxHelper.Disable();

                // Fitted paths use the snapshot: the viewer can still show the previous cluster.
                // Current-view world boxes use the unchanged viewer for exact API projection.
                var geometry = SelectionMarkupViewpointService.BuildGeometry(cluster.Items,
                    document.CurrentViewpoint.CreateCopy(), document.ActiveView, style, worldBoxes, currentViewWorldBoxes, minScreenRadiusPixels);
                response.WorldBoxProjections = geometry.WorldBoxProjections;
                foreach (var warning in geometry.Warnings)
                    AddUniqueWarning(response.Warnings, warning);
                if (geometry.MarkCount == 0)
                    throw new AgentCommandException(ErrorCodes.CommandFailed,
                        currentViewWorldBoxes ? "No marks could be projected into the active camera. " + string.Join(" ", geometry.Warnings)
                            : "No selected items in cluster " + (index + 1).ToString() + " could be projected into the active camera for markup.");
                if (targetNode == null && currentViewWorldBoxes && index == 0 && !TryResolveSavedViewpointFolder(document.SavedViewpoints, folderPath, true,
                    out targetFolder, out folderExists, out createdFolderCount))
                    throw new AgentCommandException(ErrorCodes.CommandFailed, "Unable to resolve the target viewpoint folder.");

                RedlineJsonSanitizer.SetSupportedRedlines(document.ActiveView, geometry.RedlinesJson, response.Warnings);
                document.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All);
                var saved = SaveCurrentViewpointUsingCreateViewpointPath(document, folderPath, viewpointNames[index], overwrite, targetNode?.Item as SavedViewpoint);
                if (labelText != null)
                {
                    try
                    {
                        var readback = RedlineJsonSanitizer.ParseCollection(document.ActiveView.GetRedlines());
                        var values = readback["Values"] as JArray;
                        if ((string)readback["Type"] != "RedlineCollection" || values == null)
                            throw new InvalidOperationException("Native redline collection is unavailable.");
                        if (values.Any(value => !(value is JObject) || value["Type"]?.Type != JTokenType.String ||
                            ((string)value["Type"] == "RedlineText" && value["Text"]?.Type != JTokenType.String)))
                            throw new InvalidOperationException("Invalid native redline entry.");
                        var texts = values.Cast<JObject>().Where(value => (string)value["Type"] == "RedlineText")
                            .Select(value => value["Text"]?.Type == JTokenType.String ? (string)value["Text"] : null);
                        var count = MarkupLabelTextHelper.CountReadbackMatches(labelText, texts, geometry.MarkCount, out var warning);
                        response.LabelCount = response.LabelCount.HasValue ? response.LabelCount + count : null;
                        if (warning != null) AddUniqueWarning(response.Warnings, warning);
                    }
                    catch (Exception ex)
                    {
                        response.LabelCount = null;
                        AddUniqueWarning(response.Warnings, "Active-view label readback unavailable: " + ex.Message);
                    }
                }
                if (clusterPlan.Clusters.Count == 1)
                {
                    response.ItemId = saved.ItemId;
                    response.StableItemId = saved.StableItemId;
                    response.Path = response.Clusters[0].ViewpointPath = saved.Path;
                    response.Name = response.Clusters[0].ViewpointName = saved.Name;
                    response.FolderPath = saved.ParentPath;
                }
                response.MarkCount = response.MarkCount.GetValueOrDefault() + geometry.MarkCount;
                response.SoloMarkCount = response.SoloMarkCount.GetValueOrDefault() + geometry.SoloMarkCount;
                response.MergedMarkCount = response.MergedMarkCount.GetValueOrDefault() + geometry.MergedMarkCount;
                response.EllipseCount = response.EllipseCount.GetValueOrDefault() + geometry.EllipseCount;
                response.ArrowCount = response.ArrowCount.GetValueOrDefault() + geometry.ArrowCount;
                if (usesArrowCallouts && geometry.ArrowCount < geometry.MarkCount)
                    AddUniqueWarning(response.Warnings, "Some arrow callouts were omitted because the active camera had insufficient visible frame space.");
                response.SkippedItemCount = response.SkippedItemCount.GetValueOrDefault() + geometry.SkippedItemCount;
            }

            response.CreatedFolderCount = createdFolderCount;
            response.Created = true;
            if (labelText != null)
                response.Warnings.Add("Label readback covers only the active view; saved text after reactivation has not been verified (L3 deferred).");
            response.Warnings.Add("Viewpoint was saved through the create_viewpoint-compatible path and then updated with the active redlines. Verify redlines by activating it in a clean session.");
            if (response.SkippedItemCount.GetValueOrDefault() > 0)
                response.Warnings.Add(response.SkippedItemCount.Value.ToString() + " selected item(s) had no usable bounding box or were outside the camera projection and received no frame.");
            return response;
        }

        public LiveMarkersResponse LiveMarkers(Document document, LiveMarkersRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (request == null)
                throw new ArgumentNullException(nameof(request));

            var apply = request.Apply == true;
            var visible = request.Visible.GetValueOrDefault(true);
            var style = NormalizeLiveMarkerStyle(request.Style);
            var markerRadiusPixels = request.MarkerRadiusPixels.GetValueOrDefault(10);
            if (markerRadiusPixels < 5 || markerRadiusPixels > 200)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "markerRadiusPixels must be from 5 to 200.");
            var markSoloMinSizeMm = NormalizeNonNegativeMarkupDistanceMm(request.MarkSoloMinSizeMm, 1500, "markSoloMinSizeMm");
            var markMergeGapMm = NormalizeNonNegativeMarkupDistanceMm(request.MarkMergeGapMm, 1000, "markMergeGapMm");
            var selectedItems = document.CurrentSelection == null
                ? new List<ModelItem>()
                : document.CurrentSelection.SelectedItems.Cast<ModelItem>().Where(item => item != null).ToList();

            var response = new LiveMarkersResponse
            {
                Apply = apply,
                Visible = visible,
                Active = global::NavisHelper.ClashMarkerTool.IsActive,
                Persistent = false,
                Style = style,
                MarkerRadiusPixels = markerRadiusPixels,
                MarkSoloMinSizeMm = markSoloMinSizeMm,
                MarkMergeGapMm = markMergeGapMm,
                SelectedItemCount = selectedItems.Count,
            };

            if (!visible)
            {
                if (apply)
                    global::NavisHelper.ClashMarkerTool.Hide();
                response.Active = apply ? false : global::NavisHelper.ClashMarkerTool.IsActive;
                response.Warnings.Add("Live overlay markers are runtime-only and are not stored in saved viewpoints or Navisworks files.");
                return response;
            }

            if (selectedItems.Count == 0)
                throw new AgentCommandException(ErrorCodes.NoSelection, "Select at least one model item before planning live markers.");

            var bounds = new List<MarkupFrameBounds>();
            foreach (var item in selectedItems)
            {
                try
                {
                    var box = item.BoundingBox();
                    if (box == null)
                    {
                        response.SkippedItemCount++;
                        continue;
                    }

                    bounds.Add(new MarkupFrameBounds
                    {
                        MinX = box.Min.X,
                        MinY = box.Min.Y,
                        MinZ = box.Min.Z,
                        MaxX = box.Max.X,
                        MaxY = box.Max.Y,
                        MaxZ = box.Max.Z,
                    });
                }
                catch
                {
                    response.SkippedItemCount++;
                }
            }

            var groups = MarkupFrameGroupingHelper.Group(
                bounds,
                SectionBoxHelper.MmToDocUnits(markSoloMinSizeMm),
                SectionBoxHelper.MmToDocUnits(markMergeGapMm));
            if (groups.Count == 0)
                throw new AgentCommandException(ErrorCodes.CommandFailed, "No selected items had usable bounding boxes for live markers.");
            var visuals = groups.Select(group =>
            {
                var box = new BoundingBox3D(
                    new Point3D(group.Bounds.MinX, group.Bounds.MinY, group.Bounds.MinZ),
                    new Point3D(group.Bounds.MaxX, group.Bounds.MaxY, group.Bounds.MaxZ));
                var center = new Point3D(
                    (group.Bounds.MinX + group.Bounds.MaxX) / 2,
                    (group.Bounds.MinY + group.Bounds.MaxY) / 2,
                    (group.Bounds.MinZ + group.Bounds.MaxZ) / 2);
                return new global::NavisHelper.ClashMarkerVisual(center, box);
            }).ToList();

            response.MarkerCount = visuals.Count;
            response.SoloMarkerCount = groups.Count(group => group.IsSolo);
            response.MergedMarkerCount = groups.Count(group => !group.IsSolo);
            if (apply)
            {
                global::NavisHelper.ClashMarkerTool.ShowMany(visuals, style, markerRadiusPixels);
                if (!string.IsNullOrWhiteSpace(global::NavisHelper.ClashMarkerTool.LastError))
                    throw new AgentCommandException(ErrorCodes.CommandFailed, "Failed to activate live markers: " + global::NavisHelper.ClashMarkerTool.LastError);
                response.Active = global::NavisHelper.ClashMarkerTool.IsActive;
            }

            response.Warnings.Add("Live overlay markers are runtime-only and are not stored in saved viewpoints or Navisworks files. Use markup_selection for persistent deliverables.");
            return response;
        }

        public SectionBoxViewpointResponse SectionBoxViewpoint(Document document, SectionBoxViewpointRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            var cameraError = ViewpointCameraRules.Describe(request.Camera);
            if (cameraError != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, cameraError);
            if (document.ActiveView == null || document.CurrentViewpoint == null)
                throw new AgentCommandException(ErrorCodes.NoActiveView, "There is no active view.");
            if (document.SavedViewpoints == null || document.SavedViewpoints.RootItem == null)
                throw new AgentCommandException(ErrorCodes.SavedViewpointNotFound, "The active document has no saved viewpoints collection.");

            var source = NormalizeMarkupSelectionSource(request.Source);
            var name = NormalizeMarkupViewpointName(request.Name);
            if (string.IsNullOrWhiteSpace(name))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "Viewpoint name is required.");

            var selectedItems = document.CurrentSelection.SelectedItems;
            if (selectedItems == null || selectedItems.Count == 0)
                throw new AgentCommandException(ErrorCodes.NoSelection, "There is no active selection to section.");

            var apply = request.Apply == true;
            var overwrite = request.Overwrite == true;
            var folderPath = NormalizeFolderPath(request.FolderPath);
            var boxOffsetMm = NormalizeNonNegativeMarkupDistanceMm(request.BoxOffsetMm, 1000, "boxOffsetMm");
            var hasMarkup = request.ArrowCallout.GetValueOrDefault(false) || !string.IsNullOrWhiteSpace(request.MarkStyle);
            var style = hasMarkup
                ? SelectionMarkupViewpointService.CreateStyle(
                    request.EllipseColor,
                    request.Thickness,
                    request.PaddingFactor,
                    request.MinRadiusPixels,
                    request.MinMarkSizeMm,
                    request.MarkSoloMinSizeMm,
                    request.MarkMergeGapMm,
                    request.ArrowCallout.GetValueOrDefault(false) && string.IsNullOrWhiteSpace(request.MarkStyle)
                        ? MarkupRedlineJsonBuilder.ArrowStyle
                        : request.MarkStyle,
                    request.ArrowCallout,
                    request.ArrowLengthMm,
                    request.TargetCrosshair,
                    request.HatchAngleDeg,
                    request.HatchSpacingPx,
                    request.HatchSpacingMm,
                    request.HatchThickness,
                    request.HatchLinesPerZone,
                    request.MinHatchLinesPerZone)
                : null;
            var clusterPlan = SelectionViewpointClusterService.Build(selectedItems.Cast<ModelItem>().ToList(), request);
            if (clusterPlan.Clusters.Count == 0 || clusterPlan.Clusters.Any(cluster => cluster.Bounds == null))
                throw new AgentCommandException(ErrorCodes.NoSelection, "Unable to determine the bounding box of the active selection.");

            // An open face (-1) reaches the model extent; read it only when a face asks for it. Each model's
            // root box is read on its own and the roots themselves are never disposed.
            double[] modelMin = null, modelMax = null;
            var faces = request.BoxFaceOffsetsMm;
            if (faces != null && new[] { faces.Top, faces.Bottom, faces.North, faces.South, faces.East, faces.West }
                .Any(value => value == SectionBoxFaceOffsetPlanner.Open))
            {
                foreach (var model in document.Models)
                {
                    try
                    {
                        if (model.RootItem == null)
                            continue;
                        using (var extent = model.RootItem.BoundingBox())
                        {
                            if (extent == null || extent.IsEmpty)
                                continue;
                            var low = new[] { extent.Min.X, extent.Min.Y, extent.Min.Z };
                            var high = new[] { extent.Max.X, extent.Max.Y, extent.Max.Z };
                            modelMin = modelMin == null ? low : modelMin.Zip(low, (a, b) => Math.Min(a, b)).ToArray();
                            modelMax = modelMax == null ? high : modelMax.Zip(high, (a, b) => Math.Max(a, b)).ToArray();
                        }
                    }
                    catch (Exception ex)
                    {
                        // An unreadable model adds nothing; open faces fall back to each cluster's own extent.
                        Logger.Warn("Could not read a model extent for an open section-box face: " + ex.Message, "SectionBoxViewpoint");
                    }
                }
            }
            var unitsPerMm = SectionBoxHelper.MmToDocUnits(1.0);
            BoundingBox3D PlanClipBox(BoundingBox3D bounds)
            {
                var clusterMin = new[] { bounds.Min.X, bounds.Min.Y, bounds.Min.Z };
                var clusterMax = new[] { bounds.Max.X, bounds.Max.Y, bounds.Max.Z };
                if (!SectionBoxFaceOffsetPlanner.TryPlan(clusterMin, clusterMax, request.BoxFaceOffsetsMm,
                    boxOffsetMm, unitsPerMm, modelMin ?? clusterMin, modelMax ?? clusterMax,
                    out var min, out var max, out var error))
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, error);
                return new BoundingBox3D(new Point3D(min[0], min[1], min[2]), new Point3D(max[0], max[1], max[2]));
            }
            var firstClipBox = PlanClipBox(clusterPlan.Clusters[0].Bounds);
            if (style != null)
            {
                foreach (var cluster in clusterPlan.Clusters)
                    SelectionMarkupViewpointService.ValidateGroupingSafety(cluster.Items, style);
            }

            var viewpointNames = clusterPlan.Clusters
                .Select((cluster, index) => BuildClusterViewpointName(name, index + 1, clusterPlan.Clusters.Count))
                .ToList();

            GroupItem targetFolder;
            bool folderExists;
            int createdFolderCount;
            ValidateMarkupFolder(document.SavedViewpoints.RootItem, folderPath);
            if (!TryResolveSavedViewpointFolder(document.SavedViewpoints, folderPath, false, out targetFolder, out folderExists, out createdFolderCount))
                targetFolder = document.SavedViewpoints.RootItem;

            var nameConflict = folderExists && viewpointNames.Any(viewpointName => SavedItemExists(targetFolder, viewpointName));
            if (overwrite && folderExists)
                ValidateOverwriteTargets(targetFolder, viewpointNames);
            if (apply && nameConflict && !overwrite)
                throw new AgentCommandException(ErrorCodes.ViewpointNameConflict, "Viewpoint with the same name already exists in the target folder.");

            var response = new SectionBoxViewpointResponse
            {
                Apply = apply,
                Name = name,
                FolderPath = folderPath,
                Path = string.IsNullOrWhiteSpace(folderPath) ? name : folderPath + "/" + name,
                Source = source,
                BoxOffsetMm = boxOffsetMm,
                SelectedItemCount = selectedItems.Count,
                NameConflict = nameConflict,
                Overwrite = overwrite,
                FolderExists = folderExists,
                ClusterBy = clusterPlan.ClusterBy,
                ClusterCount = clusterPlan.Clusters.Count,
                DroppedClusterCount = clusterPlan.DroppedClusterCount,
                UncoveredItemCount = clusterPlan.UncoveredItemCount,
                MarkStyle = style == null ? null : style.MarkStyle,
                ArrowCallout = style != null && style.ArrowCallout,
            };
            AddSelectionClusterInfo(response.Clusters, clusterPlan.Clusters, viewpointNames, folderPath);
            foreach (var warning in clusterPlan.Warnings)
                response.Warnings.Add(warning);

            if (!apply)
            {
                response.Warnings.Add("Dry-run did not change the active view or section box. Pass apply=true to create section-box viewpoints without hiding or isolating items.");
                if (nameConflict && !overwrite)
                    response.Warnings.Add("A viewpoint with the same name already exists in the target folder; apply=true will fail.");
                else if (nameConflict)
                    response.Warnings.Add("An existing viewpoint with the same name will be updated in place because overwrite=true.");
                return response;
            }

            if (!TryResolveSavedViewpointFolder(document.SavedViewpoints, folderPath, true, out targetFolder, out folderExists, out createdFolderCount))
                throw new AgentCommandException(ErrorCodes.CommandFailed, "Unable to resolve the target viewpoint folder.");

            var boxOffsetUnits = SectionBoxHelper.MmToDocUnits(boxOffsetMm);
            for (var index = 0; index < clusterPlan.Clusters.Count; index++)
            {
                var box = ExpandBoundingBox(clusterPlan.Clusters[index].Bounds, boxOffsetUnits);
                var clipBox = request.BoxFaceOffsetsMm == null ? box
                    : index == 0 ? firstClipBox : PlanClipBox(clusterPlan.Clusters[index].Bounds);
                ViewpointCameraHelper.ApplyPresetViewToBox(document, box, request.Camera);
                SectionBoxHelper.SetSectionBox(clipBox);
                if (style == null)
                {
                    RedlineJsonSanitizer.SetSupportedRedlines(document.ActiveView, "{\"Type\":\"RedlineCollection\",\"Version\":1,\"Values\":[]}", response.Warnings);
                }
                else
                {
                    var geometry = SelectionMarkupViewpointService.BuildGeometry(clusterPlan.Clusters[index].Items, document.CurrentViewpoint.CreateCopy(), document.ActiveView, style);
                    if (geometry.MarkCount == 0)
                    {
                        RedlineJsonSanitizer.SetSupportedRedlines(document.ActiveView, "{\"Type\":\"RedlineCollection\",\"Version\":1,\"Values\":[]}", response.Warnings);
                        response.Warnings.Add("Section-box cluster " + (index + 1).ToString() + " was saved without markup because no selected item could be projected into the final camera.");
                    }
                    else
                    {
                        RedlineJsonSanitizer.SetSupportedRedlines(document.ActiveView, geometry.RedlinesJson, response.Warnings);
                        response.MarkCount = response.MarkCount.GetValueOrDefault() + geometry.MarkCount;
                        response.SoloMarkCount = response.SoloMarkCount.GetValueOrDefault() + geometry.SoloMarkCount;
                        response.MergedMarkCount = response.MergedMarkCount.GetValueOrDefault() + geometry.MergedMarkCount;
                        response.EllipseCount = response.EllipseCount.GetValueOrDefault() + geometry.EllipseCount;
                        response.ArrowCount = response.ArrowCount.GetValueOrDefault() + geometry.ArrowCount;
                        if ((style.ArrowCallout || string.Equals(style.MarkStyle, MarkupRedlineJsonBuilder.ArrowStyle, StringComparison.Ordinal)) && geometry.ArrowCount < geometry.MarkCount)
                            AddUniqueWarning(response.Warnings, "Some arrow callouts were omitted because the final section-box camera had insufficient visible frame space.");
                        response.SkippedItemCount = response.SkippedItemCount.GetValueOrDefault() + geometry.SkippedItemCount;
                    }
                }
                document.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All);
                var saved = SaveCurrentViewpointUsingCreateViewpointPath(document, folderPath, viewpointNames[index], overwrite);
                if (clusterPlan.Clusters.Count == 1)
                {
                    response.ItemId = saved.ItemId;
                    response.Path = response.Clusters[0].ViewpointPath = saved.Path;
                    response.Name = response.Clusters[0].ViewpointName = saved.Name;
                    response.FolderPath = saved.ParentPath;
                }
            }

            response.CreatedFolderCount = createdFolderCount;
            response.Created = true;
            response.Warnings.Add("Viewpoint was saved through the create_viewpoint-compatible path. Verify persisted clipping by activating it in a clean session.");
            return response;
        }

        internal static SavedViewpointItemInfo SaveCurrentViewpointUsingCreateViewpointPath(
            Document document, string folderPath, string name, bool overwrite, SavedViewpoint target = null)
        {
            try
            {
                if (target != null)
                    return UpdateMarkupViewpoint(document, target);
                ValidateMarkupFolder(document.SavedViewpoints.RootItem, folderPath);
                GroupItem targetFolder;
                bool folderExists;
                int ignoredCreatedFolderCount;
                if (!TryResolveSavedViewpointFolder(document.SavedViewpoints, folderPath, false, out targetFolder, out folderExists, out ignoredCreatedFolderCount) || !folderExists)
                    throw new AgentCommandException(ErrorCodes.CommandFailed, "The target viewpoint folder could not be resolved before saving.");

                ValidateOverwriteTargets(targetFolder, new[] { name });
                var existing = targetFolder.Children
                    .OfType<SavedViewpoint>()
                    .Where(item => string.Equals(item.DisplayName, name, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (existing.Count > 0 && !overwrite)
                    throw new AgentCommandException(ErrorCodes.ViewpointNameConflict, "Viewpoint with the same name already exists in the target folder.");

                var updateExisting = overwrite && existing.Count == 1;
                SavedViewpoint savedViewpoint = null;
                if (!updateExisting)
                {
                    // AddCopy is the proven create_viewpoint path. Do not call
                    // ReplaceFromCurrentView, CurrentSavedViewpoint, or Move here.
                    document.SavedViewpoints.AddCopy(targetFolder, new SavedViewpoint(document.CurrentViewpoint.CreateCopy())
                    {
                        DisplayName = name,
                    });
                }

                GroupItem liveTargetFolder;
                bool liveFolderExists;
                int ignoredLiveCreatedFolderCount;
                if (!TryResolveSavedViewpointFolder(document.SavedViewpoints, folderPath, false, out liveTargetFolder, out liveFolderExists, out ignoredLiveCreatedFolderCount) || !liveFolderExists)
                    throw new AgentCommandException(ErrorCodes.CommandFailed, "The target viewpoint folder could not be re-resolved after creation.");

                savedViewpoint = liveTargetFolder.Children.OfType<SavedViewpoint>()
                    .SingleOrDefault(item => string.Equals(item.DisplayName, name, StringComparison.OrdinalIgnoreCase));
                if (savedViewpoint == null)
                    throw new AgentCommandException(ErrorCodes.CommandFailed, "The saved viewpoint could not be resolved after creation.");

                return UpdateMarkupViewpoint(document, savedViewpoint);
            }
            catch (Exception ex)
            {
                Logger.Error("MTR saved viewpoint creation failed: " + ex, "MtrViewpoint");
                throw;
            }
        }

        private static SavedViewpointItemInfo UpdateMarkupViewpoint(Document document, SavedViewpoint savedViewpoint)
        {
            // Update the existing record natively, retaining identity and stored overrides.
            // Redlines belong to the active View rather than Viewpoint.
            // The native update does not move the item. Read its ancestry while the SDK wrappers are valid.
            var indices = new Stack<string>();
            for (SavedItem current = savedViewpoint; current.Parent != null; current = current.Parent)
            {
                var index = current.Parent.Children.IndexOf(current);
                if (index < 0)
                    throw new AgentCommandException(ErrorCodes.SavedViewpointNotFound, "Saved viewpoint no longer belongs to this folder.");
                indices.Push(index.ToString("D4"));
            }
            var identity = new SavedViewpointItemInfo
            {
                ItemId = "sv:" + string.Join(".", indices.ToArray()),
                StableItemId = MarkupViewpointRules.StableId(savedViewpoint.Guid),
                Name = savedViewpoint.DisplayName,
                Path = BuildSavedItemPath(savedViewpoint),
                ParentPath = BuildSavedItemPath(savedViewpoint.Parent),
            };
            var status = LcOpSavedViewsElement.TryUpdateViewCopy(document.State, savedViewpoint);
            if (status != LcOpSavedItemsElementStatus.eSTATUS_OK)
                throw new AgentCommandException(ErrorCodes.CommandFailed, "Navisworks could not persist the active view state: " + status + ".");
            return identity;
        }

        private static void ValidateMarkupFolder(GroupItem folder, string folderPath)
        {
            foreach (var segment in SplitFolderPath(folderPath))
            {
                var children = folder.Children.Cast<SavedItem>().ToList();
                var index = ViewpointUpdateRules.FindUniqueExactIndex(children.Select(item => item.DisplayName).ToList(), segment, out var error);
                if (error == ErrorCodes.SavedViewpointNotFound)
                    return;
                if (error != null)
                    throw new AgentCommandException(error, "folderPath must identify unique folders.");
                folder = children[index] as FolderItem
                    ?? throw new AgentCommandException(ErrorCodes.SchemaViolation, "folderPath must contain only folders.");
            }
        }

        private static void ValidateOverwriteTargets(GroupItem targetFolder, IEnumerable<string> viewpointNames)
        {
            if (targetFolder == null)
                return;
            foreach (var name in viewpointNames ?? Enumerable.Empty<string>())
            {
                var matches = targetFolder.Children
                    .Cast<SavedItem>()
                    .Where(item => string.Equals(item.DisplayName, name, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count > 1)
                    throw new AgentCommandException(ErrorCodes.SavedItemAmbiguous, "Duplicate labels require an explicit markup_selection itemId.");
                if (matches.Count == 1 && !(matches[0] is SavedViewpoint))
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "The overwrite target must be a saved viewpoint.");
            }
        }

        private static void AddSelectionClusterInfo(
            IList<SelectionViewpointClusterInfo> target,
            IList<SelectionViewpointCluster> clusters,
            IList<string> viewpointNames,
            string folderPath)
        {
            if (target == null || clusters == null || viewpointNames == null)
                return;

            const int previewLimit = 5;
            for (var index = 0; index < clusters.Count && index < viewpointNames.Count; index++)
            {
                var names = clusters[index].Items
                    .Select(item => string.IsNullOrWhiteSpace(item.DisplayName) ? item.ClassDisplayName : item.DisplayName)
                    .Where(itemName => !string.IsNullOrWhiteSpace(itemName))
                    .Take(previewLimit + 1)
                    .ToList();
                var truncated = names.Count > previewLimit;
                if (truncated)
                    names.RemoveAt(names.Count - 1);

                target.Add(new SelectionViewpointClusterInfo
                {
                    Index = index + 1,
                    ItemCount = clusters[index].Items.Count,
                    ViewpointName = viewpointNames[index],
                    ViewpointPath = string.IsNullOrWhiteSpace(folderPath) ? viewpointNames[index] : folderPath + "/" + viewpointNames[index],
                    PreviewItemNames = names,
                    PreviewItemNamesTruncated = truncated,
                });
            }
        }

        private static string BuildClusterViewpointName(string name, int clusterIndex, int clusterCount)
        {
            return clusterCount <= 1
                ? name
                : name + " (" + clusterIndex.ToString() + ")";
        }

        private static double? NormalizeClusterMaxDistanceMm(double? value)
        {
            if (!value.HasValue)
                return null;
            if (double.IsNaN(value.Value) || double.IsInfinity(value.Value) || value.Value < 0)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "clusterMaxDistanceMm must be a finite value greater than or equal to 0.");
            return value.Value;
        }

        private static double NormalizeNonNegativeMarkupDistanceMm(double? value, double fallback, string parameterName)
        {
            var resolved = value.GetValueOrDefault(fallback);
            if (double.IsNaN(resolved) || double.IsInfinity(resolved) || resolved < 0)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, parameterName + " must be a finite value greater than or equal to 0.");
            return resolved;
        }

        private static double NormalizeMarkupFitMarginFactor(double? value)
        {
            var resolved = value.GetValueOrDefault(0.10);
            if (double.IsNaN(resolved) || double.IsInfinity(resolved) || resolved < 0 || resolved > 5)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "fitMarginFactor must be a finite value from 0 to 5.");
            return resolved;
        }

        private static BoundingBox3D ExpandBoundingBox(BoundingBox3D bounds, double offset)
        {
            if (bounds == null)
                throw new ArgumentNullException(nameof(bounds));

            return new BoundingBox3D(
                new Point3D(bounds.Min.X - offset, bounds.Min.Y - offset, bounds.Min.Z - offset),
                new Point3D(bounds.Max.X + offset, bounds.Max.Y + offset, bounds.Max.Z + offset));
        }

        private static void ApplyMarkupSelectionCamera(Document document, BoundingBox3D selectionBounds, bool autoTopView, bool fitToSelection, double fitMarginFactor)
        {
            var fitBounds = ExpandBoundingBoxByFactor(selectionBounds, fitMarginFactor);
            if (autoTopView)
            {
                // Persist a canonical square camera. A redline's camera-space
                // coordinates then remain tied to this viewpoint rather than to
                // the MCP host window aspect ratio.
                var viewpoint = document.CurrentViewpoint.CreateCopy();
                viewpoint.Rotation = new Rotation3D(0, 0, 0, -1);
                viewpoint.Projection = ViewpointProjection.Orthographic;
                viewpoint.AspectRatio = 1.0;
                if (fitToSelection)
                    viewpoint.ZoomBox(fitBounds);
                document.CurrentViewpoint.CopyFrom(viewpoint);
            }
            else if (fitToSelection)
            {
                var viewpoint = document.CurrentViewpoint.CreateCopy();
                viewpoint.ZoomBox(fitBounds);
                document.CurrentViewpoint.CopyFrom(viewpoint);
            }

            // Geometry is computed from CurrentViewpoint, so no redraw is required
            // as a synchronization barrier before redline projection.
        }

        private static BoundingBox3D ExpandBoundingBoxByFactor(BoundingBox3D bounds, double factor)
        {
            if (bounds == null)
                throw new ArgumentNullException(nameof(bounds));
            if (factor <= 0)
                return bounds;

            var x = (bounds.Max.X - bounds.Min.X) * factor / 2.0;
            var y = (bounds.Max.Y - bounds.Min.Y) * factor / 2.0;
            var z = (bounds.Max.Z - bounds.Min.Z) * factor / 2.0;
            return new BoundingBox3D(
                new Point3D(bounds.Min.X - x, bounds.Min.Y - y, bounds.Min.Z - z),
                new Point3D(bounds.Max.X + x, bounds.Max.Y + y, bounds.Max.Z + z));
        }

        private static List<MarkupWorldBox> ValidateMarkupWorldBoxes(MarkupSelectionRequest request)
        {
            var worldBoxes = request.WorldBoxes ?? new List<MarkupWorldBox>();
            for (var index = 0; index < worldBoxes.Count; index++)
            {
                try
                {
                    SpatialSearchOptionsHelper.ValidateBounds(
                        worldBoxes[index] == null ? null : worldBoxes[index].Min,
                        worldBoxes[index] == null ? null : worldBoxes[index].Max);
                }
                catch (ArgumentException ex)
                {
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "worldBoxes[" + index.ToString() + "]: " + ex.Message);
                }
            }

            if (worldBoxes.Count > 0)
            {
                // A world box is one mark by definition, so clustering cannot split
                // or merge them; anything but none would change that contract.
                var clusterBy = SelectionViewpointClusterService.ValidateOptions(request);
                if (!string.Equals(clusterBy, SelectionClusterModes.None, StringComparison.Ordinal))
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "worldBoxes are supported only with clusterBy=none.");
            }

            return worldBoxes;
        }

        private static BoundingBox3D MergeBounds(BoundingBox3D left, BoundingBox3D right)
        {
            if (left == null)
                return right;
            if (right == null)
                return left;
            return new BoundingBox3D(
                new Point3D(Math.Min(left.Min.X, right.Min.X), Math.Min(left.Min.Y, right.Min.Y), Math.Min(left.Min.Z, right.Min.Z)),
                new Point3D(Math.Max(left.Max.X, right.Max.X), Math.Max(left.Max.Y, right.Max.Y), Math.Max(left.Max.Z, right.Max.Z)));
        }

        private static string NormalizeMarkupSelectionSource(string source)
        {
            var normalized = string.IsNullOrWhiteSpace(source) ? MarkupSelectionCurrentSelectionSource : source.Trim();
            if (!string.Equals(normalized, MarkupSelectionCurrentSelectionSource, StringComparison.OrdinalIgnoreCase))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "markup_selection currently supports source=current_selection only.");
            return MarkupSelectionCurrentSelectionSource;
        }

        private static string NormalizeLiveMarkerStyle(string style)
        {
            try
            {
                return MarkupRedlineJsonBuilder.NormalizeStyle(string.IsNullOrWhiteSpace(style) ? MarkupRedlineJsonBuilder.TargetStyle : style);
            }
            catch (ArgumentException ex)
            {
                throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message);
            }
        }

        private static string NormalizeMarkupViewpointName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return string.Empty;

            return MarkupViewpointRules.NormalizeName(name);
        }
    }
}
