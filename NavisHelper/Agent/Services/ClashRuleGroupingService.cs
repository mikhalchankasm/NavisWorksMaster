using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using NavisHelper.Agent.Contracts;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    /// <summary>
    /// Rule-based Clash Detective grouping and auto-status service (#558).
    /// Executes multi-tier proximity/shared-element/compact-element grouping, name
    /// normalization, template naming, deterministic sorting, and name-mask status/comment
    /// updates in a single Navisworks transaction.
    /// </summary>
    internal sealed class ClashRuleGroupingService
    {
        public ClashGroupByRulesResponse Execute(Document document, ClashGroupByRulesRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));

            request = request ?? new ClashGroupByRulesRequest();
            var validationError = ClashRuleGroupingEngine.ValidateRequest(request);
            if (validationError != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, validationError);

            var apply = request.Apply == true;
            var includeIgnored = request.IncludeIgnored == true;
            var ungroupedOnly = request.UngroupedOnly.GetValueOrDefault(true);
            var maxResults = Clamp(request.MaxResults.GetValueOrDefault(ClashRuleGroupingEngine.DefaultMaxResults), 1, ClashRuleGroupingEngine.MaxMaxResults);
            var previewLimit = Clamp(request.PreviewLimit.GetValueOrDefault(ClashRuleGroupingEngine.DefaultPreviewLimit), 0, ClashRuleGroupingEngine.MaxPreviewLimit);

            var statusPlan = ClashStatusFilterHelper.Normalize(request.StatusFilters, request.IncludeAllStatuses == true, true);
            var clashDoc = document.GetClash();
            if (clashDoc == null)
                throw new AgentCommandException(ErrorCodes.CommandFailed, "Clash Detective is not available in this Navisworks session.");

            var allTests = ClashApiCompat.GetClashTests(clashDoc).ToList();
            var matchedTests = ResolveTargetTests(allTests, request.TestName, request.TestNames);

            var response = new ClashGroupByRulesResponse
            {
                Apply = apply,
                Applied = false,
                MatchedTestCount = matchedTests.Count,
            };
            if (statusPlan.ShouldWarnIncludeAllOverrides)
                response.Warnings.Add("includeAllStatuses=true overrides the provided statusFilters.");

            var perTestPlans = new List<Tuple<ClashTest, List<ClashResult>, ClashRuleTestPlan>>();
            var totalExamined = 0;
            var totalPlannedGroups = 0;
            var docToMm = UnitConversion.ScaleFactor(document.Units, Units.Millimeters);

            using (var failures = new CatchFailureSummary("Clash rule grouping path cleanup", "Clash"))
            {
                foreach (var test in matchedTests)
                {
                    if (totalExamined >= maxResults)
                    {
                        response.ResultsTruncated = true;
                        break;
                    }

                    var testName = test.DisplayName ?? string.Empty;
                    var rows = new List<ClashRuleInputRow>();
                    var resultObjects = new List<ClashResult>();

                    CollectTestRows(
                        test.Children,
                        testName,
                        string.Empty,
                        docToMm,
                        ungroupedOnly,
                        includeIgnored,
                        statusPlan.IncludeAllStatuses,
                        statusPlan.StatusFilters,
                        maxResults,
                        ref totalExamined,
                        response,
                        rows,
                        resultObjects,
                        failures);

                    if (rows.Count == 0)
                        continue;

                    var testPlan = ClashRuleGroupingEngine.PlanForTest(testName, rows, request, planned =>
                        ClashGroupMutationService.GroupNamesOutsidePlan(test, planned.Select(index => resultObjects[index])));
                    response.SingletonsSkippedCount += testPlan.SingletonsSkippedCount;
                    response.StatusRuleHitCount += testPlan.StatusAssignments.Count;
                    response.DeduplicatedCount += testPlan.DeduplicatedCount;
                    response.ExcludedByNameCount += testPlan.ExcludedByNameCount;
                    totalPlannedGroups += testPlan.Groups.Count;
                    perTestPlans.Add(Tuple.Create(test, resultObjects, testPlan));
                }
            }

            response.ExaminedResultCount = totalExamined;
            response.PlannedGroupCount = totalPlannedGroups;

            var previewed = 0;
            foreach (var entry in perTestPlans)
            {
                var resultObjects = entry.Item2;
                var testPlan = entry.Item3;
                foreach (var g in testPlan.Groups)
                {
                    response.GroupedResultCount += g.RowIndices.Count;
                    if (previewed < previewLimit)
                    {
                        previewed++;
                        response.Groups.Add(new ClashRulePlannedGroup
                        {
                            Index = g.SequenceIndex,
                            TestName = g.TestName,
                            GroupName = g.GroupName,
                            ClashCount = g.RowIndices.Count,
                            MaxDepthMm = g.MaxDepthMm,
                            PrimaryItem1 = g.PrimaryItem1,
                            PrimaryItem2 = g.PrimaryItem2,
                            Centroid = g.Centroid,
                            StatusRuleHitCount = g.StatusRuleHitCount,
                            SampleResultNames = g.RowIndices
                                .Take(5)
                                .Select(idx => resultObjects[idx].DisplayName ?? string.Empty)
                                .ToList(),
                        });
                    }
                    else
                    {
                        response.GroupsTruncated = true;
                    }
                }
            }

            if (!apply)
            {
                response.Message = "Dry-run only. Pass apply=true to create groups and apply status rules.";
                return response;
            }

            var testsData = clashDoc.TestsData;
            if (testsData == null)
                throw new AgentCommandException(ErrorCodes.CommandFailed, "Clash Detective TestsData is not available.");

            using (var transaction = document.BeginTransaction("NavisHelper: Clash Group By Rules"))
            {
                foreach (var entry in perTestPlans)
                {
                    var test = entry.Item1;
                    var resultObjects = entry.Item2;
                    var testPlan = entry.Item3;

                    // Insert groups in reverse sorted order at index 0 so final top-down tree order
                    // matches the requested sort order (0001, 0002, ...).
                    for (var i = testPlan.Groups.Count - 1; i >= 0; i--)
                    {
                        var groupPlan = testPlan.Groups[i];
                        var group = ClashGroupMutationService.FindOrCreateGroup(testsData, test, groupPlan.GroupName);
                        response.CreatedGroupCount++;
                        var targets = groupPlan.RowIndices.Select(idx => resultObjects[idx]).ToList();
                        response.MovedResultCount += ClashGroupMutationService.RebuildGroup(testsData, test, group, targets);
                    }

                    foreach (var assignment in testPlan.StatusAssignments)
                    {
                        var targetResult = resultObjects[assignment.RowIndex];
                        ClashResultStatus parsedStatus;
                        if (!string.IsNullOrWhiteSpace(assignment.Status) &&
                            Enum.TryParse(assignment.Status, true, out parsedStatus))
                        {
                            ClashWorkflowService.ApplyResultUpdates(
                                testsData,
                                new[] { targetResult },
                                parsedStatus,
                                assignment.AssignedTo,
                                assignment.Comment);
                            response.StatusUpdatedCount++;
                        }
                        else if (!string.IsNullOrWhiteSpace(assignment.AssignedTo) || !string.IsNullOrWhiteSpace(assignment.Comment))
                        {
                            ClashWorkflowService.ApplyMetadata(
                                testsData,
                                new[] { targetResult },
                                assignment.AssignedTo,
                                assignment.Comment);
                            response.StatusUpdatedCount++;
                        }
                    }
                }

                transaction.Commit();
            }

            response.Applied = true;
            response.Message = "Created/updated " + response.CreatedGroupCount.ToString(CultureInfo.InvariantCulture) +
                               " group(s), moved " + response.MovedResultCount.ToString(CultureInfo.InvariantCulture) +
                               " clash(es), updated " + response.StatusUpdatedCount.ToString(CultureInfo.InvariantCulture) +
                               " status/comment item(s).";
            return response;
        }

        private static List<ClashTest> ResolveTargetTests(IList<ClashTest> allTests, string testName, IList<string> testNames)
        {
            var requestedNames = new List<string>();
            if (!string.IsNullOrWhiteSpace(testName))
                requestedNames.Add(testName.Trim());
            if (testNames != null)
            {
                foreach (var n in testNames)
                {
                    if (!string.IsNullOrWhiteSpace(n))
                        requestedNames.Add(n.Trim());
                }
            }

            if (requestedNames.Count == 0)
                return allTests.ToList();

            var matched = new List<ClashTest>();
            var seen = new HashSet<ClashTest>();
            foreach (var name in requestedNames)
            {
                var exact = allTests.Where(t => string.Equals(t.DisplayName, name, StringComparison.OrdinalIgnoreCase)).ToList();
                var picks = exact.Count > 0
                    ? exact
                    : allTests.Where(t => (t.DisplayName ?? string.Empty).IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                if (picks.Count == 0)
                    throw new AgentCommandException(ErrorCodes.CommandFailed, "Clash test was not found: " + name);
                foreach (var t in picks)
                {
                    if (seen.Add(t))
                        matched.Add(t);
                }
            }
            return matched;
        }

        private static void CollectTestRows(
            IEnumerable<SavedItem> children,
            string testName,
            string groupPath,
            double docToMm,
            bool ungroupedOnly,
            bool includeIgnored,
            bool includeAllStatuses,
            IList<string> statusFilters,
            int maxResults,
            ref int totalExamined,
            ClashGroupByRulesResponse response,
            List<ClashRuleInputRow> rows,
            List<ClashResult> resultObjects,
            CatchFailureSummary failures)
        {
            if (children == null)
                return;

            foreach (var child in children)
            {
                if (totalExamined >= maxResults)
                {
                    response.ResultsTruncated = true;
                    return;
                }

                var result = child as ClashResult;
                if (result != null)
                {
                    if (ungroupedOnly && !string.IsNullOrEmpty(groupPath))
                        continue;
                    if (!includeIgnored && ClashWorkflowService.IsIgnoredResult(result))
                        continue;

                    var statusName = result.Status.ToString();
                    if (!includeAllStatuses && statusFilters != null && statusFilters.Count > 0 &&
                        !statusFilters.Any(f => string.Equals(f, statusName, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    totalExamined++;
                    var rowIndex = rows.Count;
                    var item1 = ResolveSideItem(result.CompositeItem1, result.Item1, result.Selection1);
                    var item2 = ResolveSideItem(result.CompositeItem2, result.Item2, result.Selection2);

                    double? xMm = null, yMm = null, zMm = null;
                    if (result.Center != null)
                    {
                        xMm = result.Center.X * docToMm;
                        yMm = result.Center.Y * docToMm;
                        zMm = result.Center.Z * docToMm;
                    }

                    double? distanceMm = null;
                    try
                    {
                        var dist = result.Distance;
                        if (!double.IsNaN(dist) && !double.IsInfinity(dist))
                            distanceMm = dist * docToMm;
                    }
                    catch (Exception ex)
                    {
                        failures.Record(ex);
                    }

                    rows.Add(new ClashRuleInputRow
                    {
                        Index = rowIndex,
                        TestName = testName,
                        ResultName = result.DisplayName ?? string.Empty,
                        Status = statusName,
                        GroupPath = groupPath,
                        Item1Name = GetItemDisplayName(item1),
                        Item2Name = GetItemDisplayName(item2),
                        Item1Path = BuildPathAndDisposeParents(item1, failures),
                        Item2Path = BuildPathAndDisposeParents(item2, failures),
                        XMm = xMm,
                        YMm = yMm,
                        ZMm = zMm,
                        DistanceMm = distanceMm,
                    });
                    resultObjects.Add(result);
                    continue;
                }

                var group = child as GroupItem;
                if (group == null)
                    continue;
                if (ungroupedOnly)
                    continue;

                var nextPath = string.IsNullOrEmpty(groupPath)
                    ? (group.DisplayName ?? string.Empty)
                    : groupPath + " / " + (group.DisplayName ?? string.Empty);
                CollectTestRows(
                    group.Children, testName, nextPath, docToMm, ungroupedOnly, includeIgnored,
                    includeAllStatuses, statusFilters, maxResults, ref totalExamined,
                    response, rows, resultObjects, failures);
            }
        }

        private static ModelItem ResolveSideItem(ModelItem composite, ModelItem direct, ModelItemCollection selection)
        {
            if (composite != null)
                return composite;
            if (direct != null)
                return direct;
            if (selection != null)
            {
                foreach (ModelItem item in selection)
                {
                    if (item != null)
                        return item;
                }
            }
            return null;
        }

        private static string GetItemDisplayName(ModelItem item)
        {
            if (item == null)
                return string.Empty;
            return string.IsNullOrWhiteSpace(item.DisplayName)
                ? (item.ClassDisplayName ?? string.Empty)
                : item.DisplayName;
        }

        private static string BuildPathAndDisposeParents(ModelItem item, CatchFailureSummary failures)
        {
            if (item == null)
                return string.Empty;
            var chain = new List<ModelItem>();
            try
            {
                var current = item;
                while (current != null)
                {
                    chain.Add(current);
                    current = current.Parent;
                }

                var segments = new string[chain.Count];
                for (var i = 0; i < chain.Count; i++)
                    segments[chain.Count - 1 - i] = GetItemDisplayName(chain[i]);
                return string.Join(" / ", segments);
            }
            finally
            {
                for (var i = 1; i < chain.Count; i++)
                {
                    try { chain[i].Dispose(); }
                    catch (Exception ex) { failures.Record(ex); }
                }
            }
        }

        private static int Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            return value > max ? max : value;
        }
    }
}
