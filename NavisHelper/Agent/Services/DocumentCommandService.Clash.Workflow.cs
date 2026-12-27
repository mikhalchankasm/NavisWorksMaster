using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using NavisHelper.Agent.Contracts;
using NavisHelper.Core;

using static NavisHelper.Agent.Services.ClashReportService;

namespace NavisHelper.Agent.Services
{
    internal sealed partial class DocumentCommandService
    {
        private const int LargeClashStatusChangeThreshold = 500;
        private const string PositionalHandlesChangedWarning =
            "Result and group handles of this test are tree positions and changed with this grouping. " +
            "List results again before using handles, or select results by resultNames.";

        public ClashGroupCustomResponse ClashGroupCustom(Document document, ClashGroupCustomRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));

            request = request ?? new ClashGroupCustomRequest();
            var testsData = document.GetClash().TestsData;
            var tests = ClashApiCompat.GetClashTests(document.GetClash()).ToList();
            if (request.PropertyPair != null)
                return ClashGroupCustomByPropertyPair(document, testsData, tests, request);
            if (!string.IsNullOrEmpty(request.ExpectedPlanSha256))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "expectedPlanSha256 requires propertyPair.");
            if (request.Groups != null && request.Groups.Count > 0)
                return ClashGroupCustomBatch(document, testsData, tests, request);

            int testIndex;
            var test = ResolveRequiredClashTestHandle(tests, request.TestHandle, out testIndex);
            var response = new ClashGroupCustomResponse
            {
                Applied = false,
                TestHandle = BuildClashTestHandle(testIndex),
                TestName = test.DisplayName ?? string.Empty,
                GroupName = (request.GroupName ?? string.Empty).Trim(),
            };

            if (string.IsNullOrWhiteSpace(response.GroupName))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "groupName is required.");

            var requestedHandles = ClashResultNameSelector.NormalizeNames(request.ResultHandles);
            var requestedNames = ClashResultNameSelector.NormalizeNames(request.ResultNames);
            if (requestedHandles.Count == 0 && requestedNames.Count == 0)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "Specify resultHandles or resultNames.");
            response.RequestedResultCount = requestedHandles.Count + requestedNames.Count;
            var indexedResults = BuildIndexedClashResults(test, testIndex);
            var resultByHandle = indexedResults.ToDictionary(item => item.Handle, item => item.Result, StringComparer.OrdinalIgnoreCase);
            var resolvedResults = new List<ClashResult>();
            foreach (var handle in requestedHandles)
            {
                int handleTestIndex;
                int ignoredResultIndex;
                if (!ClashHandleHelper.TryParseResultHandle(handle, out handleTestIndex, out ignoredResultIndex) || handleTestIndex != testIndex)
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "Result handle does not belong to " + response.TestHandle + ": " + handle);

                ClashResult result;
                if (!resultByHandle.TryGetValue(handle, out result))
                    response.MissingResultHandles.Add(handle);
                else
                    resolvedResults.Add(result);
            }

            var nameSelection = ResolveClashResultNames(indexedResults, requestedNames);
            response.MissingResultNames.AddRange(nameSelection.MissingNames);
            response.AmbiguousResultNames.AddRange(nameSelection.AmbiguousNames);
            resolvedResults.AddRange(nameSelection.Positions.Select(position => indexedResults[position].Result));
            resolvedResults = resolvedResults.Distinct().ToList();
            if (response.MissingResultHandles.Count > 0 || !nameSelection.IsComplete)
            {
                if (!nameSelection.IsComplete)
                    response.Warnings.Add(ClashResultNameSelector.DescribeProblems(nameSelection));
                response.Message = "No changes were applied because one or more result handles or names were not resolved.";
                return response;
            }

            var existing = ClashGroupMutationService.FindGroup(test, response.GroupName);
            response.ExistingGroupFound = existing != null;
            if (existing != null && request.OverwriteExisting != true)
            {
                response.Message = "A ClashResultGroup with this name already exists. Re-run with overwriteExisting=true to rebuild it.";
                return response;
            }

            if (request.Apply != true)
            {
                response.Message = "Dry-run only. Pass apply=true to create the group.";
                return response;
            }

            ClashResultGroup group;
            using (var transaction = document.BeginTransaction("NavisHelper MCP Custom Clash Group"))
            {
                group = existing ?? ClashGroupMutationService.FindOrCreateGroup(testsData, test, response.GroupName);
                response.MovedResultCount = ClashGroupMutationService.RebuildGroup(testsData, test, group, resolvedResults);
                transaction.Commit();
            }
            response.Applied = true;
            response.GroupHandle = FindClashGroupHandle(test, testIndex, group);
            response.Warnings.Add(PositionalHandlesChangedWarning);
            response.Message = "Grouped " + resolvedResults.Count.ToString(CultureInfo.InvariantCulture) + " clash result(s).";
            return response;
        }

        private ClashGroupCustomResponse ClashGroupCustomByPropertyPair(
            Document document, DocumentClashTests testsData, IList<ClashTest> tests, ClashGroupCustomRequest request)
        {
            int testIndex;
            var test = ResolveRequiredClashTestHandle(tests, request.TestHandle, out testIndex);
            var pair = request.PropertyPair;
            try { ClashPropertyPairPlanner.ValidateSelectors(request); }
            catch (ArgumentException ex) { throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message); }
            var groups = BuildIndexedClashGroups(test, testIndex);
            if (groups.Any(g => g.Group.Guid == Guid.Empty) || groups.Select(g => g.Group.Guid).Distinct().Count() != groups.Count)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "Unique persistent group identities are required.");
            var rows = BuildIndexedClashResults(test, testIndex).Select(item => new ClashPropertyPairRow
            {
                ResultGuid = ClashResultGuidHelper.Read(() => item.Result.Guid),
                ResultHandle = item.Handle,
                A = ClashGroupMutationService.ReadPairProperty(item.Result.Item1, item.Result.Selection1, pair.CategoryA, pair.PropertyA),
                B = ClashGroupMutationService.ReadPairProperty(item.Result.Item2, item.Result.Selection2, pair.CategoryB, pair.PropertyB)
            }).ToList();
            ClashPropertyPairPlan plan;
            var groupState = groups.Select(g => g.Group.Guid.ToString("D") + ":" +
                g.Path.Length.ToString(CultureInfo.InvariantCulture) + ":" + g.Path + ":" +
                string.Join(",", g.Group.Children.OfType<ClashResult>().Select(r => r.Guid.ToString("D")).OrderBy(id => id, StringComparer.Ordinal)));
            try { plan = ClashPropertyPairPlanner.Build(ClashResultGuidHelper.Read(() => test.Guid), request, rows, groupState); }
            catch (ArgumentException ex) { throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message); }
            var response = plan.Groups.Count == 0
                ? new ClashGroupCustomResponse { Message = "No eligible results; ambiguous values are explicitly excluded." }
                : ClashGroupCustomBatch(document, testsData, tests, new ClashGroupCustomRequest
                {
                    TestHandle = request.TestHandle, Groups = plan.Groups, Apply = request.Apply,
                    OverwriteExisting = request.OverwriteExisting, PropertyPair = pair
                });
            response.TestHandle = request.TestHandle;
            response.TestName = test.DisplayName;
            response.PlanSha256 = plan.PlanSha256;
            response.PropertyValueCounts = plan.Counts;
            if (!response.Applied) response.PropertyPairSamples = plan.Samples;
            return response;
        }

        private ClashGroupCustomResponse ClashGroupCustomBatch(
            Document document,
            DocumentClashTests testsData,
            IList<ClashTest> tests,
            ClashGroupCustomRequest request)
        {
            var validationError = ClashGroupCustomBatchRules.ValidateBatch(request.Groups, request.TestHandle);
            if (validationError != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, validationError);

            var response = new ClashGroupCustomResponse
            {
                Applied = false,
                TestHandle = request.TestHandle,
                PlannedGroupCount = request.Groups.Count,
            };

            var indexedCache = new Dictionary<int, List<IndexedClashResult>>();
            var handleMapCache = new Dictionary<int, Dictionary<string, ClashResult>>();
            var resolvedPlans = new List<Tuple<ClashCustomGroupSpec, ClashTest, List<ClashResult>, ClashCustomGroupBatchItemResult>>();

            for (var i = 0; i < request.Groups.Count; i++)
            {
                var spec = request.Groups[i];
                var itemResult = new ClashCustomGroupBatchItemResult
                {
                    Index = i,
                    GroupName = (spec.GroupName ?? string.Empty).Trim(),
                };

                ClashTest test;
                int testIndex;
                try
                {
                    var handleToUse = !string.IsNullOrWhiteSpace(spec.TestHandle) ? spec.TestHandle : request.TestHandle;
                    if (!string.IsNullOrWhiteSpace(handleToUse))
                    {
                        test = ResolveRequiredClashTestHandle(tests, handleToUse, out testIndex);
                    }
                    else
                    {
                        var targetName = (spec.TestName ?? string.Empty).Trim();
                        test = tests.FirstOrDefault(t => string.Equals(t.DisplayName, targetName, StringComparison.OrdinalIgnoreCase))
                            ?? tests.FirstOrDefault(t => (t.DisplayName ?? string.Empty).IndexOf(targetName, StringComparison.OrdinalIgnoreCase) >= 0);
                        if (test == null)
                            throw new AgentCommandException(ErrorCodes.CommandFailed, "Clash test not found: " + targetName);
                        testIndex = GetClashTestIndex(tests, test);
                    }
                }
                catch (Exception ex)
                {
                    itemResult.Status = "failed";
                    itemResult.ErrorMessage = ex.Message;
                    response.FailedGroupCount++;
                    AddBatchGroupResult(response, itemResult);
                    continue;
                }

                itemResult.TestHandle = BuildClashTestHandle(testIndex);
                itemResult.TestName = test.DisplayName ?? string.Empty;

                List<IndexedClashResult> indexed;
                Dictionary<string, ClashResult> byHandle;
                if (!indexedCache.TryGetValue(testIndex, out indexed))
                {
                    indexed = BuildIndexedClashResults(test, testIndex);
                    byHandle = indexed.ToDictionary(item => item.Handle, item => item.Result, StringComparer.OrdinalIgnoreCase);
                    indexedCache[testIndex] = indexed;
                    handleMapCache[testIndex] = byHandle;
                }
                else
                {
                    byHandle = handleMapCache[testIndex];
                }

                var requestedHandles = ClashResultNameSelector.NormalizeNames(spec.ResultHandles);
                var requestedNames = ClashResultNameSelector.NormalizeNames(spec.ResultNames);
                itemResult.RequestedResultCount = requestedHandles.Count + requestedNames.Count;
                response.RequestedResultCount += itemResult.RequestedResultCount;

                var resolved = new List<ClashResult>();
                var missingHandles = new List<string>();
                foreach (var handle in requestedHandles)
                {
                    int handleTestIndex;
                    int ignoredResultIndex;
                    ClashResult found;
                    if (!ClashHandleHelper.TryParseResultHandle(handle, out handleTestIndex, out ignoredResultIndex) ||
                        handleTestIndex != testIndex ||
                        !byHandle.TryGetValue(handle, out found))
                    {
                        missingHandles.Add(handle);
                    }
                    else
                    {
                        resolved.Add(found);
                    }
                }

                var nameSelection = ResolveClashResultNames(indexed, requestedNames);
                resolved.AddRange(nameSelection.Positions.Select(pos => indexed[pos].Result));
                resolved = resolved.Distinct().ToList();

                if (missingHandles.Count > 0 || !nameSelection.IsComplete)
                {
                    itemResult.Status = "failed";
                    itemResult.ErrorMessage = missingHandles.Count > 0
                        ? "Missing or mismatched result handles (" + missingHandles.Count + ")."
                        : ClashResultNameSelector.DescribeProblems(nameSelection);
                    response.FailedGroupCount++;
                    AddBatchGroupResult(response, itemResult);
                    continue;
                }

                var existing = ClashGroupMutationService.FindGroup(test, itemResult.GroupName);
                itemResult.ExistingGroupFound = existing != null;
                if (existing != null && request.OverwriteExisting != true)
                {
                    itemResult.Status = "skipped_existing";
                    itemResult.ErrorMessage = "Group already exists (pass overwriteExisting=true to rebuild).";
                    response.FailedGroupCount++;
                    AddBatchGroupResult(response, itemResult);
                    continue;
                }

                itemResult.Status = "planned";
                resolvedPlans.Add(Tuple.Create(spec, test, resolved, itemResult));
                AddBatchGroupResult(response, itemResult);
            }

            if (request.Apply != true || (request.PropertyPair != null && response.FailedGroupCount > 0))
            {
                response.Message = "Dry-run only: " + resolvedPlans.Count.ToString(CultureInfo.InvariantCulture)
                    + " of " + request.Groups.Count.ToString(CultureInfo.InvariantCulture)
                    + " group(s) ready. Pass apply=true to create them in one transaction.";
                return response;
            }

            using (var transaction = document.BeginTransaction("NavisHelper MCP Batch Custom Clash Groups"))
            {
                foreach (var plan in resolvedPlans)
                {
                    var spec = plan.Item1;
                    var test = plan.Item2;
                    var targets = plan.Item3;
                    var itemResult = plan.Item4;

                    var group = ClashGroupMutationService.FindOrCreateGroup(testsData, test, itemResult.GroupName);
                    var moved = ClashGroupMutationService.RebuildGroup(testsData, test, group, targets);
                    itemResult.MovedResultCount = moved;
                    itemResult.Status = "applied";
                    response.CreatedGroupCount++;
                    response.MovedResultCount += moved;
                    response.GroupedResultCount += targets.Count;

                    ClashResultStatus parsedStatus;
                    if (!string.IsNullOrWhiteSpace(spec.Status) && Enum.TryParse(spec.Status.Trim(), true, out parsedStatus))
                    {
                        ClashWorkflowService.ApplyResultUpdates(testsData, targets, parsedStatus, spec.AssignedTo, spec.Comment);
                    }
                    else if (!string.IsNullOrWhiteSpace(spec.AssignedTo) || !string.IsNullOrWhiteSpace(spec.Comment))
                    {
                        ClashWorkflowService.ApplyMetadata(testsData, targets, spec.AssignedTo, spec.Comment);
                    }
                }
                if (request.PropertyPair != null)
                {
                    foreach (var plan in resolvedPlans)
                        ClashGroupMutationService.VerifyMembership(plan.Item2, plan.Item4.GroupName, plan.Item3);
                    foreach (var entry in indexedCache)
                        if (!entry.Value.Select(r => r.Result.Guid).OrderBy(g => g).SequenceEqual(
                            BuildIndexedClashResults(tests[entry.Key - 1], entry.Key).Select(r => r.Result.Guid).OrderBy(g => g)))
                            throw new InvalidOperationException("Property pair grouping changed the source result inventory.");
                }
                transaction.Commit();
            }

            response.Applied = true;
            if (response.CreatedGroupCount > 0)
                response.Warnings.Add(PositionalHandlesChangedWarning);
            response.Message = "Created/updated " + response.CreatedGroupCount.ToString(CultureInfo.InvariantCulture)
                + " group(s) covering " + response.GroupedResultCount.ToString(CultureInfo.InvariantCulture)
                + " clash result(s)"
                + (response.FailedGroupCount > 0 ? " (" + response.FailedGroupCount + " failed/skipped)." : ".");
            return response;
        }

        private static void AddBatchGroupResult(ClashGroupCustomResponse response, ClashCustomGroupBatchItemResult itemResult)
        {
            if (response.GroupResults.Count < ClashGroupCustomBatchRules.MaxReturnedGroupResults)
                response.GroupResults.Add(itemResult);
            else
                response.GroupResultsTruncated = true;
        }

        public ClashUngroupResponse ClashUngroup(Document document, ClashUngroupRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));

            request = request ?? new ClashUngroupRequest();
            var clash = document.GetClash();
            var testsData = clash.TestsData;
            var tests = ClashApiCompat.GetClashTests(clash).ToList();
            int testIndex;
            var test = ResolveRequiredClashTestHandle(tests, request.TestHandle, out testIndex);
            var response = new ClashUngroupResponse
            {
                TestHandle = BuildClashTestHandle(testIndex),
                TestName = test.DisplayName ?? string.Empty,
            };

            var groups = BuildIndexedClashGroups(test, testIndex);
            var requestedHandles = (request.GroupHandles ?? new List<string>())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var selected = new List<IndexedClashGroup>();
            if (requestedHandles.Count > 0)
            {
                foreach (var handle in requestedHandles)
                {
                    int handleTestIndex;
                    int ignoredGroupIndex;
                    if (!TryParseClashGroupHandle(handle, out handleTestIndex, out ignoredGroupIndex) || handleTestIndex != testIndex)
                        throw new AgentCommandException(ErrorCodes.SchemaViolation, "Group handle does not belong to " + response.TestHandle + ": " + handle);
                    var match = groups.FirstOrDefault(item => string.Equals(item.Handle, handle, StringComparison.OrdinalIgnoreCase));
                    if (match == null)
                        throw new AgentCommandException(ErrorCodes.SchemaViolation, "Clash group was not found: " + handle);
                    selected.Add(match);
                }
            }
            else if (!string.IsNullOrWhiteSpace(request.GroupNamePrefix))
            {
                selected.AddRange(groups.Where(item =>
                    (item.Group.DisplayName ?? string.Empty).StartsWith(request.GroupNamePrefix.Trim(), StringComparison.OrdinalIgnoreCase)));
            }
            else
            {
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "Specify groupHandles or groupNamePrefix.");
            }

            selected = selected.Distinct(IndexedClashGroupComparer.Instance).ToList();
            response.MatchedGroupCount = selected.Count;
            foreach (var item in selected)
            {
                response.Groups.Add(new ClashGroupReference
                {
                    GroupHandle = item.Handle,
                    GroupName = item.Group.DisplayName ?? string.Empty,
                    GroupPath = item.Path,
                    ResultCount = ClashWorkflowService.EnumerateResults(item.Group).Count,
                });
            }

            if (request.Apply != true)
            {
                response.Message = "Dry-run only. Pass apply=true to ungroup the matched groups.";
                return response;
            }

            using (var transaction = document.BeginTransaction("NavisHelper MCP Clash Ungroup"))
            {
                foreach (var item in selected.OrderByDescending(value => value.Index))
                {
                    response.MovedResultCount += ClashGroupMutationService.UngroupGroup(testsData, test, item.Group);
                    response.UngroupedGroupCount++;
                }
                transaction.Commit();
            }

            response.Applied = true;
            response.Message = "Ungrouped " + response.UngroupedGroupCount.ToString(CultureInfo.InvariantCulture) + " group(s).";
            return response;
        }

        public ClashSetStatusResponse ClashSetStatus(Document document, ClashSetStatusRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));

            request = request ?? new ClashSetStatusRequest();
            var scope = (request.Scope ?? string.Empty).Trim().ToLowerInvariant();
            if (scope != "results" && scope != "group" && scope != "test")
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "scope must be results, group, or test.");

            ClashResultStatus status;
            if (!Enum.TryParse((request.Status ?? string.Empty).Trim(), true, out status) || !Enum.IsDefined(typeof(ClashResultStatus), status))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "status must be New, Active, Reviewed, Approved, or Resolved.");

            var clash = document.GetClash();
            var testsData = clash.TestsData;
            var tests = ClashApiCompat.GetClashTests(clash).ToList();
            var targets = ResolveClashStatusTargets(tests, request, scope);
            var exclusion = ClashResultNameSelector.Exclude(targets.Select(target => target.DisplayName).ToList(), request.ExcludeResultNames);
            if (exclusion.MissingNames.Count > 0)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "excludeResultNames not found in scope: " + string.Join(", ", exclusion.MissingNames) + ".");
            targets = exclusion.KeptPositions.Select(position => targets[position]).ToList();
            var response = new ClashSetStatusResponse
            {
                Scope = scope,
                Status = status.ToString(),
                AffectedResultCount = targets.Count,
                ExcludedResultCount = exclusion.ExcludedCount,
                LargeStatusChangeThreshold = LargeClashStatusChangeThreshold,
            };
            Dictionary<Guid, string> bepComments = null;
            if (request.Bep != null)
            {
                var review = PreviewClashBep(document, tests, request, out bepComments);
                response.BepEvidence = review.BepEvidence;
                response.BepPreviewToken = review.BepPreviewToken;
                response.BepCounts = review.BepCounts;
                targets = targets.Where(t => bepComments.ContainsKey(t.Guid)).ToList();
                response.AffectedResultCount = targets.Count;
                if (targets.Count == 0) { response.Message = "No authorized BEP matches. No changes applied."; return response; }
            }
            foreach (var target in targets)
            {
                var transition = target.Status + " -> " + status;
                int count;
                response.StatusTransitions.TryGetValue(transition, out count);
                response.StatusTransitions[transition] = count + 1;
            }

            if (request.Apply == true && targets.Count > LargeClashStatusChangeThreshold && request.ConfirmLargeStatusChange != true)
            {
                response.ConfirmationRequired = true;
                response.Message = "Status change exceeds 500 clash results. Re-run with confirmLargeStatusChange=true after reviewing the dry-run.";
                return response;
            }

            if (request.Apply != true)
            {
                response.Message = "Dry-run only. Pass apply=true to update clash results.";
                return response;
            }

            using (var transaction = document.BeginTransaction("NavisHelper MCP Clash Status"))
            {
                if (bepComments == null)
                    ClashWorkflowService.ApplyResultUpdates(testsData, targets, status, request.AssignedTo, request.Comment);
                else
                    foreach (var target in targets)
                        ClashWorkflowService.ApplyResultUpdates(testsData, new[] { target }, status, request.AssignedTo, bepComments[target.Guid]);
                if (request.Bep != null)
                {
                    int verifiedTestIndex;
                    var actual = ClashWorkflowService.EnumerateResults(ResolveRequiredClashTestHandle(
                        ClashApiCompat.GetClashTests(clash).ToList(), request.TestHandle, out verifiedTestIndex)).ToDictionary(r => r.Guid);
                    if (targets.Any(t => !actual.ContainsKey(t.Guid) || actual[t.Guid].Status != status ||
                        actual[t.Guid].Comments?.Any(c => c.Body?.Replace("\r\n", "\n") == bepComments[t.Guid].Replace("\r\n", "\n")) != true))
                        throw new AgentCommandException(ErrorCodes.CommandFailed, "BEP status or comment verification failed; transaction not committed.");
                }
                transaction.Commit();
            }
            response.Applied = true;
            response.Message = "Updated " + targets.Count.ToString(CultureInfo.InvariantCulture) + " clash result(s).";
            return response;
        }

        private static ClashSetStatusResponse PreviewClashBep(Document document, IList<ClashTest> tests,
            ClashSetStatusRequest request, out Dictionary<Guid, string> comments)
        {
            int testIndex;
            var test = ResolveRequiredClashTestHandle(tests, request.TestHandle, out testIndex);
            var indexed = BuildIndexedClashResults(test, testIndex).ToDictionary(r => r.Result.Guid, r => r.Handle);
            if (test.Guid == Guid.Empty || indexed.ContainsKey(Guid.Empty))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "BEP review requires unique test and result identities.");
            var rows = new List<ClashBepEvidence>();
            var groups = BuildIndexedClashGroups(test, testIndex).Where(g =>
                (request.GroupHandles ?? new List<string>()).Any(h => string.Equals(h?.Trim(), g.Handle, StringComparison.OrdinalIgnoreCase))).ToList();
            if (groups.Any(g => g.Group.Guid == Guid.Empty || !ClashWorkflowService.EnumerateResults(g.Group).Any()))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "BEP requires nonempty groups with stable identities.");
            foreach (var group in groups)
                foreach (var result in ClashWorkflowService.EnumerateResults(group.Group))
                    rows.Add(new ClashBepEvidence
                    {
                        ResultHandle = indexed[result.Guid], GroupHandle = group.Handle, CurrentStatus = result.Status.ToString(),
                        Item1Name = result.Selection1?.Count == 1 ? result.Selection1[0]?.DisplayName : null,
                        Item2Name = result.Selection2?.Count == 1 ? result.Selection2[0]?.DisplayName : null,
                        Fingerprint = ClashBepPlanner.Fingerprint(group.Group.Guid.ToString(), group.Path, result.Guid.ToString(),
                            result.DisplayName, ClashReportService.GetClashAssignee(result.AssignedTo), BuildItemPath(result.Item1), BuildItemPath(result.Item2),
                            BepItems(result.Selection1), BepItems(result.Selection2),
                            result.Distance.ToString("R", CultureInfo.InvariantCulture), result.Center.ToString(),
                            ClashBepPlanner.Fingerprint(result.Comments?.Select(c => c.Body).ToArray() ?? new string[0])),
                    });
            var context = ClashBepPlanner.Fingerprint(document.FileName,
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(document).ToString(CultureInfo.InvariantCulture),
                string.Join(",", document.Models.Select(m => m.Guid.ToString())), test.Guid.ToString(), test.DisplayName, test.TestType.ToString(),
                BepSideFingerprint(document, test.SelectionA), BepSideFingerprint(document, test.SelectionB));
            ClashSetStatusResponse review;
            try
            {
                review = ClashBepPlanner.Preview(request,
                    ClashToleranceUnitConverter.ToMillimeters(test.Tolerance, document.Units.ToString()), context, rows);
            }
            catch (ArgumentException ex) { throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message); }
            var byHandle = indexed.ToDictionary(r => r.Value, r => r.Key);
            comments = review.BepEvidence.Where(r => ClashBepPlanner.IsAuthorized(request.Bep, r))
                .ToDictionary(r => byHandle[r.ResultHandle], r => (ClashBepPlanner.Comment(r) +
                    (string.IsNullOrWhiteSpace(request.Comment) ? "" : "\n" + request.Comment)).Trim());
            return review;
        }

        private static string BepSideFingerprint(Document document, ClashSelection side) => ClashBepPlanner.Fingerprint(
            side.SelfIntersect.ToString(), side.PrimitiveTypes.ToString(),
            BepItems(side.Selection.GetSelectedItems(document)));
        private static string BepItems(ModelItemCollection items) => items == null ? null :
            ClashBepPlanner.Fingerprint(items.Select(item =>
                ClashBepPlanner.Fingerprint(item.InstanceGuid.ToString(), BuildItemPath(item))).OrderBy(x => x, StringComparer.Ordinal).ToArray());

        public ClashGroupByProximityResponse ClashGroupByProximity(Document document, ClashGroupByProximityRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));

            request = request ?? new ClashGroupByProximityRequest();
            var groupMode = NormalizeClashClusterMode(request.GroupMode);
            var clusterDistanceMm = NormalizePositiveDouble(request.ClusterDistanceMm, 500, "clusterDistanceMm");
            var distanceUnits = SectionBoxHelper.MmToDocUnits(clusterDistanceMm);
            var minGroupSize = request.MinGroupSize.GetValueOrDefault(2);
            if (minGroupSize < 1)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "minGroupSize must be at least 1.");
            var maxResults = ClampClashListResultsLimit(request.MaxResults);
            var nameTemplate = string.IsNullOrWhiteSpace(request.GroupNameTemplate)
                ? "Зона {index:D2} ({count} колл.)"
                : request.GroupNameTemplate.Trim();
            var prefix = request.GroupNamePrefix ?? string.Empty;
            var statusPlan = ClashStatusFilterHelper.Normalize(request.StatusFilters, request.IncludeAllStatuses == true, true);
            var excludeFilters = NormalizeTextFilters(request.ExcludeItemNameContains);
            var clash = document.GetClash();
            var testsData = clash.TestsData;
            var tests = ClashApiCompat.GetClashTests(clash).ToList();
            var matchedTests = ResolveClashTests(tests, request.TestName, request.TestNames, request.TestHandles, null, null, true, "testName, testNames, or testHandles", "clash_group_by_proximity").ToList();
            var response = new ClashGroupByProximityResponse
            {
                GroupMode = groupMode,
                ClusterDistanceMm = clusterDistanceMm,
                MatchedTestCount = matchedTests.Count,
            };
            var plans = new List<ClashGroupPlan>();

            foreach (var test in matchedTests)
            {
                var testIndex = GetClashTestIndex(tests, test);
                var rows = new List<ClashClusterRow>();
                var resultIndex = 0;
                foreach (var workItem in EnumerateClashReportWorkItems(test, test.DisplayName ?? string.Empty, string.Empty))
                {
                    resultIndex++;
                    workItem.TestIndex = testIndex;
                    workItem.ResultIndex = resultIndex;
                    if (!statusPlan.IncludeAllStatuses && !MatchesClashStatusFilter(statusPlan.StatusFilters, workItem.Status))
                        continue;
                    if (request.IncludeIgnored != true && ClashWorkflowService.IsIgnoredResult(workItem.Result))
                        continue;
                    if (MatchesExcludedClashItemName(workItem.Result, excludeFilters, null))
                        continue;
                    if (response.AnalyzedResultCount >= maxResults)
                    {
                        response.ResultsTruncated = true;
                        continue;
                    }
                    rows.Add(BuildClashClusterRow(workItem));
                    response.AnalyzedResultCount++;
                }

                var clusters = BuildClashClusters(rows, groupMode, distanceUnits)
                    .Select(cluster => new { Cluster = cluster, Summary = BuildClashClusterSummary(cluster, groupMode, clusterDistanceMm, 5) })
                    .Where(item => item.Summary.ClashCount >= minGroupSize)
                    .OrderByDescending(item => item.Summary.ClashCount)
                    .ThenBy(item => item.Summary.ClusterId, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var takenNames = ClashGroupMutationService.GroupNamesOutsidePlan(
                    test, clusters.SelectMany(item => item.Cluster.Rows).Select(row => row.WorkItem.Result));
                var names = request.UngroupExistingFirst == true
                    ? ClashGroupNameAllocator.ForUngroupFirst(takenNames, prefix)
                    : new ClashGroupNameAllocator(takenNames);
                var nameIndex = 1;
                for (var index = 0; index < clusters.Count; index++)
                {
                    var summary = clusters[index].Summary;
                    var groupName = names.Allocate(value => prefix + FormatProximityGroupName(nameTemplate, value, summary), ref nameIndex);
                    nameIndex = ClashGroupNameAllocator.Next(nameIndex);
                    var planItem = new ClashGroupPlanItem
                    {
                        Index = plans.Count + 1,
                        TestIndex = testIndex,
                        TestHandle = BuildClashTestHandle(testIndex),
                        TestName = test.DisplayName ?? string.Empty,
                        GroupName = groupName,
                        CleanGroupName = groupName,
                        OwnerName = summary.DisplayNameA + " / " + summary.DisplayNameB,
                        ResultCount = summary.ClashCount,
                        ExistingGroupFound = ClashGroupMutationService.FindGroup(test, groupName) != null,
                        Status = request.Apply == true ? "pending" : "planned",
                    };
                    planItem.PreviewRows.AddRange(summary.PreviewRows);
                    plans.Add(new ClashGroupPlan
                    {
                        Item = planItem,
                        Results = clusters[index].Cluster.Rows.Select(row => row.WorkItem.Result).Where(result => result != null).ToList(),
                    });
                }
            }

            response.PlannedGroupCount = plans.Count;
            response.SkippedResultCount = Math.Max(0, response.AnalyzedResultCount - plans.Sum(plan => plan.Results.Count));
            response.Groups.AddRange(plans.Select(plan => plan.Item));
            if (request.Apply == true && response.AnalyzedResultCount > LargeClashGroupingConfirmationThreshold && request.ConfirmLargeGrouping != true)
            {
                response.ConfirmationRequired = true;
                response.Message = "Grouping scope exceeds 1000 results. Re-run with confirmLargeGrouping=true after reviewing the dry-run plan.";
                return response;
            }

            if (request.Apply != true)
            {
                response.Message = "Dry-run only. Pass apply=true to create proximity groups.";
                return response;
            }

            using (var transaction = document.BeginTransaction("NavisHelper MCP Proximity Clash Groups"))
            {
                foreach (var test in matchedTests)
                {
                    if (request.UngroupExistingFirst == true)
                    {
                        var plannedNames = new HashSet<string>(
                            plans.Where(plan => plan.Item.TestIndex == GetClashTestIndex(tests, test)).Select(plan => plan.Item.GroupName),
                            StringComparer.OrdinalIgnoreCase);
                        var existingGroups = BuildIndexedClashGroups(test, GetClashTestIndex(tests, test))
                            .Where(item => !string.IsNullOrEmpty(prefix)
                                ? (item.Group.DisplayName ?? string.Empty).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                                : plannedNames.Contains(item.Group.DisplayName ?? string.Empty))
                            .OrderByDescending(item => item.Index)
                            .ToList();
                        foreach (var existingGroup in existingGroups)
                            ClashGroupMutationService.UngroupGroup(testsData, test, existingGroup.Group);
                    }

                    foreach (var plan in plans.Where(item => item.Item.TestIndex == GetClashTestIndex(tests, test)))
                    {
                        try
                        {
                            var group = ClashGroupMutationService.FindOrCreateGroup(testsData, test, plan.Item.GroupName);
                            plan.Item.MovedResultCount = ClashGroupMutationService.RebuildGroup(testsData, test, group, plan.Results);
                            plan.Item.Applied = true;
                            plan.Item.Status = "applied";
                            response.AppliedGroupCount++;
                            response.MovedResultCount += plan.Item.MovedResultCount;
                        }
                        catch (Exception ex)
                        {
                            // Leaving the transaction uncommitted rolls every group of this call back.
                            throw new AgentCommandException(ErrorCodes.CommandFailed,
                                "Group '" + plan.Item.GroupName + "' failed, no group was changed: " + ex.Message);
                        }
                    }
                }

                transaction.Commit();
            }

            response.Applied = response.AppliedGroupCount > 0 || plans.Count == 0;
            response.Message = "Applied " + response.AppliedGroupCount.ToString(CultureInfo.InvariantCulture) + " proximity group(s).";
            return response;
        }

        public ClashIgnoreRulesResponse ClashIgnoreRules(Document document, ClashIgnoreRulesRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            request = request ?? new ClashIgnoreRulesRequest();
            var action = ClashIgnoreRulePayloadRules.NormalizeAction(request.Action);
            if (!ClashIgnoreRulePayloadRules.IsValidAction(action))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "action must be list, add, remove, or reset.");

            var response = new ClashIgnoreRulesResponse { Action = action };
            if (action == "reset")
            {
                List<ClashIgnoreRule> priorRules;
                string priorError;
                var loaded = ClashIgnoreRuleStore.TryLoad(document, out priorRules, out priorError);
                if (!loaded)
                    response.Warnings.Add("Existing saved ignore-rule payload is unreadable and will be replaced: " + priorError);

                if (request.Apply != true)
                {
                    response.RuleCount = loaded ? priorRules.Count : 0;
                    response.Message = loaded
                        ? "Dry-run only. Pass apply=true to clear " +
                            priorRules.Count.ToString(CultureInfo.InvariantCulture) +
                            " saved ignore rule(s) in '" + ClashIgnoreRulePayloadRules.DataViewpointPath + "'."
                        : "Dry-run only. Pass apply=true to reset the corrupt ignore-rule store ('" +
                            ClashIgnoreRulePayloadRules.DataViewpointPath + "').";
                    return response;
                }

                var cleared = ClashIgnoreRuleStore.Reset(document);
                response.Applied = cleared;
                response.RuleCount = 0;
                response.Message = cleared
                    ? "Cleared saved document ignore rules ('" + ClashIgnoreRulePayloadRules.DataViewpointPath +
                        "'). Existing Approved results were not reverted."
                    : "No saved document ignore-rule store was present ('" +
                        ClashIgnoreRulePayloadRules.DataViewpointPath + "').";
                return response;
            }

            var existing = ClashIgnoreRuleStore.Load(document);
            var planned = existing.ToList();
            if (action == "list")
            {
                response.Rules.AddRange(existing);
                response.RuleCount = existing.Count;
                response.Message = "Returned " + existing.Count.ToString(CultureInfo.InvariantCulture) + " document ignore rule(s).";
                return response;
            }

            if (action == "add")
            {
                ValidateIgnoreRule(request.Rule);
                if (planned.Any(rule => string.Equals(rule.Name, request.Rule.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "An ignore rule with this name already exists: " + request.Rule.Name);
                request.Rule.Name = request.Rule.Name.Trim();
                request.Rule.TestNamePattern = (request.Rule.TestNamePattern ?? string.Empty).Trim();
                request.Rule.Reason = (request.Rule.Reason ?? string.Empty).Trim();
                planned.Add(request.Rule);
            }
            else
            {
                var name = string.IsNullOrWhiteSpace(request.RuleName)
                    ? request.Rule == null ? string.Empty : request.Rule.Name
                    : request.RuleName;
                if (string.IsNullOrWhiteSpace(name))
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "remove requires ruleName.");
                var removed = planned.RemoveAll(rule => string.Equals(rule.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
                if (removed == 0)
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "Ignore rule was not found: " + name);
            }

            response.Rules.AddRange(planned);
            response.RuleCount = planned.Count;
            if (request.Apply != true)
            {
                response.Message = "Dry-run only. Pass apply=true to persist the rule change in the document.";
                return response;
            }

            ClashIgnoreRuleStore.Save(document, planned);
            response.Applied = true;
            if (action == "add")
            {
                var clash = document.GetClash();
                foreach (var test in ClashApiCompat.GetClashTests(clash))
                    response.AffectedResultCount += ClashIgnoreRuleStore.ApplyRules(clash.TestsData, test, new[] { request.Rule });
            }
            response.Message = action == "add"
                ? "Ignore rule saved; approved " + response.AffectedResultCount.ToString(CultureInfo.InvariantCulture) + " matching clash result(s)."
                : "Ignore rule removed from the document. Existing Approved results were not reverted.";
            return response;
        }

        public ClashExportPointsResponse ClashExportPoints(Document document, ClashExportPointsRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            request = request ?? new ClashExportPointsRequest();
            if (string.IsNullOrWhiteSpace(request.OutputPath))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "outputPath is required.");
            var outputPath = Path.GetFullPath(Environment.ExpandEnvironmentVariables(request.OutputPath.Trim()));
            var extension = Path.GetExtension(outputPath).ToLowerInvariant();
            if (extension != ".csv" && extension != ".xlsx")
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "outputPath must end with .csv or .xlsx.");
            var gridSizeM = request.GridSizeM.GetValueOrDefault(6);
            if (gridSizeM <= 0 || double.IsNaN(gridSizeM) || double.IsInfinity(gridSizeM))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "gridSizeM must be a finite positive number.");
            foreach (var level in request.Levels ?? new List<ClashExportLevel>())
            {
                if (level == null || string.IsNullOrWhiteSpace(level.Name) || level.ZTo <= level.ZFrom)
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "Each level requires name and zTo > zFrom (meters). ");
            }

            var clash = document.GetClash();
            var tests = ClashApiCompat.GetClashTests(clash).ToList();
            var matchedTests = ResolveClashTests(tests, string.Empty, request.TestNames, request.TestHandles, null, null, true, "testNames or testHandles", "clash_export_points").ToList();
            var includeIgnored = request.IncludeIgnored == true;
            var includeItemPaths = request.IncludeItemPaths == true;
            var response = new ClashExportPointsResponse
            {
                OutputPath = outputPath,
                Format = extension.Substring(1),
                MatchedTestCount = matchedTests.Count,
            };

            if (request.Apply != true)
            {
                var dryRunCount = 0;
                foreach (var test in matchedTests)
                {
                    foreach (var workItem in EnumerateClashReportWorkItems(test, test.DisplayName ?? string.Empty, string.Empty))
                    {
                        if (workItem.Result == null || workItem.Result.Center == null)
                            continue;
                        if (!includeIgnored && ClashWorkflowService.IsIgnoredResult(workItem.Result))
                            continue;
                        dryRunCount++;
                    }
                }
                response.ExportedResultCount = dryRunCount;
                response.Message = "Dry-run only. Pass apply=true to write the coordinate report.";
                return response;
            }

            var origin = request.Origin ?? new Point3Info();
            var angle = request.RotationDeg.GetValueOrDefault(0) * Math.PI / 180.0;
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var directory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            var exportedCount = 0;
            if (extension == ".csv")
            {
                exportedCount = ClashPointExportWriter.WriteCsv(
                    outputPath,
                    EnumerateExportPointRows(tests, matchedTests, origin, cos, sin, gridSizeM, request.Levels, includeIgnored, includeItemPaths),
                    includeItemPaths);
            }
            else
            {
                var rows = EnumerateExportPointRows(tests, matchedTests, origin, cos, sin, gridSizeM, request.Levels, includeIgnored, includeItemPaths).ToList();
                ClashPointExportWriter.WriteXlsx(outputPath, rows, includeItemPaths);
                exportedCount = rows.Count;
            }

            response.ExportedResultCount = exportedCount;
            response.Applied = true;
            response.FileSizeBytes = new FileInfo(outputPath).Length;
            response.Message = "Exported " + exportedCount.ToString(CultureInfo.InvariantCulture) + " clash point(s).";
            return response;
        }

        private IEnumerable<ClashPointExportRow> EnumerateExportPointRows(
            IList<ClashTest> allTests,
            IList<ClashTest> matchedTests,
            Point3Info origin,
            double cos,
            double sin,
            double gridSizeM,
            IList<ClashExportLevel> levels,
            bool includeIgnored,
            bool includeItemPaths)
        {
            var sourceFileCache = includeItemPaths ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : null;
            var levelList = levels ?? new List<ClashExportLevel>();
            foreach (var test in matchedTests)
            {
                var testIndex = GetClashTestIndex(allTests, test);
                var resultIndex = 0;
                foreach (var workItem in EnumerateClashReportWorkItems(test, test.DisplayName ?? string.Empty, string.Empty))
                {
                    resultIndex++;
                    if (workItem.Result == null || workItem.Result.Center == null)
                        continue;
                    if (!includeIgnored && ClashWorkflowService.IsIgnoredResult(workItem.Result))
                        continue;

                    var point = workItem.Result.Center;
                    var dxM = DocUnitsToMm(point.X - origin.X) / 1000.0;
                    var dyM = DocUnitsToMm(point.Y - origin.Y) / 1000.0;
                    var localX = cos * dxM + sin * dyM;
                    var localY = -sin * dxM + cos * dyM;
                    var elevation = DocUnitsToMm(point.Z - origin.Z) / 1000.0;
                    var levelName = string.Empty;
                    for (var i = 0; i < levelList.Count; i++)
                    {
                        var level = levelList[i];
                        if (level != null && elevation >= level.ZFrom && elevation < level.ZTo)
                        {
                            levelName = level.Name ?? string.Empty;
                            break;
                        }
                    }

                    string itemAPath = null, itemBPath = null, itemARoot = null, itemBRoot = null;
                    if (includeItemPaths)
                    {
                        if (sourceFileCache.Count > 50000)
                            sourceFileCache.Clear();
                        var primaryA = ResolvePrimaryClashItem(workItem.Result.CompositeItem1, workItem.Result.Item1, workItem.Result.Selection1);
                        var primaryB = ResolvePrimaryClashItem(workItem.Result.CompositeItem2, workItem.Result.Item2, workItem.Result.Selection2);
                        string sfA, sfB;
                        PopulateClashSideContext(primaryA, sourceFileCache, out itemAPath, out itemARoot, out sfA);
                        PopulateClashSideContext(primaryB, sourceFileCache, out itemBPath, out itemBRoot, out sfB);
                    }

                    yield return new ClashPointExportRow
                    {
                        TestName = workItem.TestName ?? string.Empty,
                        GroupPath = workItem.GroupPath ?? string.Empty,
                        Status = workItem.Status ?? string.Empty,
                        DisciplinePair = workItem.TestName ?? string.Empty,
                        ResultHandle = BuildClashResultHandle(testIndex, resultIndex),
                        DistanceMm = Math.Round(DocUnitsToMm(workItem.Result.Distance), 3),
                        GlobalX = point.X,
                        GlobalY = point.Y,
                        GlobalZ = point.Z,
                        LocalXM = localX,
                        LocalYM = localY,
                        ElevationM = elevation,
                        Level = levelName,
                        GridCell = BuildGridCell(localX, localY, gridSizeM),
                        ItemA = FirstOrEmpty(GetClashItemNames(workItem.Result.Selection1, workItem.Result.Item1, 1)),
                        ItemB = FirstOrEmpty(GetClashItemNames(workItem.Result.Selection2, workItem.Result.Item2, 1)),
                        ItemAPath = itemAPath,
                        ItemBPath = itemBPath,
                        ItemARoot = itemARoot,
                        ItemBRoot = itemBRoot,
                    };
                }
            }
        }

        private static ClashManageTestsResponse ClashManageRenameBatch(
            Document document,
            DocumentClashTests testsData,
            IList<ClashTest> tests,
            ClashManageTestsRequest request,
            bool apply)
        {
            var renames = (request.Renames ?? new List<ClashTestRenameRequest>()).Where(item => item != null).ToList();
            if (renames.Count == 0)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "rename_batch requires a non-empty renames list.");

            var duplicateHandles = renames
                .Where(item => !string.IsNullOrWhiteSpace(item.TestHandle))
                .GroupBy(item => item.TestHandle.Trim(), StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicateHandles != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "rename_batch contains duplicate testHandle: " + duplicateHandles.Key);

            var duplicateNames = renames
                .Where(item => !string.IsNullOrWhiteSpace(item.NewName))
                .GroupBy(item => item.NewName.Trim(), StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicateNames != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "rename_batch contains duplicate newName: " + duplicateNames.Key);

            var response = new ClashManageTestsResponse
            {
                Applied = apply,
                Operation = "rename_batch",
                RequestedTestName = "rename_batch:" + renames.Count.ToString(CultureInfo.InvariantCulture),
                MatchedTestCount = renames.Count,
            };
            var targets = new List<Tuple<ClashTest, string, ClashTestOperationResult>>();
            foreach (var rename in renames)
            {
                int testIndex;
                var test = ResolveRequiredClashTestHandle(tests, rename.TestHandle, out testIndex);
                if (string.IsNullOrWhiteSpace(rename.NewName))
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "rename_batch newName is required for " + rename.TestHandle + ".");
                var item = new ClashTestOperationResult
                {
                    TestIndex = testIndex,
                    Handle = BuildClashTestHandle(testIndex),
                    TestHandle = BuildClashTestHandle(testIndex),
                    Name = test.DisplayName ?? string.Empty,
                    NewName = rename.NewName.Trim(),
                    Operation = "rename_batch",
                    Applied = false,
                    Status = apply ? "pending" : "planned",
                };
                response.Tests.Add(item);
                targets.Add(Tuple.Create(test, rename.NewName.Trim(), item));
            }

            if (!apply)
            {
                response.Message = "Dry-run only. Pass apply=true to rename all validated tests.";
                return response;
            }

            using (var transaction = document.BeginTransaction("NavisHelper MCP Clash Batch Rename"))
            {
                foreach (var target in targets)
                {
                    testsData.TestsEditDisplayName(target.Item1, target.Item2);
                    target.Item3.Status = "applied";
                    target.Item3.Applied = true;
                    response.AffectedTestCount++;
                }
                transaction.Commit();
            }
            response.Message = "Renamed " + response.AffectedTestCount.ToString(CultureInfo.InvariantCulture) + " Clash Detective test(s).";
            return response;
        }

        private static void ValidateIgnoreRule(ClashIgnoreRule rule)
        {
            string error;
            if (!ClashIgnoreRulePayloadRules.TryValidateRule(rule, out error))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, error);
        }

        private static string BuildGridCell(double localX, double localY, double gridSizeM)
        {
            var x = (int)Math.Floor(localX / gridSizeM);
            var y = (int)Math.Floor(localY / gridSizeM);
            var column = x < 0 ? "X" + x.ToString(CultureInfo.InvariantCulture) : ToSpreadsheetColumn(x + 1);
            var row = y < 0 ? "Y" + y.ToString(CultureInfo.InvariantCulture) : (y + 1).ToString(CultureInfo.InvariantCulture);
            return column + "-" + row;
        }

        private static string ToSpreadsheetColumn(int index)
        {
            var result = string.Empty;
            while (index > 0)
            {
                index--;
                result = (char)('A' + index % 26) + result;
                index /= 26;
            }
            return result;
        }

        private static ClashTest ResolveRequiredClashTestHandle(IList<ClashTest> tests, string handle, out int testIndex)
        {
            if (!TryParseClashTestHandle(handle, out testIndex) || testIndex < 1 || testIndex > (tests == null ? 0 : tests.Count))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "Clash test was not found for handle: " + (handle ?? string.Empty));
            return tests[testIndex - 1];
        }

        private static List<string> NormalizeRequiredHandles(IEnumerable<string> handles, string parameterName)
        {
            var values = (handles ?? Enumerable.Empty<string>())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (values.Count == 0)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, parameterName + " must contain at least one handle.");
            return values;
        }

        private static List<IndexedClashResult> BuildIndexedClashResults(ClashTest test, int testIndex)
        {
            var result = new List<IndexedClashResult>();
            var index = 0;
            foreach (var workItem in EnumerateClashReportWorkItems(test, test == null ? string.Empty : test.DisplayName ?? string.Empty, string.Empty))
            {
                index++;
                result.Add(new IndexedClashResult
                {
                    Index = index,
                    Handle = BuildClashResultHandle(testIndex, index),
                    Result = workItem.Result,
                    GroupPath = workItem.GroupPath,
                });
            }
            return result;
        }

        private static ClashResultNameSelection ResolveClashResultNames(IList<IndexedClashResult> indexedResults, IEnumerable<string> requestedNames)
        {
            return ClashResultNameSelector.Resolve(
                indexedResults.Select(item => item.Result == null ? string.Empty : item.Result.DisplayName).ToList(),
                requestedNames);
        }

        private static Dictionary<string, string> BuildClashGroupHandleMap(ClashTest test, int testIndex)
        {
            return BuildIndexedClashGroups(test, testIndex)
                .GroupBy(item => item.Path ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().Handle, StringComparer.OrdinalIgnoreCase);
        }

        private static List<IndexedClashGroup> BuildIndexedClashGroups(ClashTest test, int testIndex)
        {
            var groups = new List<IndexedClashGroup>();
            var index = 0;
            AddIndexedClashGroups(test, string.Empty, testIndex, groups, ref index);
            return groups;
        }

        private static void AddIndexedClashGroups(GroupItem parent, string parentPath, int testIndex, ICollection<IndexedClashGroup> groups, ref int index)
        {
            if (parent == null || parent.Children == null)
                return;
            foreach (SavedItem child in parent.Children)
            {
                var group = child as ClashResultGroup;
                if (group == null)
                    continue;
                index++;
                var path = string.IsNullOrEmpty(parentPath) ? group.DisplayName ?? string.Empty : parentPath + " / " + (group.DisplayName ?? string.Empty);
                groups.Add(new IndexedClashGroup
                {
                    Index = index,
                    Handle = BuildClashGroupHandle(testIndex, index),
                    Group = group,
                    Path = path,
                });
                AddIndexedClashGroups(group, path, testIndex, groups, ref index);
            }
        }

        private static string BuildClashGroupHandle(int testIndex, int groupIndex)
        {
            return ClashHandleHelper.BuildGroupHandle(testIndex, groupIndex);
        }

        private static bool TryParseClashGroupHandle(string handle, out int testIndex, out int groupIndex)
        {
            return ClashHandleHelper.TryParseGroupHandle(handle, out testIndex, out groupIndex);
        }

        private static string FindClashGroupHandle(ClashTest test, int testIndex, ClashResultGroup target)
        {
            var targetGuid = target == null ? Guid.Empty : target.Guid;
            var match = BuildIndexedClashGroups(test, testIndex).FirstOrDefault(item =>
                object.ReferenceEquals(item.Group, target) || (targetGuid != Guid.Empty && item.Group.Guid == targetGuid));
            return match == null ? string.Empty : match.Handle;
        }

        private static List<ClashResult> ResolveClashStatusTargets(IList<ClashTest> tests, ClashSetStatusRequest request, string scope)
        {
            var targets = new List<ClashResult>();
            if (scope == "test")
            {
                var handles = new List<string>();
                if (!string.IsNullOrWhiteSpace(request.TestHandle))
                    handles.Add(request.TestHandle);
                handles.AddRange(request.TestHandles ?? new List<string>());
                foreach (var handle in NormalizeRequiredHandles(handles, "testHandles"))
                {
                    int testIndex;
                    var test = ResolveRequiredClashTestHandle(tests, handle, out testIndex);
                    targets.AddRange(ClashWorkflowService.EnumerateResults(test));
                }
                return targets.Distinct().ToList();
            }

            int selectedTestIndex;
            var selectedTest = ResolveRequiredClashTestHandle(tests, request.TestHandle, out selectedTestIndex);
            if (scope == "results")
            {
                var indexedResults = BuildIndexedClashResults(selectedTest, selectedTestIndex);
                var map = indexedResults.ToDictionary(item => item.Handle, item => item.Result, StringComparer.OrdinalIgnoreCase);
                var requestedHandles = ClashResultNameSelector.NormalizeNames(request.ResultHandles);
                var requestedNames = ClashResultNameSelector.NormalizeNames(request.ResultNames);
                if (requestedHandles.Count == 0 && requestedNames.Count == 0)
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "scope=results requires resultHandles or resultNames.");
                var nameSelection = ResolveClashResultNames(indexedResults, requestedNames);
                if (!nameSelection.IsComplete)
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, ClashResultNameSelector.DescribeProblems(nameSelection));
                targets.AddRange(nameSelection.Positions.Select(position => indexedResults[position].Result));
                foreach (var handle in requestedHandles)
                {
                    int handleTestIndex;
                    int ignoredResultIndex;
                    if (!ClashHandleHelper.TryParseResultHandle(handle, out handleTestIndex, out ignoredResultIndex) || handleTestIndex != selectedTestIndex)
                        throw new AgentCommandException(ErrorCodes.SchemaViolation, "Result handle does not belong to " + request.TestHandle + ": " + handle);
                    ClashResult result;
                    if (!map.TryGetValue(handle, out result))
                        throw new AgentCommandException(ErrorCodes.SchemaViolation, "Clash result was not found: " + handle);
                    targets.Add(result);
                }
                return targets.Distinct().ToList();
            }

            var groups = BuildIndexedClashGroups(selectedTest, selectedTestIndex).ToDictionary(item => item.Handle, item => item.Group, StringComparer.OrdinalIgnoreCase);
            foreach (var handle in NormalizeRequiredHandles(request.GroupHandles, "groupHandles"))
            {
                int handleTestIndex;
                int ignoredGroupIndex;
                if (!TryParseClashGroupHandle(handle, out handleTestIndex, out ignoredGroupIndex) || handleTestIndex != selectedTestIndex)
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "Group handle does not belong to " + request.TestHandle + ": " + handle);
                ClashResultGroup group;
                if (!groups.TryGetValue(handle, out group))
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "Clash group was not found: " + handle);
                targets.AddRange(ClashWorkflowService.EnumerateResults(group));
            }
            return targets.Distinct().ToList();
        }

        private static string FormatProximityGroupName(string template, int index, ClashClusterSummary summary)
        {
            var value = template ?? string.Empty;
            value = Regex.Replace(value, @"\{index(?::D(?<width>\d+))?\}", match =>
            {
                int width;
                return int.TryParse(match.Groups["width"].Value, out width)
                    ? index.ToString("D" + width.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)
                    : index.ToString(CultureInfo.InvariantCulture);
            }, RegexOptions.IgnoreCase);
            value = value.Replace("{count}", summary.ClashCount.ToString(CultureInfo.InvariantCulture));
            value = value.Replace("{x}", summary.Centroid == null ? string.Empty : summary.Centroid.X.ToString("0.##", CultureInfo.InvariantCulture));
            value = value.Replace("{y}", summary.Centroid == null ? string.Empty : summary.Centroid.Y.ToString("0.##", CultureInfo.InvariantCulture));
            value = value.Replace("{z}", summary.Centroid == null ? string.Empty : summary.Centroid.Z.ToString("0.##", CultureInfo.InvariantCulture));
            value = value.Replace("{ownerA}", summary.DisplayNameA ?? string.Empty);
            value = value.Replace("{ownerB}", summary.DisplayNameB ?? string.Empty);
            return value.Trim();
        }

        private static bool IsFullClashVerbosity(string verbosity)
        {
            var value = string.IsNullOrWhiteSpace(verbosity) ? "compact" : verbosity.Trim().ToLowerInvariant();
            if (value != "compact" && value != "full")
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "verbosity must be compact or full.");
            return value == "full";
        }

        private static void CompactClashPreviewRows(IEnumerable<ClashClusterPreviewRow> rows)
        {
            foreach (var row in rows ?? Enumerable.Empty<ClashClusterPreviewRow>())
            {
                if (row == null)
                    continue;
                row.Item1Path = string.Empty;
                row.Item2Path = string.Empty;
            }
        }

        private sealed class IndexedClashResult
        {
            public int Index;
            public string Handle;
            public ClashResult Result;
            public string GroupPath;
        }

        private sealed class IndexedClashGroup
        {
            public int Index;
            public string Handle;
            public ClashResultGroup Group;
            public string Path;
        }

        private sealed class IndexedClashGroupComparer : IEqualityComparer<IndexedClashGroup>
        {
            public static readonly IndexedClashGroupComparer Instance = new IndexedClashGroupComparer();
            public bool Equals(IndexedClashGroup x, IndexedClashGroup y)
            {
                return x != null && y != null && object.ReferenceEquals(x.Group, y.Group);
            }
            public int GetHashCode(IndexedClashGroup obj)
            {
                return obj == null || obj.Group == null ? 0 : obj.Group.GetHashCode();
            }
        }
    }
}
