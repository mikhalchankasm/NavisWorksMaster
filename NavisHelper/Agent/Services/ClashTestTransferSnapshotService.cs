using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using Autodesk.Navisworks.Api.Interop;
using NavisHelper.Agent.Contracts;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    internal sealed class ClashTestTransferSnapshotService
    {
        private static readonly PropertyInfo DefaultAssigneeProperty = typeof(ClashTest).GetProperty("DefaultAssignee");
        private static readonly PropertyInfo PriorityProperty = typeof(ClashTest).GetProperty("Priority");

        public ClashTestsSnapshotExportResponse ExportSnapshot(Document document, ClashTestsSnapshotExportRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            request = request ?? new ClashTestsSnapshotExportRequest();
            var clash = document.GetClash();
            if (clash == null || clash.TestsData == null)
                throw new AgentCommandException(ErrorCodes.NoActiveDocument, "Clash Detective data is not available on the source document.");

            var includeComments = request.IncludeComments.GetValueOrDefault(true);
            var maxExplicit = Math.Max(1, Math.Min(
                ClashTestTransferSnapshotConstants.HardMaxExplicitItemsPerSide,
                request.MaxExplicitItemsPerSide.GetValueOrDefault(ClashTestTransferSnapshotConstants.DefaultMaxExplicitItemsPerSide)));

            var allTests = ClashApiCompat.GetClashTests(clash).Where(t => t != null).ToList();
            var selected = FilterTests(allTests, request.TestNames, request.NamePrefix);

            var response = new ClashTestsSnapshotExportResponse
            {
                SourceDocument = document.FileName ?? string.Empty,
                Package = new ClashTestTransferSnapshotPackage
                {
                    CreatedAtUtc = DateTime.UtcNow,
                    SourceDocument = document.FileName ?? string.Empty,
                    SourceUnits = SavedViewpointTransferService.FormatDocumentUnits(document.Units),
                },
            };
            response.Package.Warnings.Add("Clash results, saved result viewpoints, and calculation history are not transferred; tests are created ready to run in the target document.");

            var pathCache = new Dictionary<ModelItem, string>();
            for (var i = 0; i < selected.Count; i++)
            {
                ThrowIfCancelled("clash tests snapshot export");
                HostRequestDeadline.Current?.ReportProgress(i + 1, selected.Count);

                var test = selected[i];
                var item = ExportTest(document, test, includeComments, maxExplicit, pathCache, response.Warnings);
                response.Package.Tests.Add(item);
            }

            foreach (var w in response.Warnings)
                AddWarning(response.Package.Warnings, w);

            var refPaths = ClashTestTransferSnapshotHelper.CollectReferencedSetPaths(response.Package.Tests);
            response.Package.ReferencedSetPaths = refPaths;
            response.Package.TestCount = response.Package.Tests.Count;
            response.TestCount = response.Package.Tests.Count;
            response.ReferencedSetPaths = new List<string>(refPaths);
            response.ReferencedSetCount = refPaths.Count;
            return response;
        }

        public ClashTestsSnapshotImportResponse ImportSnapshot(Document document, ClashTestsSnapshotImportRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            request = request ?? new ClashTestsSnapshotImportRequest();
            var clash = document.GetClash();
            if (clash == null || clash.TestsData == null || clash.TestsData.Value == null)
                throw new AgentCommandException(ErrorCodes.NoActiveDocument, "Clash Detective data is not available on the target document.");

            var validationError = ClashTestTransferSnapshotHelper.ValidatePackage(request.Package);
            if (!string.IsNullOrEmpty(validationError))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, validationError);

            var conflictPolicy = SavedViewpointTransferHelper.NormalizeConflictPolicy(request.ConflictPolicy);
            if (conflictPolicy == null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "conflictPolicy must be skip, overwrite, or duplicate.");

            var apply = request.Apply == true;
            var includeComments = request.IncludeComments.GetValueOrDefault(true);
            var targetSetFolderPath = SavedViewpointTransferHelper.NormalizeRelativePath(request.TargetSetFolderPath);
            var previewLimit = Math.Max(1, Math.Min(
                ClashTestTransferSnapshotConstants.MaxPreviewLimit,
                request.PreviewLimit.GetValueOrDefault(ClashTestTransferSnapshotConstants.DefaultPreviewLimit)));

            var response = new ClashTestsSnapshotImportResponse
            {
                Apply = apply,
                Applied = false,
                TargetDocument = document.FileName ?? string.Empty,
                ConflictPolicy = conflictPolicy,
            };

            var tests = request.Package.Tests ?? new List<ClashTestTransferSnapshotItem>();
            var needsItemIndex = tests.Any(t => t != null && (HasExplicitItems(t.SideA) || HasExplicitItems(t.SideB)));
            TransferItemIndex<ModelItem> itemIndex = needsItemIndex
                ? SavedViewpointTransferService.BuildTargetItemIndex(document, apply, response.Warnings,
                    tests.Where(t => t != null).SelectMany(t => new[] { t.SideA, t.SideB })
                        .Where(side => side?.ExplicitItems != null).SelectMany(side => side.ExplicitItems), rootsOnly: request.RootsOnly)
                : null;

            var existingNames = new HashSet<string>(
                ClashApiCompat.GetClashTests(clash)
                    .Where(t => t != null)
                    .Select(t => t.DisplayName ?? string.Empty),
                StringComparer.OrdinalIgnoreCase);
            var missingSetTracker = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var plannedAvailableSets = !apply && request.PlannedAvailableSetPaths != null && request.PlannedAvailableSetPaths.Count > 0
                ? new HashSet<string>(
                    request.PlannedAvailableSetPaths
                        .Select(SavedViewpointTransferHelper.NormalizeRelativePath)
                        .Where(p => !string.IsNullOrEmpty(p)),
                    StringComparer.OrdinalIgnoreCase)
                : null;
            var remappedSetPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (request.RemappedSetPaths != null)
            {
                foreach (var kv in request.RemappedSetPaths)
                {
                    var src = SavedViewpointTransferHelper.NormalizeRelativePath(kv.Key);
                    var dst = SavedViewpointTransferHelper.NormalizeRelativePath(kv.Value);
                    if (!string.IsNullOrEmpty(src) && !string.IsNullOrEmpty(dst))
                        remappedSetPaths[src] = dst;
                }
            }

            List<string> availableBaseIgnoreRules = !apply && tests.Any(t => t?.EnabledIgnoreRuleNames != null && t.EnabledIgnoreRuleNames.Count > 0)
                ? LoadAvailableIgnoreRuleNames(document)
                : null;

            for (var i = 0; i < tests.Count; i++)
            {
                ThrowIfCancelled("clash tests snapshot import");
                HostRequestDeadline.Current?.ReportProgress(i + 1, tests.Count);

                var dto = tests[i];
                if (dto == null)
                    continue;
                response.PlannedTestCount++;
                ImportSingleTest(
                    document, clash, dto, targetSetFolderPath, plannedAvailableSets, remappedSetPaths, availableBaseIgnoreRules,
                    conflictPolicy, apply, includeComments, request.RootsOnly,
                    itemIndex, existingNames, missingSetTracker, previewLimit, response);
            }

            response.Applied = apply;
            response.Changed = apply
                ? (bool?)(response.CreatedTestCount > 0 || response.OverwrittenTestCount > 0)
                : null;
            response.Message = apply
                ? string.Format(
                    CultureInfo.InvariantCulture,
                    "Transferred {0} Clash Test(s) ({1} created, {2} overwritten, {3} skipped, {4} failed). {5} missing set reference(s), {6} item(s) need manual remap.",
                    response.CreatedTestCount + response.OverwrittenTestCount,
                    response.CreatedTestCount,
                    response.OverwrittenTestCount,
                    response.SkippedTestCount,
                    response.FailedTestCount,
                    response.MissingSetPaths.Count,
                    response.TotalNeedsRemapCount)
                : string.Format(
                    CultureInfo.InvariantCulture,
                    "Dry-run only (apply=false): planned {0} Clash Test(s). {1} missing set reference(s), {2} item(s) need manual remap.",
                    response.PlannedTestCount,
                    response.MissingSetPaths.Count,
                    response.TotalNeedsRemapCount);
            return response;
        }

        private static ClashTestTransferSnapshotItem ExportTest(
            Document document,
            ClashTest test,
            bool includeComments,
            int maxExplicit,
            Dictionary<ModelItem, string> pathCache,
            List<string> warnings)
        {
            var name = test.DisplayName ?? string.Empty;
            var item = new ClashTestTransferSnapshotItem
            {
                Name = name,
                TestType = test.TestType.ToString(),
                CustomTestName = test.CustomTestName,
                ToleranceMm = Math.Round(test.Tolerance * UnitConversion.ScaleFactor(document.Units, Units.Millimeters), 6),
                MergeComposites = test.MergeComposites,
                Priority = ReadPriority(test),
                DefaultAssignee = ReadDefaultAssignee(test),
                SideA = ExportSide(document, test.SelectionA, name, "A", maxExplicit, pathCache, warnings),
                SideB = ExportSide(document, test.SelectionB, name, "B", maxExplicit, pathCache, warnings),
            };

            if (test.IgnoreRules != null)
            {
                foreach (Rule rule in test.IgnoreRules)
                {
                    if (rule != null && rule.IsEnabled && !string.IsNullOrWhiteSpace(rule.DisplayName))
                        item.EnabledIgnoreRuleNames.Add(rule.DisplayName.Trim());
                }
            }

            if (includeComments)
                SavedViewpointTransferService.ReadComments(test, item.Comments);

            return item;
        }

        private static ClashTestTransferSideSnapshot ExportSide(
            Document document,
            ClashSelection clashSide,
            string testName,
            string sideLabel,
            int maxExplicit,
            Dictionary<ModelItem, string> pathCache,
            List<string> warnings)
        {
            var dto = new ClashTestTransferSideSnapshot();
            if (clashSide == null || clashSide.Selection == null)
                return dto;

            dto.SelfIntersect = clashSide.SelfIntersect;
            dto.PrimitiveTypes = (int)clashSide.PrimitiveTypes;
            var selection = clashSide.Selection;

            if (selection.IsClear)
            {
                dto.Kind = ClashTestTransferSnapshotConstants.SideKindEmpty;
                return dto;
            }

            if (selection.HasSelectionSources && selection.SelectionSources.Count > 0)
            {
                var setPaths = new List<string>();
                var hadUnresolved = false;
                foreach (SelectionSource src in selection.SelectionSources)
                {
                    var resolved = document.SelectionSets.ResolveSelectionSource(src);
                    if (resolved is SelectionSet refSet)
                        setPaths.Add(SelectionSetTransferService.BuildSavedItemPath(refSet));
                    else if (resolved is GroupItem folderGroup)
                        CollectFolderSetPaths(folderGroup, setPaths);
                    else
                        hadUnresolved = true;
                }
                if (setPaths.Count > 0)
                {
                    dto.Kind = ClashTestTransferSnapshotConstants.SideKindSelectionSets;
                    dto.SelectionSetPaths.AddRange(setPaths.Distinct(StringComparer.OrdinalIgnoreCase));
                    if (hadUnresolved)
                        AddWarning(warnings, "Clash Test '" + testName + "' side " + sideLabel + " had an unsupported SelectionSource alongside set references.");
                    return dto;
                }
                AddWarning(warnings, "Clash Test '" + testName + "' side " + sideLabel + " SelectionSource(s) did not resolve to any Selection Set; preserved as empty.");
                dto.Kind = ClashTestTransferSnapshotConstants.SideKindEmpty;
                return dto;
            }

            if (selection.HasExplicitSelection && selection.ExplicitSelection.Count > 0)
            {
                dto.Kind = ClashTestTransferSnapshotConstants.SideKindExplicit;
                foreach (ModelItem item in selection.ExplicitSelection)
                {
                    if (dto.ExplicitItems.Count >= maxExplicit)
                    {
                        dto.ExplicitItemsTruncated = true;
                        AddWarning(warnings, "Clash Test '" + testName + "' side " + sideLabel + " exceeded maxExplicitItemsPerSide (" + maxExplicit + ") and was truncated.");
                        break;
                    }
                    dto.ExplicitItems.Add(SavedViewpointTransferService.BuildModelItemRef(item, pathCache));
                }
                return dto;
            }

            dto.Kind = ClashTestTransferSnapshotConstants.SideKindEmpty;
            return dto;
        }

        private static void ImportSingleTest(
            Document document,
            DocumentClash clash,
            ClashTestTransferSnapshotItem dto,
            string targetSetFolderPath,
            HashSet<string> plannedAvailableSets,
            Dictionary<string, string> remappedSetPaths,
            List<string> availableBaseIgnoreRules,
            string conflictPolicy,
            bool apply,
            bool includeComments,
            bool rootsOnly,
            TransferItemIndex<ModelItem> itemIndex,
            HashSet<string> existingNames,
            HashSet<string> missingSetTracker,
            int previewLimit,
            ClashTestsSnapshotImportResponse response)
        {
            var baseName = string.IsNullOrWhiteSpace(dto.Name) ? "Transferred Clash Test" : dto.Name.Trim();
            var hasConflict = existingNames.Contains(baseName);

            if (hasConflict && conflictPolicy == SavedViewpointTransferConstants.ConflictSkip)
            {
                response.SkippedTestCount++;
                AddPreview(response, dto, baseName, "skip", 0, 0, 0, "Skipped: clash test already exists.", previewLimit);
                return;
            }

            var targetName = hasConflict && conflictPolicy == SavedViewpointTransferConstants.ConflictDuplicate
                ? ClashTestTransferSnapshotHelper.ResolveDuplicateTestName(baseName, existingNames)
                : baseName;

            var missingInTest = 0;
            var needsRemapInTest = 0;
            var hadTruncatedSide = false;
            var sideA = ResolveSide(document, dto.SideA, targetName, "side_a", targetSetFolderPath, plannedAvailableSets, remappedSetPaths, itemIndex, missingSetTracker, response, ref missingInTest, ref needsRemapInTest, ref hadTruncatedSide);
            var sideB = ResolveSide(document, dto.SideB, targetName, "side_b", targetSetFolderPath, plannedAvailableSets, remappedSetPaths, itemIndex, missingSetTracker, response, ref missingInTest, ref needsRemapInTest, ref hadTruncatedSide);

            var action = hasConflict && conflictPolicy == SavedViewpointTransferConstants.ConflictOverwrite ? "overwrite" : "create";
            var warningParts = new List<string>();
            if (missingInTest > 0 || needsRemapInTest > 0)
            {
                warningParts.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} missing set reference(s), {1} explicit item(s) need manual remap.",
                    missingInTest, needsRemapInTest));
            }
            if (hadTruncatedSide)
                warningParts.Add("Source explicit item selection was truncated during export.");
            var warning = warningParts.Count > 0 ? string.Join(" ", warningParts) : null;

            if (action == "overwrite" && (sideA.LostEverything || sideB.LostEverything))
            {
                var lost = sideA.LostEverything ? sideA : sideB;
                var reason = TransferOverwriteGuard.Reason(sideA.LostEverything ? "side A" : "side B", lost.SourceCount);
                response.FailedTestCount++;
                AddWarning(response.Warnings, "Clash Test '" + targetName + "': " + reason);
                AddPreview(response, dto, targetName, "blocked", missingInTest, needsRemapInTest, 0, reason, previewLimit);
                return;
            }

            if (rootsOnly && (needsRemapInTest > 0 || hadTruncatedSide))
            {
                response.FailedTestCount++;
                AddPreview(response, dto, targetName, "blocked", missingInTest, needsRemapInTest, 0, warning, previewLimit);
                return;
            }

            if (!apply)
            {
                var plannedRules = CountDryRunIgnoreRules(availableBaseIgnoreRules, dto.EnabledIgnoreRuleNames, targetName, response.Warnings);
                existingNames.Add(targetName);
                AddPreview(response, dto, targetName, action, missingInTest, needsRemapInTest, plannedRules, warning, previewLimit);
                return;
            }

            try
            {
                var isOverwrite = hasConflict && conflictPolicy == SavedViewpointTransferConstants.ConflictOverwrite;
                var previous = isOverwrite
                    ? ClashApiCompat.GetClashTests(clash)
                        .FirstOrDefault(t => t != null && string.Equals(t.DisplayName, targetName, StringComparison.OrdinalIgnoreCase))
                    : null;
                var previousCopy = previous != null ? previous.CreateCopy() as ClashTest : null;
                var creationName = isOverwrite
                    ? targetName + " [replacement " + Guid.NewGuid().ToString("N").Substring(0, 8) + "]"
                    : targetName;

                var test = BuildClashTest(document, creationName, dto, sideA, sideB, includeComments, response.Warnings, out var ignoreRulesApplied, out var commentsAdded);
                ClashApiCompat.AddClashTestCopy(clash.TestsData, test);

                if (isOverwrite)
                {
                    try
                    {
                        var currentPrev = ClashApiCompat.GetClashTests(clash)
                            .FirstOrDefault(t => string.Equals(t.DisplayName, targetName, StringComparison.OrdinalIgnoreCase));
                        if (currentPrev != null)
                            ClashTestMutationService.RemoveTest(clash.TestsData, currentPrev);
                        var created = ClashApiCompat.GetClashTests(clash)
                            .FirstOrDefault(t => string.Equals(t.DisplayName, creationName, StringComparison.OrdinalIgnoreCase));
                        if (created == null)
                            throw new InvalidOperationException("Replacement test became unavailable before final rename.");
                        clash.TestsData.TestsEditDisplayName(created, targetName);
                        response.OverwrittenTestCount++;
                    }
                    catch (Exception replaceEx)
                    {
                        var orphan = ClashApiCompat.GetClashTests(clash)
                            .FirstOrDefault(t => string.Equals(t.DisplayName, creationName, StringComparison.OrdinalIgnoreCase));
                        if (orphan != null)
                            ClashTestMutationService.RemoveTest(clash.TestsData, orphan);
                        if (!ClashApiCompat.GetClashTests(clash).Any(t => string.Equals(t.DisplayName, targetName, StringComparison.OrdinalIgnoreCase)) && previousCopy != null)
                            ClashApiCompat.AddClashTestCopy(clash.TestsData, previousCopy);
                        throw new InvalidOperationException("Failed to overwrite clash test '" + targetName + "': " + replaceEx.Message, replaceEx);
                    }
                }
                else
                {
                    response.CreatedTestCount++;
                }

                response.CommentsAppliedCount += commentsAdded;
                existingNames.Add(targetName);
                AddPreview(response, dto, targetName, action, missingInTest, needsRemapInTest, ignoreRulesApplied, warning, previewLimit);
            }
            catch (Exception ex)
            {
                Logger.Warn("ClashTestTransferSnapshotService: failed to import clash test '" + targetName + "': " + ex.Message);
                response.FailedTestCount++;
                AddWarning(response.Warnings, "Failed to import clash test '" + targetName + "': " + ex.Message);
                AddPreview(response, dto, targetName, "failed", missingInTest, needsRemapInTest, 0, ex.Message, previewLimit);
            }
        }

        private sealed class ResolvedSideBinding
        {
            public SelectionSourceCollection Sources;
            public ModelItemCollection ExplicitItems;
            public int SourceCount;
            public int ResolvedCount;
            public int NotEvaluatedCount;
            public bool LostEverything => TransferOverwriteGuard.LostEverything(SourceCount, ResolvedCount, NotEvaluatedCount);
        }

        private static ResolvedSideBinding ResolveSide(
            Document document,
            ClashTestTransferSideSnapshot side,
            string testName,
            string sidePrefix,
            string targetSetFolderPath,
            HashSet<string> plannedAvailableSets,
            Dictionary<string, string> remappedSetPaths,
            TransferItemIndex<ModelItem> itemIndex,
            HashSet<string> missingSetTracker,
            ClashTestsSnapshotImportResponse response,
            ref int missingInTest,
            ref int needsRemapInTest,
            ref bool hadTruncatedSide)
        {
            var binding = new ResolvedSideBinding();
            if (side == null || string.IsNullOrWhiteSpace(side.Kind) || string.Equals(side.Kind, ClashTestTransferSnapshotConstants.SideKindEmpty, StringComparison.OrdinalIgnoreCase))
                return binding;

            if (string.Equals(side.Kind, ClashTestTransferSnapshotConstants.SideKindSelectionSets, StringComparison.OrdinalIgnoreCase))
            {
                var sources = new SelectionSourceCollection();
                foreach (var rawPath in side.SelectionSetPaths ?? new List<string>())
                {
                    var norm = SavedViewpointTransferHelper.NormalizeRelativePath(rawPath);
                    if (string.IsNullOrEmpty(norm)) continue;
                    binding.SourceCount++;
                    string mappedPath = null;
                    if (remappedSetPaths != null)
                        remappedSetPaths.TryGetValue(norm, out mappedPath);
                    var rebased = !string.IsNullOrEmpty(targetSetFolderPath)
                        ? SavedViewpointTransferHelper.CombinePath(targetSetFolderPath, norm)
                        : null;
                    var found = (!string.IsNullOrEmpty(mappedPath)
                        ? SelectionSetTransferService.FindSelectionSetByPath(document.SelectionSets.RootItem, mappedPath)
                        : null)
                        ?? (!string.IsNullOrEmpty(rebased)
                            ? SelectionSetTransferService.FindSelectionSetByPath(document.SelectionSets.RootItem, rebased)
                            : null)
                        ?? SelectionSetTransferService.FindSelectionSetByPath(document.SelectionSets.RootItem, norm);

                    if (found != null)
                    {
                        sources.Add(document.SelectionSets.CreateSelectionSource(found));
                        binding.ResolvedCount++;
                    }
                    else if (plannedAvailableSets != null &&
                        ((!string.IsNullOrEmpty(mappedPath) && plannedAvailableSets.Contains(mappedPath)) ||
                         (!string.IsNullOrEmpty(rebased) && plannedAvailableSets.Contains(rebased)) ||
                         plannedAvailableSets.Contains(norm)))
                    {
                        // Dry-run: referenced set is planned for transfer before clash import.
                        binding.ResolvedCount++;
                    }
                    else
                    {
                        missingInTest++;
                        if (missingSetTracker.Add(norm))
                            response.MissingSetPaths.Add(norm);
                        RecordNeedsRemap(response, testName, sidePrefix + "_selection_set",
                            new TransferModelItemRef { Path = norm, Name = norm.Split('/').LastOrDefault() },
                            "missing_selection_set", 0);
                    }
                }
                if (sources.Count > 0)
                    binding.Sources = sources;
                return binding;
            }

            if (string.Equals(side.Kind, ClashTestTransferSnapshotConstants.SideKindExplicit, StringComparison.OrdinalIgnoreCase))
            {
                if (side.ExplicitItemsTruncated)
                {
                    hadTruncatedSide = true;
                    AddWarning(response.Warnings, "Clash Test '" + testName + "' " + sidePrefix + " explicit selection was truncated during export; imported selection is incomplete.");
                }
                var items = new ModelItemCollection();
                var seen = new HashSet<ModelItem>();
                foreach (var itemRef in side.ExplicitItems ?? new List<TransferModelItemRef>())
                {
                    binding.SourceCount++;
                    var res = itemIndex == null
                        ? new TransferItemResolution<ModelItem> { Matched = false, MatchKind = TransferItemMatchKinds.NotFound }
                        : itemIndex.Resolve(itemRef);
                    response.ItemMatchStats.Record(res.MatchKind);
                    if (res.MatchKind == TransferItemMatchKinds.NotEvaluated)
                        binding.NotEvaluatedCount++;
                    if (res.Matched && res.MatchedItem != null)
                    {
                        binding.ResolvedCount++;
                        if (seen.Add(res.MatchedItem))
                            items.Add(res.MatchedItem);
                    }
                    else
                    {
                        needsRemapInTest++;
                        RecordNeedsRemap(response, testName, sidePrefix + "_explicit_item", itemRef, res.MatchKind, res.CandidateCount);
                    }
                }
                if (items.Count > 0)
                    binding.ExplicitItems = items;
                return binding;
            }

            throw new InvalidOperationException("Unsupported clash side kind '" + side.Kind + "' on test '" + testName + "'.");
        }

        private static ClashTest BuildClashTest(
            Document document,
            string name,
            ClashTestTransferSnapshotItem dto,
            ResolvedSideBinding sideA,
            ResolvedSideBinding sideB,
            bool includeComments,
            List<string> warnings,
            out int ignoreRulesApplied,
            out int commentsAdded)
        {
            ignoreRulesApplied = 0;
            commentsAdded = 0;
            if (!Enum.TryParse(dto.TestType, true, out ClashTestType testType))
                testType = ClashTestType.Hard;

            var test = new ClashTest
            {
                DisplayName = name,
                TestType = testType,
                Tolerance = Math.Max(0, dto.ToleranceMm) * UnitConversion.ScaleFactor(Units.Millimeters, document.Units),
                MergeComposites = dto.MergeComposites,
                Guid = Guid.Empty,
            };
            ApplyPriority(test, dto.Priority);
            if (!string.IsNullOrWhiteSpace(dto.CustomTestName))
                test.CustomTestName = dto.CustomTestName;
            ApplyDefaultAssignee(test, dto.DefaultAssignee);

            ApplySideBinding(test.SelectionA, dto.SideA, sideA);
            ApplySideBinding(test.SelectionB, dto.SideB, sideB);

            if (dto.EnabledIgnoreRuleNames != null && dto.EnabledIgnoreRuleNames.Count > 0)
            {
                ignoreRulesApplied = ApplyIgnoreRules(document, test, dto.EnabledIgnoreRuleNames, dto.Name, warnings);
            }

            if (includeComments && dto.Comments != null && dto.Comments.Count > 0)
            {
                foreach (var c in dto.Comments)
                {
                    if (c == null) continue;
                    if (!Enum.TryParse(c.Status, true, out CommentStatus status))
                        status = CommentStatus.New;
                    test.Comments.Add(SavedViewpointTransferService.CreateComment(c.Body ?? string.Empty, status, c.Author));
                    commentsAdded++;
                }
            }

            return test;
        }

        private static void ApplySideBinding(ClashSelection targetSide, ClashTestTransferSideSnapshot spec, ResolvedSideBinding resolved)
        {
            if (spec != null)
            {
                targetSide.SelfIntersect = spec.SelfIntersect;
                if (spec.PrimitiveTypes != 0)
                    targetSide.PrimitiveTypes = (PrimitiveTypes)spec.PrimitiveTypes;
            }

            if (resolved.Sources != null && resolved.Sources.Count > 0)
                targetSide.Selection.CopyFrom(resolved.Sources);
            else if (resolved.ExplicitItems != null && resolved.ExplicitItems.Count > 0)
                targetSide.Selection.CopyFrom(resolved.ExplicitItems);
            else
                targetSide.Selection.Clear();
        }

        private static int ApplyIgnoreRules(Document document, ClashTest test, List<string> enabledNames, string testName, List<string> warnings)
        {
            var applied = 0;
            try
            {
                LcClClashRules.LoadBaseRuleSet(test.IgnoreRules, document.State);
                var candidates = test.IgnoreRules.Cast<Rule>().Where(r => r != null).ToList();
                var matchedRules = new HashSet<Rule>();
                foreach (var wanted in enabledNames)
                {
                    var match = candidates.FirstOrDefault(r => string.Equals(r.DisplayName, wanted, StringComparison.OrdinalIgnoreCase))
                        ?? (ClashNativeIgnoreRuleService.IsSameFileRule(wanted)
                            ? candidates.FirstOrDefault(r => ClashNativeIgnoreRuleService.IsSameFileRule(r.DisplayName))
                            : null);
                    if (match != null)
                    {
                        matchedRules.Add(match);
                    }
                    else
                    {
                        AddWarning(warnings, "Clash Test '" + testName + "': ignore rule '" + wanted + "' is not available in target.");
                    }
                }
                foreach (var rule in candidates)
                {
                    var on = matchedRules.Contains(rule);
                    rule.IsEnabled = on;
                    if (on) applied++;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn("ClashTestTransferSnapshotService: failed to apply ignore rules for '" + testName + "': " + ex.Message);
                AddWarning(warnings, "Clash Test '" + testName + "': could not apply ignore rules: " + ex.Message);
            }
            return applied;
        }

        private static List<string> LoadAvailableIgnoreRuleNames(Document document)
        {
            var names = new List<string>();
            try
            {
                var probe = new ClashTest();
                LcClClashRules.LoadBaseRuleSet(probe.IgnoreRules, document.State);
                foreach (Rule rule in probe.IgnoreRules)
                {
                    if (rule != null && !string.IsNullOrWhiteSpace(rule.DisplayName))
                        names.Add(rule.DisplayName.Trim());
                }
            }
            catch (Exception ex)
            {
                Logger.Warn("ClashTestTransferSnapshotService: failed to probe base ignore rules: " + ex.Message);
            }
            return names;
        }

        private static int CountDryRunIgnoreRules(List<string> availableBaseRules, List<string> enabledNames, string testName, List<string> warnings)
        {
            if (enabledNames == null || enabledNames.Count == 0)
                return 0;
            if (availableBaseRules == null)
                return 0;

            var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var wanted in enabledNames)
            {
                var hit = availableBaseRules.FirstOrDefault(r => string.Equals(r, wanted, StringComparison.OrdinalIgnoreCase))
                    ?? (ClashNativeIgnoreRuleService.IsSameFileRule(wanted)
                        ? availableBaseRules.FirstOrDefault(r => ClashNativeIgnoreRuleService.IsSameFileRule(r))
                        : null);
                if (hit != null)
                    matched.Add(hit);
                else
                    AddWarning(warnings, "Clash Test '" + testName + "': ignore rule '" + wanted + "' is not available in target.");
            }
            return matched.Count;
        }

        private static int ReadPriority(ClashTest test)
        {
            if (test == null || PriorityProperty == null)
                return 0;
            try
            {
                var val = PriorityProperty.GetValue(test, null);
                return val is int i ? i : 0;
            }
            catch (Exception ex)
            {
                Logger.Warn("ClashTestTransferSnapshotService: failed to read Priority: " + ex.Message);
                return 0;
            }
        }

        private static void ApplyPriority(ClashTest test, int priority)
        {
            if (test == null || PriorityProperty == null || !PriorityProperty.CanWrite)
                return;
            try
            {
                PriorityProperty.SetValue(test, priority, null);
            }
            catch (Exception ex)
            {
                Logger.Warn("ClashTestTransferSnapshotService: failed to set Priority: " + ex.Message);
            }
        }

        private static string ReadDefaultAssignee(ClashTest test)
        {
            if (test == null || DefaultAssigneeProperty == null)
                return string.Empty;
            try
            {
                var val = DefaultAssigneeProperty.GetValue(test, null);
                if (val == null) return string.Empty;
                if (val is string s) return s;
                var displayProp = val.GetType().GetProperty("DisplayName");
                var display = displayProp?.GetValue(val, null) as string;
                return !string.IsNullOrWhiteSpace(display) ? display : (val.ToString() ?? string.Empty);
            }
            catch (Exception ex)
            {
                Logger.Warn("ClashTestTransferSnapshotService: failed to read DefaultAssignee: " + ex.Message);
                return string.Empty;
            }
        }

        private static void ApplyDefaultAssignee(ClashTest test, string assignee)
        {
            if (test == null || string.IsNullOrWhiteSpace(assignee) || DefaultAssigneeProperty == null || !DefaultAssigneeProperty.CanWrite)
                return;
            try
            {
                var propType = DefaultAssigneeProperty.PropertyType;
                if (propType == typeof(string))
                    DefaultAssigneeProperty.SetValue(test, assignee.Trim(), null);
                else
                    DefaultAssigneeProperty.SetValue(test, Activator.CreateInstance(propType, new object[] { assignee.Trim() }), null);
            }
            catch (Exception ex)
            {
                Logger.Warn("ClashTestTransferSnapshotService: failed to set DefaultAssignee: " + ex.Message);
            }
        }

        private static List<ClashTest> FilterTests(List<ClashTest> allTests, List<string> testNames, string namePrefix)
        {
            var hasNames = testNames != null && testNames.Count > 0;
            var hasPrefix = !string.IsNullOrWhiteSpace(namePrefix);
            if (!hasNames && !hasPrefix)
                return allTests;

            var nameSet = new HashSet<string>(
                (testNames ?? new List<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()),
                StringComparer.OrdinalIgnoreCase);
            var prefix = (namePrefix ?? string.Empty).Trim();
            return allTests.Where(t =>
                (hasNames && nameSet.Contains(t.DisplayName ?? string.Empty)) ||
                (hasPrefix && (t.DisplayName ?? string.Empty).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))).ToList();
        }

        private static void CollectFolderSetPaths(GroupItem folder, List<string> targetPaths)
        {
            if (folder == null) return;
            foreach (SavedItem child in folder.Children)
            {
                if (child is SelectionSet set)
                    targetPaths.Add(SelectionSetTransferService.BuildSavedItemPath(set));
                else if (child is GroupItem nested)
                    CollectFolderSetPaths(nested, targetPaths);
            }
        }

        private static bool HasExplicitItems(ClashTestTransferSideSnapshot side)
        {
            return side != null &&
                string.Equals(side.Kind, ClashTestTransferSnapshotConstants.SideKindExplicit, StringComparison.OrdinalIgnoreCase) &&
                side.ExplicitItems != null && side.ExplicitItems.Count > 0;
        }

        private static void RecordNeedsRemap(
            ClashTestsSnapshotImportResponse response,
            string ownerPath,
            string context,
            TransferModelItemRef itemRef,
            string reason,
            int candidateCount)
        {
            response.TotalNeedsRemapCount++;
            if (response.NeedsRemap.Count >= ClashTestTransferSnapshotConstants.MaxNeedsRemapEntries)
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
            ClashTestsSnapshotImportResponse response,
            ClashTestTransferSnapshotItem dto,
            string targetName,
            string action,
            int missingSets,
            int needsRemap,
            int ignoreRulesApplied,
            string warning,
            int previewLimit)
        {
            if (response.Preview.Count >= previewLimit)
            {
                response.PreviewTruncated = true;
                return;
            }
            response.Preview.Add(new ClashTestTransferItemOutcome
            {
                Name = dto.Name,
                TargetName = targetName,
                Action = action,
                TestType = dto.TestType,
                ToleranceMm = dto.ToleranceMm,
                SideAKind = dto.SideA?.Kind,
                SideBKind = dto.SideB?.Kind,
                MissingSetCount = missingSets,
                NeedsRemapCount = needsRemap,
                IgnoreRulesAppliedCount = ignoreRulesApplied,
                Warning = warning,
            });
        }

        private static void AddWarning(List<string> warnings, string message)
        {
            if (warnings != null && !string.IsNullOrWhiteSpace(message) && !warnings.Contains(message))
                warnings.Add(message);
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
