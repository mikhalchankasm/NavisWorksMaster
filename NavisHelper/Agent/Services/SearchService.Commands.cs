using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Session;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    internal sealed partial class SearchService
    {
        public void InvalidateRootSearchIndex()
        {
            lock (_rootSearchIndexLock)
            {
                _rootSearchIndex = null;
            }
        }

        public FindItemsResponse FindItems(Document document, FindItemsRequest request, MatchSessionStore sessionStore, int requestTimeoutMs = 0)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            if (sessionStore == null)
                throw new ArgumentNullException(nameof(sessionStore));

            var maxSecondsError = FindItemsBroadQueryPolicy.ValidateMaxSeconds(request.MaxSeconds);
            if (maxSecondsError != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, maxSecondsError);
            var boundingBoxError = FindItemsBoundingBoxes.Describe(request);
            if (boundingBoxError != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, boundingBoxError);

            using (request.MaxSeconds.HasValue ? HostRequestDeadline.BeginWithCap(request.MaxSeconds.Value * 1000L) : null)
            {
                var response = FindItemsCore(document, request, sessionStore, requestTimeoutMs);
                if (request.IncludeBoundingBox == true)
                    FindItemsBoundingBoxes.Fill(response, handle => ReadCombinedBox(sessionStore, handle),
                        () => HostRequestDeadline.Current?.ShouldStop == true);
                return response;
            }
        }

        private static BoundingBoxInfo ReadCombinedBox(MatchSessionStore sessionStore, string handle)
        {
            IList<ModelItem> items;
            if (!sessionStore.TryGet(handle, out items) || items == null || items.Count == 0)
                return null;
            using (var collection = new ModelItemCollection())
            {
                foreach (var item in items)
                {
                    if (HostRequestDeadline.Current?.ShouldStop == true)
                        return null;
                    collection.Add(item);
                }
                if (HostRequestDeadline.Current?.ShouldStop == true)
                    return null;
                using (var box = collection.BoundingBox())
                    return box == null || box.IsEmpty ? null : DocumentCommandService.ToBoundingBoxInfo(box);
            }
        }

        private FindItemsResponse FindItemsCore(Document document, FindItemsRequest request, MatchSessionStore sessionStore, int requestTimeoutMs)
        {
            var handlePerCondition = request.HandlePerCondition.GetValueOrDefault(false);
            var rawSearch = request.Searches == null ? null : request.Searches.FirstOrDefault();
            var conditionHandleError = FindItemsConditionHandles.Describe(handlePerCondition,
                request.Searches == null ? 0 : request.Searches.Count, rawSearch?.CombineOperator,
                rawSearch?.Conditions?.Count ?? 0, request.CountOnly.GetValueOrDefault(false), request.Scope);
            if (conditionHandleError != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, conditionHandleError);
            var previewLimit = ClampPreviewLimit(request.PreviewLimit);
            var searches = NormalizeSearches(request);
            if (handlePerCondition && searches[0].Conditions.Any(condition => !CanEvaluateConditionManually(condition)))
                throw new AgentCommandException(ErrorCodes.SchemaViolation,
                    "handlePerCondition requires conditions that can be evaluated manually.");
            if (searches.Count > MaxQueries)
                throw new AgentCommandException(
                    ErrorCodes.SchemaViolation,
                    "The find_items request exceeds the maximum of one search/query per call. Split batches into separate find_items calls; do not concatenate part files.");

            if (request.Preflight.GetValueOrDefault(false))
                return BuildFindItemsPreflight(document, request, searches.FirstOrDefault());
            var requestStarted = Stopwatch.StartNew();
            var nextSearchDeadlineMs = GetNextSearchDeadlineMilliseconds(requestTimeoutMs);

            var scope = NormalizeFindItemsScope(request.Scope);
            var matchDepth = NormalizeFindItemsMatchDepth(request.MatchDepth);
            var countOnly = request.CountOnly.GetValueOrDefault(false);
            var allowBroadQuery = request.AllowBroadQuery.GetValueOrDefault(false);
            foreach (var candidateSearch in searches)
            {
                var broadQueryError = FindItemsBroadQueryPolicy.DescribeBroadQueryError(candidateSearch, countOnly, allowBroadQuery);
                if (broadQueryError != null)
                    throw new AgentCommandException(ErrorCodes.TooHeavy, broadQueryError);
            }
            var primarySearch = searches.FirstOrDefault();
            var primaryConditionCount = primarySearch?.Conditions?.Count ?? 0;
            var primaryOrBranchCount = primarySearch?.Conditions == null || primarySearch.Conditions.Count == 0
                ? 0
                : FindItemsConditionGroups.Split(primarySearch.Conditions).Count;
            var hasUniformDefaultItemNameEquals = CanUseSinglePassOrEqualsFastPath(primarySearch);
            var wholeModelOrLimitError = FindItemsOrExecutionPolicy.DescribeWholeModelOrLimitError(
                scope, primarySearch?.CombineOperator, primaryConditionCount, primaryOrBranchCount, hasUniformDefaultItemNameEquals);
            if (wholeModelOrLimitError != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, wholeModelOrLimitError);
            var useSinglePassOrTraversal = FindItemsOrExecutionPolicy.ShouldUseSinglePassWholeModelTraversal(
                scope, primarySearch?.CombineOperator, primaryConditionCount, primaryOrBranchCount, hasUniformDefaultItemNameEquals);
            var wholeModelOrWarning = FindItemsOrExecutionPolicy.BuildWholeModelOrWarning(
                scope, primarySearch?.CombineOperator, primaryConditionCount, primaryOrBranchCount, useSinglePassOrTraversal);

            if (scope != FindItemsScopes.WholeModel ||
                matchDepth != FindItemsMatchDepths.All ||
                useSinglePassOrTraversal ||
                request.MaxSeconds.HasValue ||
                searches.Any(RequiresLiteralAnchorTraversal))
            {
                if (searches.Count != 1)
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "Scoped/countOnly find_items requires exactly one query/search.");
                if (handlePerCondition || !string.IsNullOrEmpty(wholeModelOrWarning))
                {
                    var scopedResponse = ExecuteScopedFindItems(document, request, searches[0], previewLimit, sessionStore);
                    if (!string.IsNullOrEmpty(wholeModelOrWarning))
                        scopedResponse.Warnings.Add(wholeModelOrWarning);
                    if (handlePerCondition)
                        AddConditionHandles(scopedResponse, searches[0], sessionStore);
                    return scopedResponse;
                }
                return ExecuteScopedFindItems(document, request, searches[0], previewLimit, sessionStore);
            }

            var response = new FindItemsResponse
            {
                Scope = scope,
                MatchDepth = matchDepth,
                CountOnly = countOnly,
            };
            if (!string.IsNullOrEmpty(wholeModelOrWarning))
                response.Warnings.Add(wholeModelOrWarning);

            var anyMatchHasChildren = false;
            var countOnlyMatches = new List<ModelItem>();
            foreach (var search in searches)
            {
                var deadline = HostRequestDeadline.Current;
                if (deadline != null && deadline.IsCancelled)
                    throw new AgentCommandException(ErrorCodes.OperationCancelled, "find_items was cancelled before starting the next search.");
                EnsureCanStartNextSearch(requestStarted, nextSearchDeadlineMs);

                bool searchMatchHasChildren;
                List<ModelItem> searchMatches;
                var result = FindSingle(
                    document, search, previewLimit, sessionStore, countOnly,
                    out searchMatchHasChildren, out searchMatches);
                if (deadline != null && deadline.IsCancelled)
                    throw new AgentCommandException(ErrorCodes.OperationCancelled, "find_items was cancelled.");
                anyMatchHasChildren |= searchMatchHasChildren;
                if (countOnly && searchMatches != null)
                    countOnlyMatches.AddRange(searchMatches);
                response.Results.Add(result);

                if (string.Equals(result.Status, FindItemStatuses.Matched, StringComparison.OrdinalIgnoreCase))
                {
                    response.Summary.MatchedQueries++;
                }
                else if (string.Equals(result.Status, FindItemStatuses.Ambiguous, StringComparison.OrdinalIgnoreCase))
                {
                    response.Summary.AmbiguousQueries++;
                }
                else if (string.Equals(result.Status, FindItemStatuses.QueryTooAmbiguous, StringComparison.OrdinalIgnoreCase))
                {
                    response.Summary.QueryTooAmbiguousQueries++;
                }
                else
                {
                    response.Summary.NotFoundQueries++;
                }

                // countOnly registers no match, so the count comes from the items
                // themselves rather than from a handle's ItemCount.
                response.Summary.TotalItemsInMatches += countOnly
                    ? (searchMatches == null ? 0 : searchMatches.Count)
                    : result.Matches.Sum(m => m.ItemCount);
            }

            response.MatchedItemCount = response.Summary.TotalItemsInMatches;

            if (countOnly)
                AddWholeModelCountOnlyStatistics(response, searches, countOnlyMatches);

            // This branch is the pruned native search. Say so whenever pruning
            // could have discarded nested matches, so whole-model and scoped
            // matchDepth=all never disagree silently.
            var pruningWarning = FindItemsNativeSearchPolicy.BuildPrunedWholeModelWarning(anyMatchHasChildren);
            if (!string.IsNullOrEmpty(pruningWarning))
                response.Warnings.Add(pruningWarning);

            if (handlePerCondition)
                AddConditionHandles(response, searches[0], sessionStore);
            return response;
        }

        internal static void AddConditionHandles(FindItemsResponse response, FindItemsSearch search, MatchSessionStore sessionStore)
        {
            var result = response.Results[0];
            IList<ModelItem> items = new List<ModelItem>();
            var wholeMatch = result.Matches.FirstOrDefault();
            if (wholeMatch != null && !sessionStore.TryGet(wholeMatch.MatchHandle, out items))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "The whole-set match handle is no longer available.");
            var prepared = search.Conditions.Select((condition, index) => new
            {
                Condition = condition, Index = index, Resolved = ResolveProperty(condition),
                Comparison = NormalizeComparison(condition.Operator),
            }).ToList();
            var equalsGroups = prepared.Where(entry => entry.Comparison == FindItemsComparisons.Equal &&
                !entry.Condition.Negate.GetValueOrDefault(false)).GroupBy(entry => (
                    entry.Condition.Category, entry.Condition.Property, entry.Condition.CategoryInternal,
                    entry.Condition.PropertyInternal, entry.Resolved.InheritFromAncestor)).Select(group => new
                    {
                        Resolved = group.First().Resolved,
                        // Typed equality retains the existing numeric/date conversion rules.
                        Typed = group.Where(entry => !entry.Resolved.IsDefaultItemNameTarget &&
                            NormalizeDataType(entry.Condition.DataType) != "string").ToList(),
                        Strings = group.Where(entry => entry.Resolved.IsDefaultItemNameTarget ||
                            NormalizeDataType(entry.Condition.DataType) == "string").GroupBy(entry => (
                                entry.Condition.IgnoreCase, entry.Condition.IgnoreDiacritics, entry.Condition.IgnoreCharWidth))
                            .Select(options => new
                            {
                                Reference = options.First().Condition,
                                Values = options.GroupBy(entry => NormalizeConditionString(entry.Condition.Value, entry.Condition),
                                    options.First().Condition.IgnoreCase.GetValueOrDefault(true) ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
                                    .ToDictionary(values => values.Key, values => values.Select(entry => entry.Index).ToList(),
                                        options.First().Condition.IgnoreCase.GetValueOrDefault(true) ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal),
                            }).ToList(),
                    }).ToList();
            var fallback = prepared.Where(entry => entry.Comparison != FindItemsComparisons.Equal ||
                entry.Condition.Negate.GetValueOrDefault(false)).ToList();
            var perItem = new List<IList<int>>(items.Count);
            long assignedItemCount = 0;
            foreach (var item in items)
            {
                var matching = new List<int>();
                foreach (var group in equalsGroups)
                {
                    string value;
                    DataProperty property = null;
                    bool hasValue;
                    if (group.Resolved.IsDefaultItemNameTarget)
                        hasValue = TryGetDefaultItemNameValue(item, out value);
                    else
                    {
                        property = TryFindProperty(item, group.Resolved);
                        hasValue = property != null;
                        value = group.Strings.Count == 0 ? null : GetPropertyDisplayValue(property);
                    }
                    if (!hasValue) continue;
                    foreach (var index in group.Strings)
                    {
                        List<int> indices;
                        if (index.Values.TryGetValue(NormalizeConditionString(value, index.Reference), out indices))
                            matching.AddRange(indices);
                    }
                    foreach (var entry in group.Typed)
                        if (PropertyValueEquals(property, entry.Condition)) matching.Add(entry.Index);
                }
                foreach (var entry in fallback)
                    if (MatchesManualCondition(item, entry.Condition, entry.Resolved, entry.Comparison))
                        matching.Add(entry.Index);
                // The whole-set handle and every condition handle must fit the store together, or
                // adding the later handles would evict the earlier ones from this same response.
                assignedItemCount += matching.Count;
                if (assignedItemCount > MatchHandleLimits.MaxItems - items.Count)
                    throw new AgentCommandException(ErrorCodes.SchemaViolation,
                        "handlePerCondition matches more than " + MatchHandleLimits.MaxItems.ToString(CultureInfo.InvariantCulture) +
                        " items in all across the conditions and the whole set; narrow the search.");
                perItem.Add(matching);
            }
            int unassigned;
            var groups = FindItemsConditionHandles.Group(search.Conditions.Count, perItem, out unassigned);
            for (var conditionIndex = 0; conditionIndex < groups.Count; conditionIndex++)
            {
                var conditionItems = groups[conditionIndex].Select(index => items[index]).ToList();
                result.ConditionMatches.Add(new FindItemsConditionMatch
                {
                    ConditionIndex = conditionIndex, Value = search.Conditions[conditionIndex].Value,
                    ItemCount = conditionItems.Count,
                    MatchHandle = conditionItems.Count == 0 ? null : sessionStore.Add(conditionItems),
                });
            }
            result.UnassignedItemCount = unassigned;
            if (unassigned > 0)
                response.Warnings.Add("handlePerCondition could not assign " + unassigned.ToString(CultureInfo.InvariantCulture) +
                    " matched items to any condition.");
        }

        /// <summary>
        /// Fills the statistics a countOnly caller asked for, from the native
        /// result: an exact match count, the depth distribution of those matches,
        /// and sample values as they appear in the model.
        ///
        /// scannedItemCount stays 0, because the engine reports matches rather than
        /// how many nodes it walked. The warning says so, so that a zero is not
        /// read as "nothing was scanned". That is the whole trade: this call used to
        /// traverse in order to report a scanned total, and on a model of any size
        /// it exceeded its 45 second budget instead of answering at all.
        /// </summary>
        private static void AddWholeModelCountOnlyStatistics(
            FindItemsResponse response,
            IList<FindItemsSearch> searches,
            IList<ModelItem> matches)
        {
            var search = searches == null || searches.Count == 0 ? null : searches[0];
            var sampleValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in matches ?? new List<ModelItem>())
            {
                if (item == null)
                    continue;

                var depth = GetModelItemDepth(item);
                if (!response.DepthHistogram.ContainsKey(depth))
                    response.DepthHistogram[depth] = 0;
                response.DepthHistogram[depth]++;

                if (search != null && sampleValues.Count < MaxSearchSampleValues)
                {
                    var sample = ReadSearchSampleValue(item, search);
                    if (!string.IsNullOrWhiteSpace(sample))
                        sampleValues.Add(sample);
                }
            }

            response.SampleValuesFromModel = sampleValues.ToList();
            response.Warnings.Add(FindItemsNativeSearchPolicy.WholeModelCountOnlyWarning);
        }

        /// <summary>
        /// Matches below the parent in pre-order, continuing below every match.
        /// </summary>
        private static List<ModelItem> CollectParentScopeMatches(ModelItem parent, FindItemsSearch search, bool directChildrenOnly)
        {
            var started = Stopwatch.StartNew();
            // The manual matcher reads normalized conditions (Operator, IgnoreCase defaults), as the
            // scoped find_items route gets them from NormalizeSearches; raw select_by_search
            // conditions carry `comparison` only, so a wildcard fell back to equals (#459 L3).
            search = NormalizeStructuredSearch(search);
            var prepared = PrepareManualSearch(search);
            var matched = new List<ModelItem>();
            var stack = new Stack<ModelItem>(parent.Children.Cast<ModelItem>().Reverse());
            var scanned = 0;
            var scope = directChildrenOnly ? "direct_children_of" : "descendants_of";
            while (stack.Count > 0)
            {
                if (started.ElapsedMilliseconds > MaxScopedTraversalMilliseconds || scanned >= MaxScopedScannedItems)
                    throw new AgentCommandException(ErrorCodes.SchemaViolation,
                        "select_by_search (scope=" + scope + ") exceeded the traversal budget. Narrow the parent.");
                var item = stack.Pop();
                if (item == null)
                    continue;
                scanned++;
                if (MatchesSearchManually(item, prepared))
                    matched.Add(item);
                if (!directChildrenOnly)
                {
                    foreach (ModelItem child in item.Children.Cast<ModelItem>().Reverse())
                        stack.Push(child);
                }
            }
            return matched;
        }

        public SelectBySearchResponse SelectBySearch(Document document, SelectBySearchRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            request = request ?? new SelectBySearchRequest();

            var scope = string.IsNullOrWhiteSpace(request.Scope)
                ? SelectBySearchScopes.WholeModel
                : request.Scope.Trim().ToLowerInvariant();
            if (scope != SelectBySearchScopes.WholeModel &&
                scope != SelectBySearchScopes.DirectChildrenOf &&
                scope != SelectBySearchScopes.DescendantsOf)
            {
                throw new AgentCommandException(
                    ErrorCodes.SchemaViolation,
                    "scope must be whole_model, direct_children_of, or descendants_of.");
            }

            var conditions = request.Conditions ?? new List<FindItemsCondition>();
            if (conditions.Count == 0)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "conditions must contain at least one search condition.");

            var search = new FindItemsSearch
            {
                Query = "select_by_search",
                CombineOperator = FindItemsCombineOperators.All,
                Conditions = conditions,
            };
            EnsureSearchIsSafeToExecute(search);
            List<ModelItem> matched;
            if (scope == SelectBySearchScopes.WholeModel)
                matched = ExecuteSearch(document, search, Stopwatch.StartNew());
            else
            {
                var parentConditions = request.ParentConditions ?? new List<FindItemsCondition>();
                if (parentConditions.Count == 0)
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "parentConditions are required for parent-scoped selection.");

                var parentSearch = new FindItemsSearch
                {
                    Query = "select_by_search_parent",
                    CombineOperator = FindItemsCombineOperators.All,
                    Conditions = parentConditions,
                };
                EnsureSearchIsSafeToExecute(parentSearch);
                var parents = ExecuteSearch(document, parentSearch, Stopwatch.StartNew());
                if (parents.Count != 1)
                    throw new AgentCommandException(
                        ErrorCodes.SchemaViolation,
                        "parentConditions must resolve to exactly one parent item; resolved " +
                        parents.Count.ToString(CultureInfo.InvariantCulture) + ".");

                var parent = parents[0];
                var directChildrenOnly = scope == SelectBySearchScopes.DirectChildrenOf;
                matched = CollectParentScopeMatches(parent, search, directChildrenOnly);
            }

            var maxMatchedItems = request.MaxMatchedItems.GetValueOrDefault(5000);
            if (maxMatchedItems < 1 || maxMatchedItems > 100000)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "maxMatchedItems must be between 1 and 100000.");
            if (matched.Count > maxMatchedItems)
                throw new AgentCommandException(
                    ErrorCodes.SchemaViolation,
                    "select_by_search matched " + matched.Count.ToString(CultureInfo.InvariantCulture) +
                    " items, exceeding maxMatchedItems=" + maxMatchedItems.ToString(CultureInfo.InvariantCulture) + ".");

            var replace = request.ReplaceSelection.GetValueOrDefault(true);
            var selected = new ModelItemCollection();
            // Dedup by item identity: the display-name path is not unique, so
            // keying on it drops one of two same-named siblings and would select
            // fewer items than find_items reports.
            var selectedItems = new HashSet<ModelItem>();
            if (!replace && document.CurrentSelection.SelectedItems != null)
            {
                foreach (ModelItem item in document.CurrentSelection.SelectedItems)
                {
                    if (item != null && selectedItems.Add(item))
                        selected.Add(item);
                }
            }
            foreach (var item in matched)
            {
                if (item != null && selectedItems.Add(item))
                    selected.Add(item);
            }
            document.CurrentSelection.CopyFrom(selected);

            var previewLimit = ClampPreviewLimit(request.PreviewLimit);
            return new SelectBySearchResponse
            {
                Scope = scope,
                MatchedItemCount = matched.Count,
                SelectedItemCount = selected.Count,
                ReplacedSelection = replace,
                Preview = matched.Take(previewLimit).Select(BuildPreviewItem).ToList(),
            };
        }

        private static List<MatchPreviewItem> BuildRootNameSuggestions(IEnumerable<RootSearchCandidate> candidates, string query, int limit)
        {
            var candidateList = candidates == null ? new List<RootSearchCandidate>() : candidates.Where(candidate => candidate != null).ToList();
            var aliases = RootSearchSuggestionHelper.Rank(query, candidateList.SelectMany(candidate => candidate.Aliases), limit);
            if (aliases.Count == 0) return new List<MatchPreviewItem>();
            var ranks = aliases.Select((alias, index) => new { alias, index }).ToDictionary(item => item.alias, item => item.index, StringComparer.OrdinalIgnoreCase);
            return candidateList.Where(candidate => candidate.Aliases.Any(alias => ranks.ContainsKey(alias)))
                .OrderBy(candidate => candidate.Aliases.Where(alias => ranks.ContainsKey(alias)).Select(alias => ranks[alias]).DefaultIfEmpty(int.MaxValue).Min())
                .ThenBy(candidate => candidate.Path, StringComparer.OrdinalIgnoreCase).Take(limit)
                .Select(BuildRootPreviewItem).ToList();
        }

        private static MatchPreviewItem BuildRootPreviewItem(RootSearchCandidate candidate)
        {
            return new MatchPreviewItem
            {
                DisplayName = candidate.DisplayName,
                Path = candidate.Path,
                SourceFile = candidate.SourceFile,
                Depth = candidate.Depth,
                IsModelFile = candidate.IsModelFile,
            };
        }

        public FindItemsResponse FindRootItemsByName(Document document, FindRootItemsByNameRequest request, MatchSessionStore sessionStore)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            if (sessionStore == null)
                throw new ArgumentNullException(nameof(sessionStore));

            var depthError = RootSearchFilterRules.DescribeError(request.RootsOnly, request.MaxDepth);
            if (depthError != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, depthError);
            var effectiveMaxDepth = RootSearchFilterRules.ResolveMaxDepth(request.RootsOnly, request.MaxDepth);

            var comparison = NormalizeRootNameComparison(request.Comparison);
            var previewLimit = ClampPreviewLimit(request.PreviewLimit);
            var names = request.Names == null
                ? new List<string>()
                : request.Names
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Select(name => name.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

            if (names.Count > MaxRootNameQueries)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "The names list exceeds the maximum of " + MaxRootNameQueries + " items.");

            var started = Stopwatch.StartNew();
            var index = GetRootSearchIndex(document);
            var modelFilesOnly = request.ModelFilesOnly.GetValueOrDefault(false);
            var candidates = index.Candidates
                .Where(candidate => candidate.Depth <= effectiveMaxDepth && (!modelFilesOnly || candidate.IsModelFile))
                .ToList();
            var response = new FindItemsResponse();

            foreach (var name in names)
            {
                // Dedup by item identity: the display-name path is not unique, so a
                // path key drops one of two same-named roots. The candidate already
                // carries the path the index built, so ordering no longer rebuilds
                // it twice per comparison inside the sort.
                var seenItems = new HashSet<ModelItem>();
                var matchedCandidates = new List<RootSearchCandidate>();
                foreach (var candidate in candidates)
                {
                    if (!RootCandidateMatches(candidate, name, comparison) || !seenItems.Add(candidate.Item))
                        continue;

                    matchedCandidates.Add(candidate);
                }

                var orderedCandidates = matchedCandidates
                    .OrderBy(candidate => candidate.Path, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var matchedItems = orderedCandidates
                    .Select(candidate => candidate.Item)
                    .ToList();

                var result = new FindItemsResult
                {
                    Query = name,
                    Status = matchedItems.Count == 0 ? FindItemStatuses.NotFound : FindItemStatuses.Matched,
                };

                if (matchedItems.Count > 0)
                {
                    var handle = sessionStore.Add(matchedItems);
                    result.Matches.Add(new FindItemsMatch
                    {
                        MatchHandle = handle,
                        ItemCount = matchedItems.Count,
                        Preview = orderedCandidates
                            .Take(previewLimit)
                            .Select(BuildRootPreviewItem)
                            .ToList(),
                        PreviewTruncated = matchedItems.Count > previewLimit,
                    });

                    response.Summary.MatchedQueries++;
                    response.Summary.TotalItemsInMatches += matchedItems.Count;
                }
                else
                {
                    if (effectiveMaxDepth == 0)
                    {
                        var deeperMatches = index.Candidates
                            .Where(candidate =>
                                candidate.Depth > 0 &&
                                (!modelFilesOnly || candidate.IsModelFile) &&
                                RootCandidateMatches(candidate, name, comparison))
                            .OrderBy(candidate => candidate.Path, StringComparer.OrdinalIgnoreCase)
                            .ToList();
                        if (deeperMatches.Count > 0)
                        {
                            result.Suggestions = deeperMatches
                                .Take(previewLimit)
                                .Select(BuildRootPreviewItem)
                                .ToList();
                            response.Warnings.Add(
                                "No depth-0 match for '" + name + "' (in a single .nwd file, appended models live at depth 1). " +
                                "Found " + deeperMatches.Count.ToString(CultureInfo.InvariantCulture) +
                                " match(es) at depth 1; re-run with modelFilesOnly=true and omit maxDepth (or set maxDepth=1 / rootsOnly=false).");
                        }
                    }
                    if (result.Suggestions.Count == 0 &&
                        string.Equals(comparison, FindItemsComparisons.Equal, StringComparison.OrdinalIgnoreCase))
                        result.Suggestions = BuildRootNameSuggestions(candidates, name, previewLimit);
                    response.Summary.NotFoundQueries++;
                }

                response.Results.Add(result);
            }

            started.Stop();
            Logger.Info(
                "find_root_items_by_name names=" + names.Count + " candidates=" + candidates.Count + " matched_queries=" + response.Summary.MatchedQueries + " elapsed_ms=" + started.ElapsedMilliseconds,
                "AgentHost");

            return response;
        }

        public ListRootItemsResponse ListRootItems(Document document, ListRootItemsRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));

            request = request ?? new ListRootItemsRequest();
            var includeAliases = request.IncludeAliases.GetValueOrDefault(false);
            var limit = request.Limit.GetValueOrDefault(MaxRootNameQueries);
            if (limit < 1)
                limit = MaxRootNameQueries;

            var index = GetRootSearchIndex(document);
            var response = new ListRootItemsResponse
            {
                DocumentTitle = GetDocumentTitle(document),
                ModelCount = index.ModelCount,
                RootItemCount = index.Candidates.Count,
                Truncated = index.Candidates.Count > limit,
                Items = index.Candidates
                    .Take(limit)
                    .Select(candidate =>
                    {
                        var info = ToRootItemInfo(candidate, includeAliases);
                        if (info.Depth == 0)
                            info.ModelIndex = document.Models.CreatePathId(candidate.Item).ModelIndex;
                        return info;
                    })
                    .ToList(),
            };

            return response;
        }

        public ListItemChildrenResponse ListItemChildren(Document document, ListItemChildrenRequest request, MatchSessionStore sessionStore)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (sessionStore == null)
                throw new ArgumentNullException(nameof(sessionStore));

            request = request ?? new ListItemChildrenRequest();
            var parent = ResolveListChildrenParent(document, request, sessionStore);
            var includeHidden = request.IncludeHidden.GetValueOrDefault(true);
            var allChildren = request.AllChildren.GetValueOrDefault(false);
            var limit = ItemChildrenHandleScope.ClampLimit(request.Limit, allChildren);
            var children = parent.Children == null
                ? new List<ModelItem>()
                : parent.Children.Cast<ModelItem>().Where(child => child != null).ToList();
            var visibleChildren = includeHidden
                ? children
                : children.Where(child => !child.IsHidden).ToList();
            var scope = ItemChildrenHandleScope.Select(visibleChildren, limit, allChildren);
            var returnedChildren = scope.Rows;

            var response = new ListItemChildrenResponse
            {
                DocumentTitle = GetDocumentTitle(document),
                ParentDisplayName = parent.DisplayName,
                ParentPath = BuildItemPath(parent),
                ParentSourceFile = TryGetSourceFile(parent),
                TotalChildCount = children.Count,
                ReturnedChildCount = returnedChildren.Count,
                ChildrenMatchHandleItemCount = scope.HandleItems.Count,
                SkippedHiddenChildCount = children.Count - visibleChildren.Count,
                Truncated = visibleChildren.Count > returnedChildren.Count,
            };

            if (scope.HandleItems.Count > 0)
                response.ChildrenMatchHandle = sessionStore.Add(scope.HandleItems);

            for (var i = 0; i < returnedChildren.Count; i++)
            {
                var child = returnedChildren[i];
                response.Children.Add(new ItemChildInfo
                {
                    Index = i + 1,
                    DisplayName = child.DisplayName,
                    ClassDisplayName = child.ClassDisplayName,
                    Path = BuildItemPath(child),
                    SourceFile = TryGetSourceFile(child),
                    ChildCount = child.Children == null ? 0 : child.Children.Count(),
                    IsHidden = child.IsHidden,
                });
            }

            return response;
        }

        public int GetRootItemCount(Document document)
        {
            if (document == null)
                return 0;

            return GetRootSearchIndex(document).Candidates.Count;
        }
    }
}
