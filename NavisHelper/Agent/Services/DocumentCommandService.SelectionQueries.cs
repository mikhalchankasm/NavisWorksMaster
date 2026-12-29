using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.ComApi;
using Autodesk.Navisworks.Api.DocumentParts;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Session;

namespace NavisHelper.Agent.Services
{
    internal static class SimilarSelectionService
    {
        internal static SelectItemsResponse Select(Document document, SelectItemsRequest request)
        {
            using (HostRequestDeadline.BeginWithCap(SimilarSelectionRules.MaxDurationMs))
                return Expand(document, request);
        }

        private static SelectItemsResponse Expand(Document document, SelectItemsRequest request)
        {
            var owned = new List<ModelItem>();
            try
            {
                var mode = SelectItemsRules.NormalizeMode(request.Mode);
                return SimilarSelectionRules.Apply(request, document.CurrentSelection.SelectedItems,
                    seed => Own(seed.Instances, owned),
                    seed => mode == SelectItemsModes.SameName ? seed.DisplayName : seed.ClassDisplayName,
                    key => Find(document, mode, key, owned),
                    items =>
                    {
                        using (var replacement = new ModelItemCollection())
                        {
                            replacement.AddRange(items);
                            if (HostRequestDeadline.Current?.ShouldStop == true) throw new OperationCanceledException();
                            document.CurrentSelection.CopyFrom(replacement);
                        }
                    }, () => document.CurrentSelection.SelectedItems.Count);
            }
            catch (SimilarSelectionException ex)
            {
                throw new AgentCommandException(ex.ErrorCode, ex.Message);
            }
            finally
            {
                // Keep every fresh native result wrapper alive through CopyFrom, then release it.
                int failures = 0;
                foreach (var item in owned)
                {
                    try { item.Dispose(); }
                    catch (Exception) { failures++; }
                }
                if (failures > 0)
                    NavisHelper.Core.Logger.Warn("Could not release native selection items: " + failures, "AgentHost");
            }
        }

        private static IEnumerable<ModelItem> Find(Document document, string mode, string key, List<ModelItem> owned)
        {
            using (var search = new Search())
            using (var property = SearchCondition.HasPropertyByName(PropertyCategoryNames.Item,
                mode == SelectItemsModes.SameName ? DataPropertyNames.ItemName : DataPropertyNames.ItemType))
            using (var value = VariantData.FromDisplayString(key))
            using (var condition = property.EqualValue(value))
            {
                search.Selection.SelectAll();
                search.Locations = SearchLocations.DescendantsAndSelf;
                search.PruneBelowMatch = false;
                search.SearchConditions.Add(condition);
                // Incremental native search avoids allocating every hit or a managed hierarchy walk.
                if (HostRequestDeadline.Current?.ShouldStop == true) throw new OperationCanceledException();
                foreach (var item in Own(search.FindIncremental(document, false), owned)) yield return item;
            }
        }

        private static IEnumerable<ModelItem> Own(IEnumerable<ModelItem> source, List<ModelItem> owned)
        {
            if (HostRequestDeadline.Current?.ShouldStop == true) throw new OperationCanceledException();
            foreach (var item in source)
            {
                if (item != null) owned.Add(item);
                yield return item;
            }
        }
    }

    internal static class SelectionResolutionService
    {
        public static SelectionResolutionResponse Execute(SelectionResolutionRequest request)
        {
            try
            {
                return SelectionResolutionCommand.Run(request,
                    () => Autodesk.Navisworks.Api.Interop.LcOpSelectProps.GetPickResolution().ToString(),
                    value => Autodesk.Navisworks.Api.Interop.LcOpSelectProps.SetPickResolution((SelectionBehavior)Enum.Parse(typeof(SelectionBehavior), value)),
                    () => HostRequestDeadline.Current?.ShouldStop == true);
            }
            catch (ArgumentException ex)
            {
                throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message);
            }
        }
    }

    internal sealed partial class DocumentCommandService
    {
        public SelectItemsResponse SelectItems(Document document, SelectItemsRequest request, MatchSessionStore sessionStore)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            if (sessionStore == null)
                throw new ArgumentNullException(nameof(sessionStore));
            var error = SelectItemsRules.DescribeError(request, out var mode);
            if (error != null)
            {
                var isEmptyHandles = !request.Clear &&
                    (mode == SelectItemsModes.Replace || mode == SelectItemsModes.Add || mode == SelectItemsModes.Remove);
                throw new AgentCommandException(isEmptyHandles ? ErrorCodes.EmptyMatchHandles : ErrorCodes.SchemaViolation, error);
            }

            if (SimilarSelectionRules.IsSimilarMode(mode))
                return SimilarSelectionService.Select(document, request);

            if (request.Clear)
            {
                document.CurrentSelection.Clear();
                return new SelectItemsResponse { Cleared = true, Mode = SelectItemsModes.Replace, TotalSelectedItemCount = 0 };
            }

            if (mode == SelectItemsModes.All || mode == SelectItemsModes.Invert)
            {
                if (HostRequestDeadline.Current?.ShouldStop == true)
                    throw new OperationCanceledException();
                var selection = document.CurrentSelection;
                return SelectItemsRules.ApplyDocumentMode(request, selection.SelectAll, () =>
                {
                    using (var inverse = new ModelItemCollection(selection.SelectedItems))
                    {
                        inverse.Invert(document);
                        if (HostRequestDeadline.Current?.ShouldStop == true)
                            throw new OperationCanceledException();
                        selection.CopyFrom(inverse);
                    }
                }, () => selection.SelectedItems.Count);
            }

            var response = new SelectItemsResponse { Mode = mode };
            var itemsToSelect = new List<ModelItem>();
            string firstStaleReason = null;
            // Keyed by ModelItem, whose Equals compares the underlying native object.
            // This was a HashSet<string> of BuildItemPath, in a variable called
            // `identity`, and a display-name path is not one: a parent can hold two
            // genuinely different children with the same name. Measured on
            // 6501.5.nwd, a handle holding two such siblings selected one of them and
            // reported selectedItemCount=1, and Navisworks agreed - the other item was
            // simply never added.
            var seen = new HashSet<ModelItem>();
            var isRemoveMode = string.Equals(mode, SelectItemsModes.Remove, StringComparison.Ordinal);
            var currentSelected = document.CurrentSelection.SelectedItems;
            HashSet<ModelItem> currentSelectedSet = null;
            if (isRemoveMode)
            {
                currentSelectedSet = new HashSet<ModelItem>();
                if (currentSelected != null)
                {
                    foreach (ModelItem existing in currentSelected)
                    {
                        if (existing != null)
                            currentSelectedSet.Add(existing);
                    }
                }
            }

            foreach (var handle in request.MatchHandles.Where(h => !string.IsNullOrWhiteSpace(h)))
            {
                IList<ModelItem> items;
                string reason;
                if (!sessionStore.TryGet(handle, out items, out reason))
                {
                    firstStaleReason = firstStaleReason ?? reason;
                    response.Partial = true;
                    response.Results.Add(new SelectItemsHandleResult
                    {
                        MatchHandle = handle,
                        Status = SelectHandleStatuses.Stale,
                        SelectedItemCount = 0,
                    });
                    continue;
                }

                var affectedCount = 0;
                foreach (var item in items)
                {
                    if (item == null || !seen.Add(item))
                        continue;

                    if (isRemoveMode)
                    {
                        if (currentSelectedSet.Contains(item))
                        {
                            itemsToSelect.Add(item);
                            affectedCount++;
                        }
                    }
                    else
                    {
                        itemsToSelect.Add(item);
                        affectedCount++;
                    }
                }

                response.Results.Add(new SelectItemsHandleResult
                {
                    MatchHandle = handle,
                    Status = SelectHandleStatuses.Selected,
                    SelectedItemCount = affectedCount,
                });
            }

            var allStaleError = SelectItemsRules.DescribeAllStale(response.Results, firstStaleReason);
            if (allStaleError != null)
                throw new AgentCommandException(ErrorCodes.StaleMatchReference, allStaleError);

            if (itemsToSelect.Count > 0)
            {
                if (string.Equals(mode, SelectItemsModes.Add, StringComparison.Ordinal))
                {
                    var merged = new ModelItemCollection();
                    var mergedSeen = new HashSet<ModelItem>();
                    if (currentSelected != null)
                    {
                        foreach (ModelItem existing in currentSelected)
                        {
                            if (existing != null && mergedSeen.Add(existing))
                                merged.Add(existing);
                        }
                    }
                    foreach (var item in itemsToSelect)
                    {
                        if (mergedSeen.Add(item))
                            merged.Add(item);
                    }
                    document.CurrentSelection.CopyFrom(merged);
                }
                else if (isRemoveMode)
                {
                    var removeSet = new HashSet<ModelItem>(itemsToSelect);
                    var remaining = new ModelItemCollection();
                    if (currentSelected != null)
                    {
                        foreach (ModelItem existing in currentSelected)
                        {
                            if (existing != null && !removeSet.Contains(existing))
                                remaining.Add(existing);
                        }
                    }
                    if (remaining.Count == 0)
                        document.CurrentSelection.Clear();
                    else
                        document.CurrentSelection.CopyFrom(remaining);
                }
                else
                {
                    var selectedItemsCollection = new ModelItemCollection();
                    selectedItemsCollection.AddRange(itemsToSelect);
                    document.CurrentSelection.CopyFrom(selectedItemsCollection);
                }
            }

            response.SelectedHandleCount = response.Results.Count(r =>
                string.Equals(r.Status, SelectHandleStatuses.Selected, StringComparison.OrdinalIgnoreCase) &&
                (!isRemoveMode || r.SelectedItemCount > 0));
            response.SelectedItemCount = itemsToSelect.Count;
            response.TotalSelectedItemCount = document.CurrentSelection.SelectedItems == null ? 0 : document.CurrentSelection.SelectedItems.Count;
            return response;
        }

        public SelectionStatusResponse SelectionStatus(Document document, SelectionStatusRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));

            request = request ?? new SelectionStatusRequest();
            var selectedItems = document.CurrentSelection.SelectedItems;
            var selectedCount = selectedItems == null ? 0 : selectedItems.Count;
            var response = new SelectionStatusResponse
            {
                HasSelection = selectedCount > 0,
                SelectedItemCount = selectedCount,
            };

            if (request.IncludeBoundingBox.GetValueOrDefault(true) && selectedCount > 0)
                response.BoundingBox = ToBoundingBoxInfo(selectedItems.BoundingBox());

            return response;
        }

        public SelectionCopyNamesResponse SelectionCopyNames(Document document, SelectionCopyNamesRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));

            request = request ?? new SelectionCopyNamesRequest();
            var offsetError = SelectedItemsTreePaging.DescribeOffsetError(request.Offset);
            if (offsetError != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, offsetError);
            var offset = request.Offset ?? 0;
            var selectedItems = document.CurrentSelection.SelectedItems;
            var selectedCount = selectedItems == null ? 0 : selectedItems.Count;
            var limit = ClampSelectionCopyNamesLimit(request.Limit);
            var includePaths = request.IncludePaths.GetValueOrDefault(false);
            var includeSourceFiles = request.IncludeSourceFiles.GetValueOrDefault(false);

            var response = new SelectionCopyNamesResponse
            {
                SelectedItemCount = selectedCount,
                Offset = offset,
            };

            if (selectedItems == null || offset >= selectedCount)
                return response;

            var candidates = selectedItems.Skip(offset).Take(limit).Select(item =>
                new SelectionCopyNameItem
                {
                    DisplayName = GetItemDisplayName(item),
                    Path = includePaths ? BuildItemPath(item) : string.Empty,
                    SourceFile = includeSourceFiles ? TryGetSourceFile(item) ?? string.Empty : string.Empty,
                });
            var page = ResponsePaging.Take(candidates, offset, selectedCount,
                item => ResponseSize.Bytes(item.DisplayName) + ResponseSize.Bytes(item), ResponseBudget.PageBytes);
            if (page.OversizedPosition.HasValue)
                throw new AgentCommandException(ErrorCodes.ResponseTooLarge, string.Format(
                    CultureInfo.InvariantCulture,
                    "Selected item at position {0} alone is larger than the {1}-byte response page. Retry with includePaths=false or includeSourceFiles=false.",
                    page.OversizedPosition.Value, ResponseBudget.PageBytes));

            response.Items = page.Items;
            response.Names = page.Items.Select(item => item.DisplayName).ToList();
            response.ReturnedItemCount = page.Items.Count;
            response.NextOffset = page.NextOffset;
            response.Truncated = page.NextOffset.HasValue;
            response.BudgetTruncated = page.BudgetTruncated;

            return response;
        }

        public SelectedItemsPreviewResponse SelectedItemsPreview(Document document, SelectedItemsPreviewRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));

            request = request ?? new SelectedItemsPreviewRequest();
            var selectedItems = document.CurrentSelection.SelectedItems;
            var selectedCount = selectedItems == null ? 0 : selectedItems.Count;
            var limit = ClampSelectionPreviewLimit(request.Limit);
            var includeBoundingBoxes = request.IncludeBoundingBoxes.GetValueOrDefault(false);

            var response = new SelectedItemsPreviewResponse
            {
                SelectedItemCount = selectedCount,
                Truncated = selectedCount > limit,
            };

            if (selectedItems == null || selectedCount == 0)
                return response;

            foreach (ModelItem item in selectedItems.Take(limit))
            {
                response.Items.Add(new SelectedItemPreview
                {
                    DisplayName = item.DisplayName ?? string.Empty,
                    ClassDisplayName = item.ClassDisplayName ?? string.Empty,
                    Path = BuildItemPath(item),
                    SourceFile = TryGetSourceFile(item) ?? string.Empty,
                    IsHidden = item.IsHidden,
                    ChildCount = item.Children == null ? 0 : item.Children.Count(),
                    BoundingBox = includeBoundingBoxes ? ToBoundingBoxInfo(item.BoundingBox()) : null,
                });
            }

            return response;
        }

        public SelectedItemsAncestryResponse SelectedItemsAncestry(Document document, SelectedItemsAncestryRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));

            request = request ?? new SelectedItemsAncestryRequest();
            var selectedItems = document.CurrentSelection.SelectedItems;
            var selectedCount = selectedItems == null ? 0 : selectedItems.Count;
            var limit = ClampSelectionPreviewLimit(request.Limit);
            var includeBoundingBoxes = request.IncludeBoundingBoxes.GetValueOrDefault(false);

            var response = new SelectedItemsAncestryResponse
            {
                SelectedItemCount = selectedCount,
                Truncated = selectedCount > limit,
            };

            if (selectedItems == null || selectedCount == 0)
                return response;

            var selectionIndex = 0;
            foreach (ModelItem item in selectedItems.Take(limit))
            {
                var ancestors = BuildAncestorChain(item);
                var chain = new List<SelectedItemHierarchyNode>();
                var depth = 0;

                foreach (var ancestor in ancestors)
                {
                    var node = BuildSelectedItemHierarchyNode(ancestor, depth, false, includeBoundingBoxes);
                    chain.Add(node);
                    depth++;
                }

                var selectedNode = BuildSelectedItemHierarchyNode(item, depth, true, includeBoundingBoxes);
                chain.Add(selectedNode);

                response.Items.Add(new SelectedItemAncestry
                {
                    SelectionIndex = selectionIndex,
                    Item = selectedNode,
                    Ancestors = chain.Where(node => !node.IsSelectedItem).ToList(),
                    Chain = chain,
                });

                selectionIndex++;
            }

            return response;
        }

        public SelectedItemsTreeResponse SelectedItemsTree(Document document, SelectedItemsTreeRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));

            request = request ?? new SelectedItemsTreeRequest();
            var offsetError = SelectedItemsTreePaging.DescribeOffsetError(request.Offset);
            if (offsetError != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, offsetError);
            var offset = request.Offset ?? 0;
            var format = NormalizeSelectedItemsTreeFormat(request.Format);
            var maxItems = ClampSelectedItemsTreeMaxItems(request.MaxItems);
            var maxDepth = NormalizeSelectedItemsTreeMaxDepth(request.MaxDepth);
            var includeBoundingBoxes = request.IncludeBoundingBoxes.GetValueOrDefault(false);
            var selectedItems = document.CurrentSelection.SelectedItems;
            var selectedCount = selectedItems == null ? 0 : selectedItems.Count;

            var response = new SelectedItemsTreeResponse
            {
                DocumentTitle = string.IsNullOrWhiteSpace(document.FileName) ? string.Empty : Path.GetFileName(document.FileName),
                Format = format,
                SelectedItemCount = selectedCount,
                Offset = offset,
            };

            if (selectedItems == null || offset >= selectedCount)
                return response;

            var rootBuilders = new Dictionary<string, SelectedItemsTreeBuildNode>(StringComparer.OrdinalIgnoreCase);
            // Both caches live for this one call and hold no ModelItem wrapper.
            // They are keyed by the printed path, the identity this tree already
            // groups its nodes by, where keying by item would retain one `Parent`
            // wrapper per path until the call ends. The cost is that distinct
            // ancestors with the same path share a box (the `tree` format already
            // merges them into one node), and two roots that share a display name
            // share a source file -- see ARCHITECTURE.md, "Result identity". A
            // selected leaf's box is always read from its own item.
            var boxesByPath = new Dictionary<string, BoundingBoxInfo>(StringComparer.Ordinal);
            var sourceFilesByRootPath = new Dictionary<string, string>(StringComparer.Ordinal);
            var selectionIndex = offset;
            // maxItems alone let one page of flat chains with boxes reach 1-3 MB (#427).
            var budget = new ResponsePageBudget(ResponseBudget.PageBytes);

            foreach (ModelItem item in selectedItems.Skip(offset).Take(maxItems))
            {
                var deadline = HostRequestDeadline.Current;
                if (deadline != null && deadline.Expired)
                {
                    response.DeadlineTruncated = true;
                    break;
                }

                var itemIndex = selectionIndex++;
                var chainItems = BuildItemChain(item);
                if (chainItems.Count == 0)
                    continue;

                var chainPaths = ItemChainPaths.Build(BuildChainNames(chainItems));
                var rootItem = chainItems[0];
                var rootName = GetItemDisplayName(rootItem);
                var sourceFile = TryGetSourceFileCached(sourceFilesByRootPath, chainPaths[0], rootItem);
                var selectedDepth = chainItems.Count - 1;
                var selectedPath = chainPaths[selectedDepth];

                bool added;
                if (string.Equals(format, SelectedItemsTreeFormatFlat, StringComparison.OrdinalIgnoreCase))
                {
                    var depthTruncated = response.DepthTruncated;
                    var flatItem = BuildSelectedItemsTreeFlatItem(
                        itemIndex,
                        item,
                        chainItems,
                        chainPaths,
                        rootName,
                        sourceFile,
                        selectedDepth,
                        maxDepth,
                        includeBoundingBoxes,
                        boxesByPath,
                        response);
                    added = budget.TryTake(ResponseSize.Bytes(flatItem));
                    if (added)
                        response.Items.Add(flatItem);
                    else
                        response.DepthTruncated = depthTruncated;
                }
                else
                {
                    added = TryAddSelectedItemTreePath(
                        rootBuilders,
                        chainItems,
                        chainPaths,
                        rootName,
                        sourceFile,
                        selectedPath,
                        maxDepth,
                        includeBoundingBoxes,
                        boxesByPath,
                        budget,
                        response);
                }

                if (!added)
                {
                    if (response.ReturnedItemCount == 0)
                    {
                        throw new AgentCommandException(ErrorCodes.ResponseTooLarge, string.Format(
                            CultureInfo.InvariantCulture,
                            "Selected item at position {0} alone is larger than the {1}-byte response page. Retry with a smaller maxDepth or includeBoundingBoxes=false.",
                            itemIndex,
                            ResponseBudget.PageBytes));
                    }

                    // The refused item opens the next page.
                    selectionIndex--;
                    response.BudgetTruncated = true;
                    break;
                }

                response.ReturnedItemCount++;
            }

            // The next page starts after every position this page looked at, including an
            // item skipped for an empty chain; counting only returned items would repeat items.
            response.NextOffset = SelectedItemsTreePaging.NextOffset(offset, selectionIndex - offset, selectedCount);
            response.Truncated = response.NextOffset.HasValue;

            if (string.Equals(format, SelectedItemsTreeFormatTree, StringComparison.OrdinalIgnoreCase))
                response.Roots = rootBuilders.Values.Select(builder => builder.Node).ToList();

            return response;
        }

        public ItemPropertiesByHandleResponse ItemPropertiesByHandle(Document document, ItemPropertiesByHandleRequest request, MatchSessionStore sessionStore)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            if (sessionStore == null)
                throw new ArgumentNullException(nameof(sessionStore));
            if (request.MatchHandles == null || request.MatchHandles.Count == 0)
                throw new AgentCommandException(ErrorCodes.EmptyMatchHandles, "At least one match handle is required.");

            var itemLimit = ClampPropertyItemLimit(request.ItemLimit);
            var propertyLimit = ClampPropertyLimit(request.PropertyLimit);
            var includeInternalNames = request.IncludeInternalNames.GetValueOrDefault(false);
            var categoryFilters = NormalizeCategoryFilters(request.CategoryFilters);
            var response = new ItemPropertiesByHandleResponse();

            foreach (var handle in request.MatchHandles.Where(h => !string.IsNullOrWhiteSpace(h)))
            {
                IList<ModelItem> items;
                if (!sessionStore.TryGet(handle, out items))
                {
                    response.Partial = true;
                    response.Results.Add(new ItemPropertiesHandleResult
                    {
                        MatchHandle = handle,
                        Status = SelectHandleStatuses.Stale,
                    });
                    continue;
                }

                var result = new ItemPropertiesHandleResult
                {
                    MatchHandle = handle,
                    Status = SelectHandleStatuses.Selected,
                    ItemCount = items.Count,
                    ReturnedItemCount = Math.Min(items.Count, itemLimit),
                    ItemsTruncated = items.Count > itemLimit,
                };

                foreach (var item in items.Take(itemLimit))
                {
                    var itemPreview = BuildItemPropertiesPreview(item, propertyLimit, includeInternalNames, categoryFilters);
                    if (itemPreview.Categories.Sum(category => category.Properties.Count) >= propertyLimit)
                        result.PropertiesTruncated = HasMoreProperties(item, propertyLimit, categoryFilters);

                    result.Items.Add(itemPreview);
                }

                if (result.ItemsTruncated || result.PropertiesTruncated)
                    response.Partial = true;

                response.Results.Add(result);
            }

            return response;
        }
    }
}
