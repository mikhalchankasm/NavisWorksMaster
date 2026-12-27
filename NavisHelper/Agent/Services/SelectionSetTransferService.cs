using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.DocumentParts;
using NavisHelper.Agent.Contracts;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    internal sealed class SelectionSetTransferService
    {
        public SelectionSetsSnapshotExportResponse ExportSnapshot(Document document, SelectionSetsSnapshotExportRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            request = request ?? new SelectionSetsSnapshotExportRequest();
            if (document.SelectionSets == null || document.SelectionSets.RootItem == null)
                throw new AgentCommandException(ErrorCodes.SelectionSetNotFound, "The source document has no selection sets.");

            var includeSearchSets = request.IncludeSearchSets.GetValueOrDefault(true);
            var includeSelectionSets = request.IncludeSelectionSets.GetValueOrDefault(true);
            var includeComments = request.IncludeComments.GetValueOrDefault(true);
            var detectIdConditions = request.DetectIdConditions.GetValueOrDefault(true);
            var maxExplicit = Math.Max(1, Math.Min(
                SelectionSetTransferConstants.HardMaxExplicitItemsPerSet,
                request.MaxExplicitItemsPerSet.GetValueOrDefault(SelectionSetTransferConstants.DefaultMaxExplicitItemsPerSet)));

            var folderFilter = SavedViewpointTransferHelper.NormalizeRelativePath(request.FolderPath);
            GroupItem startGroup = document.SelectionSets.RootItem;
            if (!string.IsNullOrEmpty(folderFilter))
            {
                startGroup = FindGroupByPath(document.SelectionSets.RootItem, folderFilter);
                if (startGroup == null)
                    throw new AgentCommandException(ErrorCodes.SelectionSetNotFound, "Source selection sets folder was not found: " + folderFilter);
            }

            var hasFilter = (request.SetNames != null && request.SetNames.Count > 0) ||
                !string.IsNullOrWhiteSpace(request.NamePrefix) ||
                !includeSearchSets || !includeSelectionSets;

            var response = new SelectionSetsSnapshotExportResponse
            {
                SourceDocument = document.FileName ?? string.Empty,
                Package = new SelectionSetTransferPackage
                {
                    CreatedAtUtc = DateTime.UtcNow,
                    SourceDocument = document.FileName ?? string.Empty,
                    SourceUnits = SavedViewpointTransferService.FormatDocumentUnits(document.Units),
                },
            };

            var pathCache = new Dictionary<ModelItem, string>();
            var rootItems = new HashSet<ModelItem>(
                document.Models.Cast<Model>().Where(m => m != null && m.RootItem != null).Select(m => m.RootItem));
            var processedCount = 0;

            CollectExportNodes(
                document, startGroup, folderFilter, string.Empty, hasFilter,
                request.SetNames, request.NamePrefix,
                includeSearchSets, includeSelectionSets, includeComments, detectIdConditions,
                maxExplicit, pathCache, rootItems, response, ref processedCount);

            response.Package.FolderCount = response.FolderCount;
            response.Package.SearchSetCount = response.SearchSetCount;
            response.Package.SelectionSetCount = response.SelectionSetCount;
            return response;
        }

        public SelectionSetsSnapshotImportResponse ImportSnapshot(Document document, SelectionSetsSnapshotImportRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            request = request ?? new SelectionSetsSnapshotImportRequest();
            if (document.SelectionSets == null || document.SelectionSets.RootItem == null)
                throw new AgentCommandException(ErrorCodes.SelectionSetNotFound, "The target document has no selection sets collection.");

            var validationError = SelectionSetTransferHelper.ValidatePackage(request.Package);
            if (!string.IsNullOrEmpty(validationError))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, validationError);

            var conflictPolicy = SavedViewpointTransferHelper.NormalizeConflictPolicy(request.ConflictPolicy);
            if (conflictPolicy == null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "conflictPolicy must be skip, overwrite, or duplicate.");

            var remapIdMode = SelectionSetTransferHelper.NormalizeRemapIdMode(request.RemapIdMode);
            if (remapIdMode == null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "remapIdMode must be auto, warn, or off.");

            var apply = request.Apply == true;
            var includeComments = request.IncludeComments.GetValueOrDefault(true);
            var previewLimit = Math.Max(1, Math.Min(
                SelectionSetTransferConstants.MaxPreviewLimit,
                request.PreviewLimit.GetValueOrDefault(SelectionSetTransferConstants.DefaultPreviewLimit)));
            var targetFolderPath = SavedViewpointTransferHelper.NormalizeRelativePath(request.TargetFolderPath);

            var response = new SelectionSetsSnapshotImportResponse
            {
                Apply = apply,
                Applied = false,
                TargetDocument = document.FileName ?? string.Empty,
                TargetFolderPath = targetFolderPath,
                ConflictPolicy = conflictPolicy,
                RemapIdMode = remapIdMode,
            };

            var unitScale = SavedViewpointTransferService.ResolveUnitScale(request.Package.SourceUnits, document.Units, response.Warnings);
            var nodes = request.Package.Nodes ?? new List<SelectionSetTransferNode>();
            var needsItemIndex = nodes.Any(n => NeedsTargetItemIndex(n, remapIdMode));
            TransferItemIndex<ModelItem> itemIndex = needsItemIndex
                ? SavedViewpointTransferService.BuildTargetItemIndex(document, apply, response.Warnings)
                : null;

            if (apply && !string.IsNullOrEmpty(targetFolderPath))
            {
                ThrowIfCancelled("selection sets transfer import");
                ResolveOrCreateFolder(document.SelectionSets, targetFolderPath, true, out var createdCount);
                response.CreatedFolderCount += createdCount;
            }

            var deferredScopes = new List<DeferredScopeResolutionEntry<SelectionSet>>();
            var deferredSourcePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var createdSetsBySourcePath = new Dictionary<string, SelectionSet>(StringComparer.OrdinalIgnoreCase);
            var plannedTargetPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var runtimePropertyCache = new Dictionary<string, Tuple<NamedConstant, NamedConstant>>(StringComparer.OrdinalIgnoreCase);
            var packageSetPaths = new HashSet<string>(
                nodes.Where(n => n != null && !string.Equals(n.Type, "folder",
                    StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(n.RelativePath))
                     .Select(n => SavedViewpointTransferHelper.NormalizeRelativePath(n.RelativePath)),
                StringComparer.OrdinalIgnoreCase);
            var total = nodes.Count;
            var processedCount = 0;
            var completed = false;
            string stopReason = null;
            try
            {
                for (var i = 0; i < total; i++)
                {
                    if (TryGetStopReason(out var reason))
                    {
                        if (!apply || !TransferImportPartialHelper.HasSelectionSetMutations(response))
                            ThrowIfCancelled("selection sets transfer import");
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
                        var exists = FindGroupByPath(document.SelectionSets.RootItem, fullTargetPath) != null;
                        var action = exists ? "reuse_folder" : "create_folder";
                        if (apply && !exists)
                        {
                            var createdFolder = ResolveOrCreateFolder(document.SelectionSets, fullTargetPath, true, out var createdCount);
                            response.CreatedFolderCount += createdCount;
                            if (includeComments && createdFolder != null && node.Comments != null && node.Comments.Count > 0)
                                response.CommentsAppliedCount += ApplyComments(document, createdFolder, node.Comments);
                        }
                        AddPreview(response, node, fullTargetPath, action, 0, 0, 0, 0, 0, null, previewLimit);
                        processedCount = i + 1;
                        continue;
                    }

                    if (string.Equals(node.Type, "search_set", StringComparison.OrdinalIgnoreCase))
                    {
                        response.PlannedSearchSetCount++;
                        ImportSearchSet(
                            document, node, targetFolderPath, fullTargetPath, conflictPolicy, remapIdMode,
                            apply, includeComments, unitScale, itemIndex, runtimePropertyCache, previewLimit,
                            packageSetPaths, plannedTargetPaths, createdSetsBySourcePath, deferredSourcePaths, deferredScopes, response);
                    }
                    else if (string.Equals(node.Type, "selection_set", StringComparison.OrdinalIgnoreCase))
                    {
                        response.PlannedSelectionSetCount++;
                        ImportStaticSelectionSet(
                            document, node, targetFolderPath, fullTargetPath, conflictPolicy,
                            apply, includeComments, itemIndex, previewLimit, plannedTargetPaths, createdSetsBySourcePath, response);
                    }
                    processedCount = i + 1;
                }
                completed = stopReason == null;
            }
            catch (AgentCommandException ex) when (apply && TransferImportPartialHelper.ClassifyErrorCode(ex.ErrorCode) != null)
            {
                if (!TransferImportPartialHelper.HasSelectionSetMutations(response)) throw;
                stopReason = TransferImportPartialHelper.ClassifyErrorCode(ex.ErrorCode);
            }
            finally
            {
                if (apply && deferredScopes.Count > 0) ResolveDeferredSelectionSetScopes(document, targetFolderPath, packageSetPaths, createdSetsBySourcePath,
                    deferredScopes, response, stoppedEarly: !completed);
            }

            response.Applied = apply;
            response.Changed = apply
                ? (bool?)(response.CreatedFolderCount > 0 || response.CreatedSearchSetCount > 0 || response.CreatedSelectionSetCount > 0 ||
                    response.OverwrittenSetCount > 0)
                : null;
            response.Message = apply
                ? string.Format(
                    CultureInfo.InvariantCulture,
                    "Transferred {0} Search Set(s), {1} Selection Set(s), {2} overwritten, {3} skipped, {4} folder(s). " +
                    "{5} ID condition(s) auto-remapped, {6} item(s) need manual remap.",
                    response.CreatedSearchSetCount,
                    response.CreatedSelectionSetCount,
                    response.OverwrittenSetCount,
                    response.SkippedSetCount,
                    response.CreatedFolderCount,
                    response.IdConditionsRemappedCount,
                    response.TotalNeedsRemapCount)
                : string.Format(
                    CultureInfo.InvariantCulture,
                    "Dry-run only (apply=false): planned {0} Search Set(s), {1} Selection Set(s), {2} folder(s). " +
                    "{3} ID condition(s) would remap, {4} item(s) need manual remap.",
                    response.PlannedSearchSetCount,
                    response.PlannedSelectionSetCount,
                    response.PlannedFolderCount,
                    response.IdConditionsRemappedCount,
                    response.TotalNeedsRemapCount);
            if (stopReason != null)
                TransferImportPartialHelper.ApplyPartialOutcome(response, stopReason, processedCount, total);
            return response;
        }

        private bool CollectExportNodes(
            Document document,
            GroupItem group,
            string sourceFolderFilter,
            string parentRelPath,
            bool hasFilter,
            ICollection<string> setNames,
            string namePrefix,
            bool includeSearchSets,
            bool includeSelectionSets,
            bool includeComments,
            bool detectIdConditions,
            int maxExplicit,
            Dictionary<ModelItem, string> pathCache,
            HashSet<ModelItem> rootItems,
            SelectionSetsSnapshotExportResponse response,
            ref int processedCount)
        {
            var matchedAny = false;
            foreach (SavedItem child in group.Children)
            {
                ThrowIfCancelled("selection sets snapshot export");
                if (child is GroupItem folder)
                {
                    var name = folder.DisplayName ?? string.Empty;
                    var relPath = SavedViewpointTransferHelper.CombinePath(parentRelPath, name);
                    var folderNode = new SelectionSetTransferNode
                    {
                        Type = "folder",
                        Name = name,
                        RelativeFolderPath = parentRelPath,
                        RelativePath = relPath,
                    };
                    if (includeComments)
                        SavedViewpointTransferService.ReadComments(folder, folderNode.Comments);

                    var insertIndex = response.Package.Nodes.Count;
                    if (!hasFilter)
                    {
                        response.Package.Nodes.Add(folderNode);
                        response.FolderCount++;
                    }

                    var childMatched = CollectExportNodes(
                        document, folder, sourceFolderFilter, relPath, hasFilter, setNames, namePrefix,
                        includeSearchSets, includeSelectionSets, includeComments, detectIdConditions,
                        maxExplicit, pathCache, rootItems, response, ref processedCount);

                    if (hasFilter && childMatched)
                    {
                        response.Package.Nodes.Insert(insertIndex, folderNode);
                        response.FolderCount++;
                        matchedAny = true;
                    }
                    else if (!hasFilter)
                    {
                        matchedAny = true;
                    }
                }
                else if (child is SelectionSet set)
                {
                    var isSearch = set.HasSearch;
                    if (isSearch && !includeSearchSets)
                        continue;
                    if (!isSearch && !includeSelectionSets)
                        continue;

                    var name = set.DisplayName ?? string.Empty;
                    var relPath = SavedViewpointTransferHelper.CombinePath(parentRelPath, name);
                    if (!SavedViewpointTransferHelper.MatchesViewpointFilter(name, relPath, setNames, namePrefix))
                        continue;

                    processedCount++;
                    HostRequestDeadline.Current?.ReportProgress(processedCount, 0);

                    var node = isSearch
                        ? BuildExportSearchSetNode(document, set, sourceFolderFilter, name, parentRelPath, relPath, detectIdConditions, pathCache, rootItems,
                            response)
                        : BuildExportSelectionSetNode(set, name, parentRelPath, relPath, maxExplicit, pathCache, response);

                    if (includeComments)
                        SavedViewpointTransferService.ReadComments(set, node.Comments);

                    response.Package.Nodes.Add(node);
                    if (isSearch) response.SearchSetCount++;
                    else response.SelectionSetCount++;
                    matchedAny = true;
                }
            }

            return matchedAny;
        }

        private static SelectionSetTransferNode BuildExportSearchSetNode(
            Document document,
            SelectionSet set,
            string sourceFolderFilter,
            string name,
            string parentRelPath,
            string relPath,
            bool detectIdConditions,
            Dictionary<ModelItem, string> pathCache,
            HashSet<ModelItem> rootItems,
            SelectionSetsSnapshotExportResponse response)
        {
            var search = set.Search;
            var def = new TransferSearchDefinition
            {
                Locations = search.Locations.ToString(),
                PruneBelowMatch = search.PruneBelowMatch,
            };

            ExtractSearchScope(document, search.Selection, sourceFolderFilter, relPath, pathCache, rootItems, def, response.Warnings);

            foreach (SearchCondition cond in search.SearchConditions)
            {
                if (cond == null)
                    continue;
                var catName = cond.CategoryCombinedName?.Name ?? string.Empty;
                var catDisp = cond.CategoryCombinedName?.DisplayName ?? string.Empty;
                var propName = cond.PropertyCombinedName?.Name ?? string.Empty;
                var propDisp = cond.PropertyCombinedName?.DisplayName ?? string.Empty;
                var comp = cond.Comparison.ToString();
                var isId = detectIdConditions && SelectionSetTransferHelper.IsIdLikeCondition(catName, catDisp, propName, propDisp, comp);

                var dto = new TransferSearchCondition
                {
                    CategoryName = catName,
                    CategoryDisplayName = catDisp,
                    PropertyName = propName,
                    PropertyDisplayName = propDisp,
                    Options = (int)cond.Options,
                    Comparison = comp,
                    Value = ReadVariantData(cond.Value),
                    IsIdCondition = isId,
                };

                if (isId)
                {
                    var anchor = TryCaptureIdConditionAnchor(document, cond, pathCache);
                    if (anchor != null)
                    {
                        dto.IdAnchor = anchor;
                        response.IdConditionAnchorCount++;
                    }
                }

                def.Conditions.Add(dto);
            }

            return new SelectionSetTransferNode
            {
                Type = "search_set",
                Name = name,
                RelativeFolderPath = parentRelPath,
                RelativePath = relPath,
                Search = def,
            };
        }

        private static SelectionSetTransferNode BuildExportSelectionSetNode(
            SelectionSet set,
            string name,
            string parentRelPath,
            string relPath,
            int maxExplicit,
            Dictionary<ModelItem, string> pathCache,
            SelectionSetsSnapshotExportResponse response)
        {
            var node = new SelectionSetTransferNode
            {
                Type = "selection_set",
                Name = name,
                RelativeFolderPath = parentRelPath,
                RelativePath = relPath,
            };

            if (set.HasExplicitModelItems && set.ExplicitModelItems != null)
            {
                foreach (ModelItem item in set.ExplicitModelItems)
                {
                    if (node.ExplicitItems.Count >= maxExplicit)
                    {
                        node.ExplicitItemsTruncated = true;
                        AddWarning(response.Warnings,
                            "Selection Set '" + relPath + "' exceeded maxExplicitItemsPerSet (" + maxExplicit + ") and was truncated.");
                        break;
                    }
                    node.ExplicitItems.Add(SavedViewpointTransferService.BuildModelItemRef(item, pathCache));
                }
            }

            return node;
        }

        private static void ExtractSearchScope(
            Document document,
            Selection selection,
            string sourceFolderFilter,
            string ownerRelPath,
            Dictionary<ModelItem, string> pathCache,
            HashSet<ModelItem> rootItems,
            TransferSearchDefinition def,
            List<string> warnings)
        {
            if (selection == null || selection.IsClear)
            {
                def.ScopeKind = SelectionSetTransferConstants.ScopeEmpty;
                return;
            }

            if (selection.HasSelectionSources && selection.SelectionSources.Count > 0)
            {
                var setPaths = new List<string>();
                var sawFolderOrSetSource = false;
                var hadUnresolvedSource = false;
                foreach (SelectionSource src in selection.SelectionSources)
                {
                    var resolved = document.SelectionSets.ResolveSelectionSource(src);
                    if (resolved is SelectionSet refSet)
                    {
                        sawFolderOrSetSource = true;
                        setPaths.Add(SelectionSetTransferHelper.RebaseScopePath(BuildSavedItemPath(refSet), sourceFolderFilter));
                    }
                    else if (resolved is GroupItem folderGroup)
                    {
                        sawFolderOrSetSource = true;
                        CollectChildSelectionSetPaths(folderGroup, sourceFolderFilter, setPaths);
                    }
                    else
                    {
                        hadUnresolvedSource = true;
                    }
                }
                if (setPaths.Count > 0)
                {
                    def.ScopeKind = SelectionSetTransferConstants.ScopeSelectionSets;
                    def.ScopeSetPaths.AddRange(setPaths.Distinct(StringComparer.OrdinalIgnoreCase));
                    if (hadUnresolvedSource)
                        AddWarning(warnings, "Search Set '" + ownerRelPath + "' had an unsupported SelectionSource alongside set/folder references.");
                    return;
                }
                if (sawFolderOrSetSource)
                {
                    def.ScopeKind = SelectionSetTransferConstants.ScopeEmpty;
                    AddWarning(warnings, "Search Set '" + ownerRelPath + "' referenced an empty Sets folder; preserved as an empty scope.");
                    return;
                }
            }

            if (selection.HasExplicitSelection && selection.ExplicitSelection.Count > 0)
            {
                var explicitList = selection.ExplicitSelection.Cast<ModelItem>().ToList();
                var isAllRoots = rootItems.Count > 0 && explicitList.Count == rootItems.Count && explicitList.All(rootItems.Contains);
                if (!isAllRoots)
                {
                    def.ScopeKind = SelectionSetTransferConstants.ScopeExplicit;
                    foreach (var item in explicitList)
                        def.ScopeItems.Add(SavedViewpointTransferService.BuildModelItemRef(item, pathCache));
                    return;
                }
                def.ScopeKind = SelectionSetTransferConstants.ScopeAll;
                return;
            }

            def.ScopeKind = selection.HasSelectionSources
                ? SelectionSetTransferConstants.ScopeAll
                : SelectionSetTransferConstants.ScopeEmpty;
        }

        private static void CollectChildSelectionSetPaths(GroupItem group, string sourceFolderFilter, List<string> targetPaths)
        {
            if (group == null)
                return;
            foreach (SavedItem child in group.Children)
            {
                if (child is SelectionSet childSet)
                    targetPaths.Add(SelectionSetTransferHelper.RebaseScopePath(BuildSavedItemPath(childSet), sourceFolderFilter));
                else if (child is GroupItem childGroup)
                    CollectChildSelectionSetPaths(childGroup, sourceFolderFilter, targetPaths);
            }
        }

        private static void ImportSearchSet(
            Document document,
            SelectionSetTransferNode node,
            string targetFolderPath,
            string fullTargetPath,
            string conflictPolicy,
            string remapIdMode,
            bool apply,
            bool includeComments,
            double unitScale,
            TransferItemIndex<ModelItem> itemIndex,
            Dictionary<string, Tuple<NamedConstant, NamedConstant>> runtimePropertyCache,
            int previewLimit,
            HashSet<string> packageSetPaths,
            HashSet<string> plannedTargetPaths,
            Dictionary<string, SelectionSet> createdSetsBySourcePath,
            HashSet<string> deferredSourcePaths,
            List<DeferredScopeResolutionEntry<SelectionSet>> deferredScopes,
            SelectionSetsSnapshotImportResponse response)
        {
            var parentFolderPath = SavedViewpointTransferHelper.CombinePath(targetFolderPath, node.RelativeFolderPath);
            var existingFolder = FindGroupByPath(document.SelectionSets.RootItem, parentFolderPath);
            var existingIndex = existingFolder != null ? FindChildSetIndex(existingFolder, node.Name) : -1;
            var hasConflict = existingIndex >= 0 || plannedTargetPaths.Contains(fullTargetPath);
            var normRel = SavedViewpointTransferHelper.NormalizeRelativePath(node.RelativePath);

            if (hasConflict && conflictPolicy == SavedViewpointTransferConstants.ConflictSkip)
            {
                response.SkippedSetCount++;
                if (!string.IsNullOrEmpty(normRel))
                    response.TransferredSetPaths[normRel] = fullTargetPath;
                AddPreview(response, node, fullTargetPath, "skip", node.Search?.Conditions?.Count ?? 0, 0, 0, 0, 0, "Skipped: set already exists.",
                    previewLimit);
                return;
            }

            var actualName = hasConflict && conflictPolicy == SavedViewpointTransferConstants.ConflictDuplicate
                ? ResolveUniqueChildSetName(existingFolder, parentFolderPath, node.Name, plannedTargetPaths)
                : node.Name;
            var actualTargetPath = SavedViewpointTransferHelper.CombinePath(parentFolderPath, actualName);

            if (node.Search == null)
            {
                response.FailedSetCount++;
                AddWarning(response.Warnings, "Search Set '" + actualTargetPath + "' is missing Search definition.");
                AddPreview(response, node, actualTargetPath, "failed", 0, 0, 0, 0, 0, "Missing Search definition.", previewLimit);
                return;
            }

            var search = new Search
            {
                PruneBelowMatch = node.Search.PruneBelowMatch,
                Locations = Enum.TryParse(node.Search.Locations, true, out SearchLocations locs) ? locs : SearchLocations.DescendantsAndSelf,
            };

            var remappedInSet = 0;
            var needsRemapInSet = 0;
            var condList = node.Search.Conditions ?? new List<TransferSearchCondition>();
            for (var cIdx = 0; cIdx < condList.Count; cIdx++)
            {
                var c = condList[cIdx];
                if (c == null)
                    continue;
                var built = BuildSearchCondition(document, c, unitScale, runtimePropertyCache, actualTargetPath, response.Warnings);
                if (c.IsIdCondition && remapIdMode != SelectionSetTransferConstants.RemapIdOff)
                {
                    built = EvaluateOrRemapIdCondition(
                        document, built, c, actualTargetPath, cIdx, remapIdMode, itemIndex,
                        response, ref remappedInSet, ref needsRemapInSet);
                }
                search.SearchConditions.Add(built);
            }

            var notEvaluatedBefore = response.ItemMatchStats.NotEvaluatedCount;
            var deferredSetPaths = ApplySearchScope(
                document, search, node.Search, targetFolderPath, actualTargetPath, conflictPolicy,
                packageSetPaths, deferredSourcePaths, createdSetsBySourcePath, itemIndex, response, ref needsRemapInSet);

            var action = hasConflict && conflictPolicy == SavedViewpointTransferConstants.ConflictOverwrite ? "overwrite" : "create";
            var scopeCount = string.Equals(node.Search.ScopeKind, SelectionSetTransferConstants.ScopeExplicit, StringComparison.OrdinalIgnoreCase)
                ? node.Search.ScopeItems?.Count ?? 0
                : 0;
            var scopeFound = search.Selection.HasExplicitSelection ? search.Selection.ExplicitSelection.Count : 0;
            if (action == "overwrite" && deferredSetPaths != null)
            {
                // A set later in this package can still resolve the scope; the deferred pass rolls back when it does not.
                scopeCount = deferredSetPaths.Count;
                scopeFound = deferredSetPaths.Select(SavedViewpointTransferHelper.NormalizeRelativePath).Any(path =>
                    packageSetPaths.Contains(path) ||
                    FindSelectionSetByPath(document.SelectionSets.RootItem, SavedViewpointTransferHelper.CombinePath(targetFolderPath, path)) != null ||
                    FindSelectionSetByPath(document.SelectionSets.RootItem, path) != null) ? 1 : 0;
            }
            if (action == "overwrite" && TransferOverwriteGuard.LostEverything(
                scopeCount, scopeFound, response.ItemMatchStats.NotEvaluatedCount - notEvaluatedBefore))
            {
                BlockOverwrite(response, node, normRel, actualTargetPath, "the search scope", scopeCount, condList.Count, 0, needsRemapInSet, previewLimit);
                return;
            }
            plannedTargetPaths.Add(actualTargetPath);
            if (!string.IsNullOrEmpty(normRel))
                response.TransferredSetPaths[normRel] = actualTargetPath;
            if (!apply)
            {
                // The deferred pass runs only on apply; report references it could never resolve now.
                Func<string, bool> existsInTarget = normPath =>
                    FindSelectionSetByPath(document.SelectionSets.RootItem, SavedViewpointTransferHelper.CombinePath(targetFolderPath, normPath)) != null ||
                    FindSelectionSetByPath(document.SelectionSets.RootItem, normPath) != null;
                foreach (var missing in TransferImportPartialHelper.FindUnresolvableScopeReferences(deferredSetPaths, packageSetPaths, existsInTarget))
                    AddWarning(response.Warnings, TransferImportPartialHelper.MissingScopeReferenceWarning(actualTargetPath, missing));
                AddPreview(response, node, actualTargetPath, action, condList.Count, 0, 0, remappedInSet, needsRemapInSet, null, previewLimit);
                return;
            }

            var targetFolder = ResolveOrCreateFolder(document.SelectionSets, parentFolderPath, true, out var createdFolders);
            response.CreatedFolderCount += createdFolders;
            var hasDeferredScope = deferredSetPaths != null && deferredSetPaths.Count > 0;
            var newSet = new SelectionSet(search) { DisplayName = actualName };
            var inserted = InsertOrReplaceSelectionSet(document.SelectionSets, targetFolder, newSet, conflictPolicy, out var overwritten, out var previousCopy,
                hasDeferredScope);
            if (overwritten) response.OverwrittenSetCount++;
            else response.CreatedSearchSetCount++;

            if (inserted != null)
            {
                if (!string.IsNullOrEmpty(normRel))
                    createdSetsBySourcePath[normRel] = inserted;
                var commentsAdded = includeComments && node.Comments != null && node.Comments.Count > 0 ? ApplyComments(document, inserted, node.Comments) : 0;
                response.CommentsAppliedCount += commentsAdded;
                if (hasDeferredScope)
                {
                    if (!string.IsNullOrEmpty(normRel)) deferredSourcePaths.Add(normRel);
                    deferredScopes.Add(new DeferredScopeResolutionEntry<SelectionSet> { TargetSet = inserted, FullPath = actualTargetPath,
                        SourceRelPath = normRel, ScopePaths = deferredSetPaths, Overwritten = overwritten, PreviousCopy = previousCopy,
                        CommentsAdded = commentsAdded });
                }
            }

            AddPreview(response, node, actualTargetPath, action, condList.Count, 0, 0, remappedInSet, needsRemapInSet, null, previewLimit);
        }

        private static void ImportStaticSelectionSet(
            Document document,
            SelectionSetTransferNode node,
            string targetFolderPath,
            string fullTargetPath,
            string conflictPolicy,
            bool apply,
            bool includeComments,
            TransferItemIndex<ModelItem> itemIndex,
            int previewLimit,
            HashSet<string> plannedTargetPaths,
            Dictionary<string, SelectionSet> createdSetsBySourcePath,
            SelectionSetsSnapshotImportResponse response)
        {
            var parentFolderPath = SavedViewpointTransferHelper.CombinePath(targetFolderPath, node.RelativeFolderPath);
            var existingFolder = FindGroupByPath(document.SelectionSets.RootItem, parentFolderPath);
            var existingIndex = existingFolder != null ? FindChildSetIndex(existingFolder, node.Name) : -1;
            var hasConflict = existingIndex >= 0 || plannedTargetPaths.Contains(fullTargetPath);
            var normRel = SavedViewpointTransferHelper.NormalizeRelativePath(node.RelativePath);

            if (hasConflict && conflictPolicy == SavedViewpointTransferConstants.ConflictSkip)
            {
                response.SkippedSetCount++;
                if (!string.IsNullOrEmpty(normRel))
                    response.TransferredSetPaths[normRel] = fullTargetPath;
                AddPreview(response, node, fullTargetPath, "skip", 0, node.ExplicitItems?.Count ?? 0, 0, 0, 0, "Skipped: set already exists.", previewLimit);
                return;
            }

            var actualName = hasConflict && conflictPolicy == SavedViewpointTransferConstants.ConflictDuplicate
                ? ResolveUniqueChildSetName(existingFolder, parentFolderPath, node.Name, plannedTargetPaths)
                : node.Name;
            var actualTargetPath = SavedViewpointTransferHelper.CombinePath(parentFolderPath, actualName);

            var explicitRefs = node.ExplicitItems ?? new List<TransferModelItemRef>();
            var matchedItems = new ModelItemCollection();
            var seen = new HashSet<ModelItem>();
            var needsRemapInSet = 0;
            var notEvaluatedBefore = response.ItemMatchStats.NotEvaluatedCount;

            if (itemIndex != null)
            {
                foreach (var itemRef in explicitRefs)
                {
                    var res = itemIndex.Resolve(itemRef);
                    response.ItemMatchStats.Record(res.MatchKind);
                    if (res.Matched && res.MatchedItem != null)
                    {
                        if (seen.Add(res.MatchedItem))
                            matchedItems.Add(res.MatchedItem);
                    }
                    else
                    {
                        needsRemapInSet++;
                        RecordNeedsRemap(response, actualTargetPath, "selection_set_item", itemRef, res.MatchKind, res.CandidateCount);
                    }
                }
            }

            var action = hasConflict && conflictPolicy == SavedViewpointTransferConstants.ConflictOverwrite ? "overwrite" : "create";
            string warning = needsRemapInSet > 0
                ? string.Format(CultureInfo.InvariantCulture, "{0} of {1} item(s) could not be matched and need manual remap.", needsRemapInSet,
                    explicitRefs.Count)
                : null;
            if (action == "overwrite" && TransferOverwriteGuard.LostEverything(
                explicitRefs.Count, matchedItems.Count, response.ItemMatchStats.NotEvaluatedCount - notEvaluatedBefore))
            {
                BlockOverwrite(response, node, normRel, actualTargetPath, "the set", explicitRefs.Count, 0, explicitRefs.Count, needsRemapInSet, previewLimit);
                return;
            }
            plannedTargetPaths.Add(actualTargetPath);
            if (!string.IsNullOrEmpty(normRel))
                response.TransferredSetPaths[normRel] = actualTargetPath;
            if (!apply)
            {
                AddPreview(response, node, actualTargetPath, action, 0, explicitRefs.Count, matchedItems.Count, 0, needsRemapInSet, warning, previewLimit);
                return;
            }

            var targetFolder = ResolveOrCreateFolder(document.SelectionSets, parentFolderPath, true, out var createdFolders);
            response.CreatedFolderCount += createdFolders;

            var newSet = new SelectionSet { DisplayName = actualName };
            if (matchedItems.Count > 0)
                newSet.ExplicitModelItems.AddRange(matchedItems);

            var inserted = InsertOrReplaceSelectionSet(document.SelectionSets, targetFolder, newSet, conflictPolicy, out var overwritten, out _);
            if (overwritten) response.OverwrittenSetCount++;
            else response.CreatedSelectionSetCount++;

            if (inserted != null)
            {
                if (!string.IsNullOrEmpty(normRel))
                    createdSetsBySourcePath[normRel] = inserted;
                if (includeComments && node.Comments != null && node.Comments.Count > 0)
                    response.CommentsAppliedCount += ApplyComments(document, inserted, node.Comments);
            }

            AddPreview(response, node, actualTargetPath, action, 0, explicitRefs.Count, matchedItems.Count, 0, needsRemapInSet, warning, previewLimit);
        }

        // The existing set stays, so references to it from the package keep resolving, as after a skip.
        private static void BlockOverwrite(
            SelectionSetsSnapshotImportResponse response,
            SelectionSetTransferNode node,
            string sourcePath,
            string targetPath,
            string what,
            int sourceCount,
            int conditionCount,
            int explicitCount,
            int needsRemapCount,
            int previewLimit)
        {
            var reason = TransferOverwriteGuard.Reason(what, sourceCount);
            response.FailedSetCount++;
            if (!string.IsNullOrEmpty(sourcePath))
                response.TransferredSetPaths[sourcePath] = targetPath;
            AddWarning(response.Warnings, "Set '" + targetPath + "': " + reason);
            AddPreview(response, node, targetPath, "blocked", conditionCount, explicitCount, 0, 0, needsRemapCount, reason, previewLimit);
        }

        private static string ResolveUniqueChildSetName(
            GroupItem existingFolder,
            string parentFolderPath,
            string baseName,
            HashSet<string> plannedTargetPaths)
        {
            var siblings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (existingFolder != null)
            {
                foreach (var child in existingFolder.Children.OfType<SelectionSet>())
                {
                    if (!string.IsNullOrWhiteSpace(child.DisplayName))
                        siblings.Add(child.DisplayName.Trim());
                }
            }
            var prefix = string.IsNullOrEmpty(parentFolderPath) ? string.Empty : parentFolderPath + "/";
            foreach (var planned in plannedTargetPaths)
            {
                if (string.IsNullOrEmpty(prefix))
                {
                    if (!planned.Contains("/"))
                        siblings.Add(planned);
                }
                else if (planned.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    var rest = planned.Substring(prefix.Length);
                    if (!rest.Contains("/"))
                        siblings.Add(rest);
                }
            }
            return SelectionSetTransferHelper.ResolveDuplicateSetName(baseName, siblings);
        }

        private static SearchCondition EvaluateOrRemapIdCondition(
            Document document,
            SearchCondition original,
            TransferSearchCondition dto,
            string fullTargetPath,
            int condIndex,
            string remapIdMode,
            TransferItemIndex<ModelItem> itemIndex,
            SelectionSetsSnapshotImportResponse response,
            ref int remappedInSet,
            ref int needsRemapInSet)
        {
            // Resolve the intended anchor FIRST (excluding potentially reused ElementId: strictly GUID -> Path -> unique Name),
            // so its membership is checked over every condition match, not only the capped sample.
            var res = dto.IdAnchor != null && itemIndex != null ? itemIndex.Resolve(dto.IdAnchor, includeElementId: false) : null;
            var anchorItem = res != null && res.Matched ? res.MatchedItem : null;
            var originalMatches = FindConditionMatches(document, original, anchorItem, out var anchorMatched);
            var propLabel = string.IsNullOrWhiteSpace(dto.PropertyDisplayName) ? dto.PropertyName : dto.PropertyDisplayName;
            var oldText = FormatVariantDisplay(dto.Value);

            if (dto.IdAnchor == null)
            {
                if (originalMatches.Count > 0)
                {
                    response.IdConditionsKeptCount++;
                    return original;
                }
                needsRemapInSet++;
                RecordNeedsRemap(response, fullTargetPath, "search_id_condition[" + condIndex + "]:" + propLabel,
                    new TransferModelItemRef { ElementId = oldText }, TransferItemMatchKinds.NotFound, 0);
                return original;
            }

            if (itemIndex == null)
            {
                needsRemapInSet++;
                RecordNeedsRemap(response, fullTargetPath, "search_id_condition[" + condIndex + "]:" + propLabel,
                    dto.IdAnchor, TransferItemMatchKinds.NotFound, 0);
                return original;
            }

            if (anchorItem != null)
            {
                if (anchorMatched)
                {
                    response.IdConditionsKeptCount++;
                    return original;
                }
                response.ItemMatchStats.Record(res.MatchKind);
            }
            else
            {
                // Keep original only when it matches by exact GUID or exact Path (never a weak non-unique name).
                if (originalMatches.Count > 0 && MatchesStrongAnchorIdentity(originalMatches, dto.IdAnchor))
                {
                    response.IdConditionsKeptCount++;
                    return original;
                }
                response.ItemMatchStats.Record(res.MatchKind);
                needsRemapInSet++;
                var reason = originalMatches.Count > 0 && res.MatchKind != TransferItemMatchKinds.NotEvaluated
                    ? "reused_id_anchor_not_found"
                    : res.MatchKind;
                RecordNeedsRemap(response, fullTargetPath, "search_id_condition[" + condIndex + "]:" + propLabel,
                    dto.IdAnchor, reason, res.CandidateCount);
                return original;
            }

            var targetProp = FindMatchingProperty(res.MatchedItem, dto);
            if (targetProp == null || targetProp.Value == null)
            {
                needsRemapInSet++;
                RecordNeedsRemap(response, fullTargetPath, "search_id_condition[" + condIndex + "]:" + propLabel,
                    dto.IdAnchor, "property_missing_on_target", 1);
                return original;
            }

            var newText = targetProp.Value.IsDisplayString ? targetProp.Value.ToDisplayString() : targetProp.Value.ToString();
            var applyRemap = remapIdMode == SelectionSetTransferConstants.RemapIdAuto;
            RecordIdRemap(response, new SelectionSetIdRemapRecord
            {
                SetPath = fullTargetPath,
                ConditionIndex = condIndex,
                PropertyDisplayName = propLabel,
                OldValue = oldText,
                NewValue = newText,
                MatchKind = res.MatchKind,
                MatchedItemName = res.MatchedName,
                MatchedItemPath = res.MatchedPath,
                Applied = applyRemap,
            });

            if (applyRemap)
            {
                response.IdConditionsRemappedCount++;
                remappedInSet++;
                var remappedValue = CoerceTargetVariant(targetProp.Value, original.Value);
                return new SearchCondition(
                    original.CategoryCombinedName,
                    original.PropertyCombinedName,
                    original.Options,
                    original.Comparison,
                    remappedValue);
            }

            needsRemapInSet++;
            RecordNeedsRemap(response, fullTargetPath, "search_id_condition[" + condIndex + "]:" + propLabel + " (suggested=" + newText + ")",
                dto.IdAnchor, "id_changed_candidate_found", 1);
            return original;
        }

        private static List<string> ApplySearchScope(
            Document document,
            Search search,
            TransferSearchDefinition def,
            string targetFolderPath,
            string fullTargetPath,
            string conflictPolicy,
            HashSet<string> packageSetPaths,
            HashSet<string> deferredSourcePaths,
            Dictionary<string, SelectionSet> createdSetsBySourcePath,
            TransferItemIndex<ModelItem> itemIndex,
            SelectionSetsSnapshotImportResponse response,
            ref int needsRemapInSet)
        {
            if (string.Equals(def.ScopeKind, SelectionSetTransferConstants.ScopeEmpty, StringComparison.OrdinalIgnoreCase))
            {
                search.Selection.Clear();
                return null;
            }

            if (string.Equals(def.ScopeKind, SelectionSetTransferConstants.ScopeExplicit, StringComparison.OrdinalIgnoreCase) &&
                def.ScopeItems != null && def.ScopeItems.Count > 0)
            {
                var scopeItems = new ModelItemCollection();
                if (itemIndex != null)
                {
                    foreach (var itemRef in def.ScopeItems)
                    {
                        var res = itemIndex.Resolve(itemRef);
                        response.ItemMatchStats.Record(res.MatchKind);
                        if (res.Matched && res.MatchedItem != null)
                            scopeItems.Add(res.MatchedItem);
                        else
                        {
                            needsRemapInSet++;
                            RecordNeedsRemap(response, fullTargetPath, "search_scope_item", itemRef, res.MatchKind, res.CandidateCount);
                        }
                    }
                }
                if (scopeItems.Count > 0)
                {
                    search.Selection.CopyFrom(scopeItems);
                }
                else
                {
                    // Never broaden an unresolved explicit scope to SelectAll().
                    search.Selection.Clear();
                    AddWarning(response.Warnings,
                        "Search Set '" + fullTargetPath + "' explicit scope resolved 0 items; preserved an empty scope instead of broadening to all items.");
                }
                return null;
            }

            if (string.Equals(def.ScopeKind, SelectionSetTransferConstants.ScopeSelectionSets, StringComparison.OrdinalIgnoreCase) &&
                def.ScopeSetPaths != null && def.ScopeSetPaths.Count > 0)
            {
                var mustDefer = false;
                var sources = new SelectionSourceCollection();
                foreach (var rawPath in def.ScopeSetPaths)
                {
                    var normPath = SavedViewpointTransferHelper.NormalizeRelativePath(rawPath);
                    if (TransferImportPartialHelper.ShouldDeferScopeReference(normPath, deferredSourcePaths, packageSetPaths, response.TransferredSetPaths))
                    {
                        mustDefer = true;
                        break;
                    }
                    if (createdSetsBySourcePath.TryGetValue(normPath, out var createdNow))
                    {
                        sources.Add(document.SelectionSets.CreateSelectionSource(createdNow));
                        continue;
                    }
                    var found = FindSelectionSetByPath(document.SelectionSets.RootItem, SavedViewpointTransferHelper.CombinePath(targetFolderPath, normPath))
                        ?? FindSelectionSetByPath(document.SelectionSets.RootItem, normPath);
                    if (found != null)
                        sources.Add(document.SelectionSets.CreateSelectionSource(found));
                    else
                    {
                        mustDefer = true;
                        break;
                    }
                }
                if (!mustDefer && sources.Count > 0)
                {
                    search.Selection.CopyFrom(sources);
                    return null;
                }
                // Keep scope empty until deferred pass resolves references; never broaden to SelectAll().
                search.Selection.Clear();
                return def.ScopeSetPaths;
            }

            search.Selection.SelectAll();
            return null;
        }

        private static void ResolveDeferredSelectionSetScopes(
            Document document, string targetFolderPath, HashSet<string> packageSetPaths,
            Dictionary<string, SelectionSet> createdSetsBySourcePath, List<DeferredScopeResolutionEntry<SelectionSet>> deferredScopes,
            SelectionSetsSnapshotImportResponse response, bool stoppedEarly)
        {
            TransferImportPartialHelper.ResolveDeferredScopes(
                deferredScopes, packageSetPaths, stoppedEarly,
                normPath => createdSetsBySourcePath.TryGetValue(normPath, out var found) ? found
                    : (stoppedEarly && packageSetPaths.Contains(normPath) && !response.TransferredSetPaths.ContainsKey(normPath)) ? null
                    : FindSelectionSetByPath(document.SelectionSets.RootItem, SavedViewpointTransferHelper.CombinePath(targetFolderPath, normPath))
                      ?? FindSelectionSetByPath(document.SelectionSets.RootItem, normPath),
                (entry, resolvedSources) =>
                {
                    try
                    {
                        var targetSet = entry.TargetSet; var parent = targetSet?.Parent;
                        if (targetSet == null || parent == null) return false;
                        var sources = new SelectionSourceCollection();
                        foreach (var src in resolvedSources) sources.Add(document.SelectionSets.CreateSelectionSource(src));
                        var copy = targetSet.CreateCopy() as SelectionSet;
                        var idx = sources.Count > 0 && copy != null && copy.HasSearch ? parent.Children.IndexOf(targetSet) : -1;
                        if (idx < 0) return false;
                        copy.Search.Selection.CopyFrom(sources);
                        document.SelectionSets.ReplaceWithCopy(parent, idx, copy);
                        if (parent.Children[idx] is SelectionSet liveSet)
                        {
                            entry.TargetSet = liveSet;
                            if (!string.IsNullOrEmpty(entry.SourceRelPath)) createdSetsBySourcePath[entry.SourceRelPath] = liveSet;
                        }
                        return true;
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn("Failed to apply deferred scope for Search Set '" + entry.FullPath + "': " + ex.Message, "SelectionSetTransfer");
                        return false;
                    }
                },
                (entry, reason) =>
                {
                    try
                    {
                        var targetSet = entry.TargetSet; var parent = targetSet?.Parent; var reverted = false;
                        if (targetSet != null && parent != null)
                        {
                            if (entry.Overwritten)
                            {
                                var idx = entry.PreviousCopy != null ? parent.Children.IndexOf(targetSet) : -1;
                                if (idx >= 0)
                                {
                                    document.SelectionSets.ReplaceWithCopy(parent, idx, entry.PreviousCopy);
                                    if (response.OverwrittenSetCount > 0) response.OverwrittenSetCount--;
                                    reverted = true;
                                }
                            }
                            else if (document.SelectionSets.Remove(parent, targetSet))
                            {
                                if (response.CreatedSearchSetCount > 0) response.CreatedSearchSetCount--;
                                reverted = true;
                            }
                        }
                        if (!reverted)
                        {
                            AddWarning(response.Warnings, "Search Set '" + entry.FullPath + "' could not be rolled back after scope failure.");
                            return false;
                        }
                        if (entry.CommentsAdded > 0) response.CommentsAppliedCount = Math.Max(0, response.CommentsAppliedCount - entry.CommentsAdded);
                        if (!string.IsNullOrEmpty(entry.SourceRelPath))
                        {
                            createdSetsBySourcePath.Remove(entry.SourceRelPath);
                            response.TransferredSetPaths.Remove(entry.SourceRelPath);
                        }
                        var previewItem = response.Preview.LastOrDefault(p => string.Equals(p.TargetPath, entry.FullPath, StringComparison.OrdinalIgnoreCase));
                        if (previewItem != null) { previewItem.Action = "rolled_back"; previewItem.Warning = reason; }
                        AddWarning(response.Warnings, reason);
                        return true;
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn("Failed to roll back deferred Search Set '" + entry.FullPath + "': " + ex.Message, "SelectionSetTransfer");
                        AddWarning(response.Warnings, "Failed to roll back Search Set '" + entry.FullPath + "': " + ex.Message);
                        return false;
                    }
                },
                warning => AddWarning(response.Warnings, warning));
        }

        private static SearchCondition BuildSearchCondition(
            Document document,
            TransferSearchCondition dto,
            double unitScale,
            Dictionary<string, Tuple<NamedConstant, NamedConstant>> runtimePropertyCache,
            string ownerPath,
            List<string> warnings)
        {
            var cat = BuildNamedConstant(dto.CategoryName, dto.CategoryDisplayName);
            var prop = BuildNamedConstant(dto.PropertyName, dto.PropertyDisplayName);
            var needsRuntimeBinding = !SearchSetRuntimeBindingHelper.IsRoundTrippableInternalName(dto.CategoryName) ||
                (!string.IsNullOrEmpty(dto.PropertyDisplayName) && !SearchSetRuntimeBindingHelper.IsRoundTrippableInternalName(dto.PropertyName));
            if (needsRuntimeBinding && !string.IsNullOrWhiteSpace(dto.CategoryDisplayName))
            {
                var rebound = ResolveRuntimeCombinedNames(document, dto.CategoryDisplayName, dto.PropertyDisplayName, runtimePropertyCache);
                if (rebound != null)
                {
                    cat = rebound.Item1 ?? cat;
                    prop = rebound.Item2 ?? prop;
                }
                else
                {
                    AddWarning(warnings,
                        "Search Set '" + ownerPath + "' could not rebind non-round-trippable property '" + dto.CategoryDisplayName + "/" +
                        (dto.PropertyDisplayName ?? string.Empty) + "' in target.");
                }
            }

            var opts = (SearchConditionOptions)dto.Options;
            var comp = Enum.TryParse(dto.Comparison, true, out SearchConditionComparison parsed)
                ? parsed
                : SearchConditionComparison.Equal;
            var val = BuildVariantData(dto.Value, unitScale);
            return new SearchCondition(cat, prop, opts, comp, val);
        }

        private static Tuple<NamedConstant, NamedConstant> ResolveRuntimeCombinedNames(
            Document document,
            string categoryDisplayName,
            string propertyDisplayName,
            Dictionary<string, Tuple<NamedConstant, NamedConstant>> cache)
        {
            var key = (categoryDisplayName ?? string.Empty) + "\u001f" + (propertyDisplayName ?? string.Empty);
            if (cache != null && cache.TryGetValue(key, out var cached))
                return cached;

            Tuple<NamedConstant, NamedConstant> found = null;
            if (document != null && document.Models != null)
            {
                var visited = 0;
                foreach (ModelItem item in document.Models.RootItemDescendantsAndSelf)
                {
                    visited++;
                    if ((visited & 1023) == 0)
                        ThrowIfCancelled("rebinding runtime property names");
                    var cats = item.PropertyCategories;
                    if (cats == null)
                        continue;
                    var catObj = cats.FindCategoryByDisplayName(categoryDisplayName);
                    if (catObj == null)
                        continue;
                    if (string.IsNullOrWhiteSpace(propertyDisplayName))
                    {
                        found = Tuple.Create(catObj.CombinedName, (NamedConstant)null);
                        break;
                    }
                    var propObj = catObj.Properties?.FindPropertyByDisplayName(propertyDisplayName);
                    if (propObj != null)
                    {
                        found = Tuple.Create(catObj.CombinedName, propObj.CombinedName);
                        break;
                    }
                }
            }

            if (cache != null)
                cache[key] = found;
            return found;
        }

        private static NamedConstant BuildNamedConstant(string name, string displayName)
        {
            var n = name ?? string.Empty;
            var d = displayName ?? string.Empty;
            if (!string.IsNullOrEmpty(n) && !string.IsNullOrEmpty(d))
                return new NamedConstant(n, d);
            if (!string.IsNullOrEmpty(n))
                return new NamedConstant(n);
            return new NamedConstant(d, d);
        }

        private static TransferVariantData ReadVariantData(VariantData data)
        {
            if (data == null || data.DataType == VariantDataType.None)
                return new TransferVariantData { DataType = VariantDataType.None.ToString() };

            var dto = new TransferVariantData { DataType = data.DataType.ToString() };
            switch (data.DataType)
            {
                case VariantDataType.DisplayString: dto.StringValue = data.ToDisplayString(); break;
                case VariantDataType.IdentifierString: dto.StringValue = data.ToIdentifierString(); break;
                case VariantDataType.Boolean: dto.BoolValue = data.ToBoolean(); break;
                case VariantDataType.Int32: dto.Int64Value = data.ToInt32(); break;
                case VariantDataType.Double: dto.DoubleValue = data.ToDouble(); break;
                case VariantDataType.DoubleLength: dto.DoubleValue = data.ToDoubleLength(); break;
                case VariantDataType.DoubleArea: dto.DoubleValue = data.ToDoubleArea(); break;
                case VariantDataType.DoubleVolume: dto.DoubleValue = data.ToDoubleVolume(); break;
                case VariantDataType.DoubleAngle: dto.DoubleValue = data.ToDoubleAngle(); break;
                case VariantDataType.DateTime: dto.DateTimeUtc = data.ToDateTime().ToUniversalTime(); break;
                case VariantDataType.NamedConstant:
                    var nc = data.ToNamedConstant();
                    dto.NamedConstantName = nc?.Name ?? string.Empty;
                    dto.NamedConstantDisplayName = nc?.DisplayName ?? string.Empty;
                    break;
                case VariantDataType.Point3D:
                    var p3 = data.ToPoint3D();
                    dto.PointX = p3.X; dto.PointY = p3.Y; dto.PointZ = p3.Z;
                    break;
                case VariantDataType.Point2D:
                    var p2 = data.ToPoint2D();
                    dto.PointX = p2.X; dto.PointY = p2.Y;
                    break;
                default:
                    ReadExtendedVariantData(data, dto);
                    break;
            }
            return dto;
        }

        private static void ReadExtendedVariantData(VariantData data, TransferVariantData dto)
        {
            var typeName = data.DataType.ToString();
            if (string.Equals(typeName, "Int64", StringComparison.Ordinal))
            {
                var m = typeof(VariantData).GetMethod("ToInt64", Type.EmptyTypes);
                if (m != null) { dto.Int64Value = Convert.ToInt64(m.Invoke(data, null), CultureInfo.InvariantCulture); return; }
            }
            else if (string.Equals(typeName, "Nat32", StringComparison.Ordinal))
            {
                var m = typeof(VariantData).GetMethod("ToNat32", Type.EmptyTypes);
                if (m != null) { dto.UInt64Value = Convert.ToUInt64(m.Invoke(data, null), CultureInfo.InvariantCulture); return; }
            }
            else if (string.Equals(typeName, "Nat64", StringComparison.Ordinal))
            {
                var m = typeof(VariantData).GetMethod("ToNat64", Type.EmptyTypes);
                if (m != null) { dto.UInt64Value = Convert.ToUInt64(m.Invoke(data, null), CultureInfo.InvariantCulture); return; }
            }
            dto.StringValue = data.ToString();
        }

        private static VariantData BuildVariantData(TransferVariantData dto, double scale)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.DataType))
                return VariantData.FromNone();

            var rawType = dto.DataType.Trim();
            if (string.Equals(rawType, "Int64", StringComparison.OrdinalIgnoreCase))
            {
                var m = typeof(VariantData).GetMethod("FromInt64", new[] { typeof(long) });
                var v = dto.Int64Value.GetValueOrDefault();
                return m != null ? (VariantData)m.Invoke(null, new object[] { v }) : VariantData.FromInt32((int)v);
            }
            if (string.Equals(rawType, "Nat32", StringComparison.OrdinalIgnoreCase))
            {
                var m = typeof(VariantData).GetMethod("FromNat32", new[] { typeof(uint) });
                var v = (uint)dto.UInt64Value.GetValueOrDefault();
                return m != null ? (VariantData)m.Invoke(null, new object[] { v }) : VariantData.FromInt32((int)v);
            }
            if (string.Equals(rawType, "Nat64", StringComparison.OrdinalIgnoreCase))
            {
                var m = typeof(VariantData).GetMethod("FromNat64", new[] { typeof(ulong) });
                var v = dto.UInt64Value.GetValueOrDefault();
                return m != null ? (VariantData)m.Invoke(null, new object[] { v }) : VariantData.FromDisplayString(v.ToString(CultureInfo.InvariantCulture));
            }

            if (!Enum.TryParse(rawType, true, out VariantDataType dataType) || dataType == VariantDataType.None)
                return VariantData.FromNone();

            switch (dataType)
            {
                case VariantDataType.DisplayString: return VariantData.FromDisplayString(dto.StringValue ?? string.Empty);
                case VariantDataType.IdentifierString: return VariantData.FromIdentifierString(dto.StringValue ?? string.Empty);
                case VariantDataType.Boolean: return VariantData.FromBoolean(dto.BoolValue.GetValueOrDefault());
                case VariantDataType.Int32: return VariantData.FromInt32((int)dto.Int64Value.GetValueOrDefault());
                case VariantDataType.Double: return VariantData.FromDouble(dto.DoubleValue.GetValueOrDefault());
                case VariantDataType.DoubleLength: return VariantData.FromDoubleLength(dto.DoubleValue.GetValueOrDefault() * scale);
                case VariantDataType.DoubleArea: return VariantData.FromDoubleArea(dto.DoubleValue.GetValueOrDefault() * scale * scale);
                case VariantDataType.DoubleVolume: return VariantData.FromDoubleVolume(dto.DoubleValue.GetValueOrDefault() * scale * scale * scale);
                case VariantDataType.DoubleAngle: return VariantData.FromDoubleAngle(dto.DoubleValue.GetValueOrDefault());
                case VariantDataType.DateTime: return VariantData.FromDateTime(dto.DateTimeUtc.GetValueOrDefault(DateTime.UtcNow));
                case VariantDataType.NamedConstant: return VariantData.FromNamedConstant(BuildNamedConstant(dto.NamedConstantName,
                    dto.NamedConstantDisplayName));
                case VariantDataType.Point3D: return VariantData.FromPoint3D(dto.PointX.GetValueOrDefault() * scale, dto.PointY.GetValueOrDefault() * scale,
                    dto.PointZ.GetValueOrDefault() * scale);
                case VariantDataType.Point2D: return VariantData.FromPoint2D(dto.PointX.GetValueOrDefault() * scale, dto.PointY.GetValueOrDefault() * scale);
                default: return VariantData.FromDisplayString(dto.StringValue ?? string.Empty);
            }
        }

        private static VariantData CoerceTargetVariant(VariantData targetValue, VariantData originalConditionValue)
        {
            if (originalConditionValue != null && originalConditionValue.DataType == VariantDataType.DisplayString &&
                targetValue.DataType != VariantDataType.DisplayString)
                return VariantData.FromDisplayString(targetValue.IsDisplayString ? targetValue.ToDisplayString() : targetValue.ToString());
            return targetValue;
        }

        private static TransferModelItemRef TryCaptureIdConditionAnchor(Document document, SearchCondition cond, Dictionary<ModelItem, string> pathCache)
        {
            try
            {
                var probe = new Search { Locations = SearchLocations.DescendantsAndSelf };
                probe.Selection.SelectAll();
                probe.SearchConditions.Add(cond);
                // Require a unique source match so multi-match contains/wildcard conditions are never collapsed into one item.
                var matches = probe.FindAll(document, false);
                if (matches == null || matches.Count != 1)
                    return null;
                return SavedViewpointTransferService.BuildModelItemRef(matches[0], pathCache);
            }
            catch
            {
                return null;
            }
        }

        private static List<ModelItem> FindConditionMatches(Document document, SearchCondition cond, ModelItem anchor, out bool anchorMatched)
        {
            var result = new List<ModelItem>();
            anchorMatched = false;
            try
            {
                var probe = new Search { Locations = SearchLocations.DescendantsAndSelf };
                probe.Selection.SelectAll();
                probe.SearchConditions.Add(cond);
                var found = probe.FindAll(document, false);
                if (found != null)
                    result = SelectionSetTransferHelper.SampleMatchesWithAnchor(found.Cast<ModelItem>(), 32, anchor, out anchorMatched);
            }
            catch (Exception ex)
            {
                Logger.Warn("SelectionSetTransferService: condition match probe failed: " + ex.Message);
            }
            return result;
        }

        private static bool MatchesStrongAnchorIdentity(List<ModelItem> matches, TransferModelItemRef anchor)
        {
            if (anchor == null)
                return true;
            var cache = new Dictionary<ModelItem, string>();
            foreach (var item in matches)
            {
                var itemRef = SavedViewpointTransferService.BuildModelItemRef(item, cache);
                if (!string.IsNullOrWhiteSpace(anchor.InstanceGuid) &&
                    string.Equals(itemRef.InstanceGuid, anchor.InstanceGuid, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (!string.IsNullOrWhiteSpace(anchor.Path) &&
                    string.Equals(itemRef.Path, anchor.Path, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static DataProperty FindMatchingProperty(ModelItem item, TransferSearchCondition dto)
        {
            if (item == null || item.PropertyCategories == null)
                return null;
            var cats = item.PropertyCategories;
            if (!string.IsNullOrWhiteSpace(dto.CategoryName) && !string.IsNullOrWhiteSpace(dto.PropertyName))
            {
                var byInternal = cats.FindPropertyByName(dto.CategoryName, dto.PropertyName);
                if (byInternal != null)
                    return byInternal;
            }
            if (!string.IsNullOrWhiteSpace(dto.CategoryDisplayName) && !string.IsNullOrWhiteSpace(dto.PropertyDisplayName))
            {
                var byDisplay = cats.FindPropertyByDisplayName(dto.CategoryDisplayName, dto.PropertyDisplayName);
                if (byDisplay != null)
                    return byDisplay;
            }
            return null;
        }

        private static bool NeedsTargetItemIndex(SelectionSetTransferNode node, string remapIdMode)
        {
            if (node == null)
                return false;
            if (string.Equals(node.Type, "selection_set", StringComparison.OrdinalIgnoreCase) &&
                node.ExplicitItems != null && node.ExplicitItems.Count > 0)
            {
                return true;
            }
            if (string.Equals(node.Type, "search_set", StringComparison.OrdinalIgnoreCase) && node.Search != null)
            {
                if (string.Equals(node.Search.ScopeKind, SelectionSetTransferConstants.ScopeExplicit, StringComparison.OrdinalIgnoreCase) &&
                    node.Search.ScopeItems != null && node.Search.ScopeItems.Count > 0)
                {
                    return true;
                }
                if (remapIdMode != SelectionSetTransferConstants.RemapIdOff &&
                    node.Search.Conditions != null &&
                    node.Search.Conditions.Any(c => c != null && c.IsIdCondition && c.IdAnchor != null))
                {
                    return true;
                }
            }
            return false;
        }

        private static SelectionSet InsertOrReplaceSelectionSet(
            DocumentSelectionSets selectionSets,
            GroupItem folder,
            SelectionSet newSet,
            string conflictPolicy,
            out bool overwritten,
            out SelectionSet previousCopy,
            bool capturePreviousCopy = false)
        {
            overwritten = false;
            previousCopy = null;
            var existingIndex = FindChildSetIndex(folder, newSet.DisplayName);
            if (existingIndex >= 0 && conflictPolicy == SavedViewpointTransferConstants.ConflictOverwrite)
            {
                if (capturePreviousCopy)
                    previousCopy = (folder.Children[existingIndex] as SelectionSet)?.CreateCopy() as SelectionSet;
                selectionSets.ReplaceWithCopy(folder, existingIndex, newSet);
                overwritten = true;
                return folder.Children[existingIndex] as SelectionSet;
            }
            selectionSets.InsertCopy(folder, folder.Children.Count, newSet);
            return folder.Children.OfType<SelectionSet>().LastOrDefault(s => string.Equals(s.DisplayName, newSet.DisplayName,
                StringComparison.OrdinalIgnoreCase));
        }

        private static GroupItem FindGroupByPath(GroupItem root, string normalizedPath)
        {
            if (root == null) return null;
            if (string.IsNullOrEmpty(normalizedPath)) return root;
            GroupItem current = root;
            foreach (var segment in normalizedPath.Split('/'))
            {
                var next = current.Children.OfType<GroupItem>().FirstOrDefault(g => string.Equals(g.DisplayName, segment, StringComparison.OrdinalIgnoreCase));
                if (next == null) return null;
                current = next;
            }
            return current;
        }

        internal static SelectionSet FindSelectionSetByPath(GroupItem root, string normalizedPath)
        {
            if (root == null || string.IsNullOrEmpty(normalizedPath)) return null;
            var parts = normalizedPath.Split('/');
            GroupItem current = root;
            for (var i = 0; i < parts.Length - 1; i++)
            {
                current = current.Children.OfType<GroupItem>().FirstOrDefault(g => string.Equals(g.DisplayName, parts[i], StringComparison.OrdinalIgnoreCase));
                if (current == null) return null;
            }
            return current.Children.OfType<SelectionSet>().FirstOrDefault(s => string.Equals(s.DisplayName, parts[parts.Length - 1],
                StringComparison.OrdinalIgnoreCase));
        }

        private static GroupItem ResolveOrCreateFolder(DocumentSelectionSets selectionSets, string normalizedPath, bool createMissing, out int createdCount)
        {
            createdCount = 0;
            GroupItem current = selectionSets.RootItem;
            if (string.IsNullOrEmpty(normalizedPath))
                return current;

            foreach (var segment in normalizedPath.Split('/'))
            {
                var next = current.Children.OfType<GroupItem>().FirstOrDefault(g => string.Equals(g.DisplayName, segment, StringComparison.OrdinalIgnoreCase));
                if (next == null)
                {
                    if (!createMissing) return null;
                    var folder = new FolderItem { DisplayName = segment };
                    selectionSets.InsertCopy(current, current.Children.Count, folder);
                    createdCount++;
                    next = current.Children.OfType<GroupItem>().LastOrDefault(g => string.Equals(g.DisplayName, segment, StringComparison.OrdinalIgnoreCase));
                    if (next == null)
                        throw new AgentCommandException(ErrorCodes.CommandFailed, "Failed to create selection sets folder: " + segment);
                }
                current = next;
            }
            return current;
        }

        private static int FindChildSetIndex(GroupItem folder, string name)
        {
            if (folder == null) return -1;
            for (var i = 0; i < folder.Children.Count; i++)
            {
                if (folder.Children[i] is SelectionSet s && string.Equals(s.DisplayName, name, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        internal static string BuildSavedItemPath(SavedItem item)
        {
            var stack = new Stack<string>();
            var cursor = item;
            while (cursor != null && cursor.Parent != null)
            {
                stack.Push(cursor.DisplayName ?? string.Empty);
                cursor = cursor.Parent;
            }
            return string.Join("/", stack.ToArray());
        }

        private static int ApplyComments(Document document, SavedItem item, List<SavedViewpointTransferComment> comments)
        {
            var added = 0;
            foreach (var c in comments)
            {
                if (c == null) continue;
                if (!Enum.TryParse(c.Status, true, out CommentStatus status))
                    status = CommentStatus.New;
                document.SelectionSets.AddComment(item, SavedViewpointTransferService.CreateComment(c.Body ?? string.Empty, status, c.Author));
                added++;
            }
            return added;
        }

        private static string FormatVariantDisplay(TransferVariantData val)
        {
            if (val == null) return string.Empty;
            if (!string.IsNullOrEmpty(val.StringValue)) return val.StringValue;
            if (val.Int64Value.HasValue) return val.Int64Value.Value.ToString(CultureInfo.InvariantCulture);
            if (val.UInt64Value.HasValue) return val.UInt64Value.Value.ToString(CultureInfo.InvariantCulture);
            if (val.DoubleValue.HasValue) return val.DoubleValue.Value.ToString("G", CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(val.NamedConstantDisplayName)) return val.NamedConstantDisplayName;
            return val.NamedConstantName ?? string.Empty;
        }

        private static void RecordIdRemap(SelectionSetsSnapshotImportResponse response, SelectionSetIdRemapRecord record)
        {
            response.TotalRemappedItemsCount++;
            if (response.RemappedItems.Count >= SelectionSetTransferConstants.MaxRemapEntries)
            {
                response.RemappedItemsTruncated = true;
                return;
            }
            response.RemappedItems.Add(record);
        }

        private static void RecordNeedsRemap(
            SelectionSetsSnapshotImportResponse response,
            string ownerPath,
            string context,
            TransferModelItemRef itemRef,
            string reason,
            int candidateCount)
        {
            response.TotalNeedsRemapCount++;
            if (response.NeedsRemap.Count >= SelectionSetTransferConstants.MaxRemapEntries)
            {
                response.NeedsRemapTruncated = true;
                return;
            }
            response.NeedsRemap.Add(new TransferItemRemapWarning
            {
                OwnerPath = ownerPath,
                Context = context,
                Reason = reason,
                SourceGuid = itemRef?.InstanceGuid,
                SourceElementId = itemRef?.ElementId,
                SourcePath = itemRef?.Path,
                SourceName = itemRef?.Name,
                CandidateCount = candidateCount,
            });
        }

        private static void AddPreview(
            SelectionSetsSnapshotImportResponse response,
            SelectionSetTransferNode node,
            string targetPath,
            string action,
            int condCount,
            int explicitCount,
            int matchedExplicitCount,
            int remappedIdCount,
            int needsRemapCount,
            string warning,
            int previewLimit)
        {
            if (response.Preview.Count >= previewLimit)
            {
                response.PreviewTruncated = true;
                return;
            }
            response.Preview.Add(new SelectionSetTransferItemOutcome
            {
                Type = node.Type,
                Name = node.Name,
                SourcePath = node.RelativePath,
                TargetPath = targetPath,
                Action = action,
                ConditionCount = condCount,
                ExplicitItemCount = explicitCount,
                MatchedExplicitItemCount = matchedExplicitCount,
                RemappedIdConditionCount = remappedIdCount,
                NeedsRemapCount = needsRemapCount,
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
    }
}
