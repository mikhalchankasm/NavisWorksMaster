using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.Agent.Services
{
    internal static class TransformItemsService
    {
        public static TransformItemsResponse Execute(Document document, TransformItemsRequest request)
        {
            bool Stop() => HostRequestDeadline.Current?.ShouldStop == true;
            TransformItemsResponse plan;
            List<ModelItem> roots;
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

    internal static class ResetItemOverridesService
    {
        internal static ResetItemOverridesResponse Execute(Document document, ResetItemOverridesRequest request)
        {
            var selection = document.CurrentSelection.SelectedItems;
            try
            {
                return ResetItemOverridesCommand.Run(request, selection.Count, () => HostRequestDeadline.Current?.ShouldStop == true,
                    write =>
                    {
                        using (var transaction = document.BeginTransaction("NavisHelper MCP reset_item_overrides"))
                        {
                            write();
                            transaction.Commit();
                        }
                    },
                    document.Models.ResetAllPermanentTransforms, () => document.Models.ResetPermanentTransform(selection),
                    document.Hyperlinks.ResetAllHyperlinks, i => document.Hyperlinks.ResetHyperlinks(selection[i]));
            }
            catch (ResetItemValidationException ex)
            {
                throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message);
            }
        }
    }

    internal static class RequiredItemsService
    {
        public static RequiredItemsResponse Execute(Document document, RequiredItemsRequest request)
        {
            var selection = document.CurrentSelection.SelectedItems;
            var count = selection.Count;

            void Apply(Action write)
            {
                using (var transaction = document.BeginTransaction("NavisHelper MCP required_items"))
                {
                    if (HostRequestDeadline.Current?.ShouldStop == true)
                        throw new OperationCanceledException();
                    write();
                    transaction.Commit();
                }
            }

            try
            {
                return RequiredItemsCommand.Execute(request, count, () => HostRequestDeadline.Current?.ShouldStop == true,
                    required => Apply(() => document.Models.SetRequired(selection, required)),
                    () => Apply(document.Models.ResetAllRequired));
            }
            catch (RequiredItemsValidationException ex)
            {
                throw new AgentCommandException(ex.Code, ex.Message);
            }
        }
    }

    internal sealed partial class DocumentCommandService
    {
        public HideUnselectedResponse HideUnselected(Document document, HideUnselectedRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            var apply = request.Apply == true;
            var previewLimit = ClampVisibilityPreviewLimit(request.PreviewLimit);

            var selectedItems = document.CurrentSelection.SelectedItems;
            if (selectedItems == null || selectedItems.Count == 0)
                throw new AgentCommandException(ErrorCodes.NoSelection, "There is no active selection.");
            var selectedCount = selectedItems.Count;
            var selectionSnapshot = SnapshotSelection(selectedItems);

            var itemsToKeepVisible = new HashSet<ModelItem>();
            var selectedItemSet = new HashSet<ModelItem>();
            foreach (ModelItem item in selectedItems)
            {
                selectedItemSet.Add(item);

                var current = item;
                while (current != null)
                {
                    itemsToKeepVisible.Add(current);
                    current = current.Parent;
                }
            }

            var keepVisibleItemCount = KeepVisibleCounter.Count(
                selectedItemSet, itemsToKeepVisible, item => item.Parent, item => item.Children.Cast<ModelItem>());

            var itemsToHide = new List<ModelItem>();
            var rootSummaries = new VisibilityRootSummaryAccumulator();
            foreach (ModelItem rootItem in document.Models.CreateCollectionFromRootItems())
            {
                CollectItemsToHide(rootItem, itemsToKeepVisible, selectedItemSet, itemsToHide, rootItem, rootSummaries);
            }
            var rootSummaryResult = rootSummaries.Build();

            if (apply && itemsToHide.Count > 0)
            {
                var hiddenItems = new ModelItemCollection();
                hiddenItems.AddRange(itemsToHide);
                document.Models.SetHidden(hiddenItems, true);
            }

            if (apply)
            {
                RestoreSelection(document, selectionSnapshot);

                if (document.ActiveView != null)
                    document.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All);
            }

            return new HideUnselectedResponse
            {
                Apply = apply,
                SelectedItemCount = selectedCount,
                WouldHideItemCount = itemsToHide.Count,
                WouldKeepVisibleItemCount = keepVisibleItemCount,
                HiddenItemCount = apply ? (int?)itemsToHide.Count : null,
                AffectedRootCount = rootSummaryResult.TotalRootCount,
                AffectedRootSummariesTruncated = rootSummaryResult.Truncated,
                AffectedRootSummaries = rootSummaryResult.Summaries,
                AffectedItemsPreviewTruncated = itemsToHide.Count > previewLimit,
                AffectedItemsPreview = BuildVisibilityPreview(itemsToHide, previewLimit),
            };
        }

        public HideSelectedResponse HideSelected(Document document, HideSelectedRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            var scopeError = VisibilityScopeRules.DescribeScopeError(request.Scope);
            if (scopeError != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, scopeError);
            var scope = VisibilityScopeRules.NormalizeScope(request.Scope);
            var includeSubtree = string.Equals(scope, VisibilityScopes.Subtree, StringComparison.Ordinal);
            var apply = request.Apply == true;
            var previewLimit = ClampVisibilityPreviewLimit(request.PreviewLimit);

            var selectedItems = document.CurrentSelection.SelectedItems;
            if (selectedItems == null || selectedItems.Count == 0)
                throw new AgentCommandException(ErrorCodes.NoSelection, "There is no active selection.");
            var selectedCount = selectedItems.Count;
            var selectionSnapshot = SnapshotSelection(selectedItems);

            var seenItems = new HashSet<ModelItem>();
            var visitedNodes = new HashSet<ModelItem>();
            var itemsToHide = new List<ModelItem>();
            var rootSummaries = new VisibilityRootSummaryAccumulator();

            foreach (ModelItem item in selectedItems)
            {
                CollectVisibleSelectedItems(item, seenItems, visitedNodes, itemsToHide, GetRootItem(item), rootSummaries, includeSubtree);
            }
            var rootSummaryResult = rootSummaries.Build();

            if (apply && itemsToHide.Count > 0)
            {
                var hiddenItems = new ModelItemCollection();
                hiddenItems.AddRange(itemsToHide);
                document.Models.SetHidden(hiddenItems, true);
            }

            if (apply)
            {
                RestoreSelection(document, selectionSnapshot);

                if (document.ActiveView != null)
                    document.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All);
            }

            return new HideSelectedResponse
            {
                Apply = apply,
                Scope = scope,
                SelectedItemCount = selectedCount,
                WouldHideItemCount = itemsToHide.Count,
                HiddenItemCount = apply ? (int?)itemsToHide.Count : null,
                AffectedRootCount = rootSummaryResult.TotalRootCount,
                AffectedRootSummariesTruncated = rootSummaryResult.Truncated,
                AffectedRootSummaries = rootSummaryResult.Summaries,
                AffectedItemsPreviewTruncated = itemsToHide.Count > previewLimit,
                AffectedItemsPreview = BuildVisibilityPreview(itemsToHide, previewLimit),
            };
        }

        public UnhideSelectedResponse UnhideSelected(Document document, UnhideSelectedRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            var scopeError = VisibilityScopeRules.DescribeScopeError(request.Scope);
            if (scopeError != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, scopeError);
            var scope = VisibilityScopeRules.NormalizeScope(request.Scope);
            var includeSubtree = string.Equals(scope, VisibilityScopes.Subtree, StringComparison.Ordinal);
            var apply = request.Apply == true;
            var previewLimit = ClampVisibilityPreviewLimit(request.PreviewLimit);

            var selectedItems = document.CurrentSelection.SelectedItems;
            if (selectedItems == null || selectedItems.Count == 0)
                throw new AgentCommandException(ErrorCodes.NoSelection, "There is no active selection.");
            var selectedCount = selectedItems.Count;
            var selectionSnapshot = SnapshotSelection(selectedItems);

            var seenItems = new HashSet<ModelItem>();
            var visitedNodes = new HashSet<ModelItem>();
            var itemsToReveal = new List<ModelItem>();
            var rootSummaries = new VisibilityRootSummaryAccumulator();

            foreach (ModelItem item in selectedItems)
            {
                CollectHiddenSelectedItems(item, seenItems, visitedNodes, itemsToReveal, false, GetRootItem(item), rootSummaries, includeSubtree);
            }
            var rootSummaryResult = rootSummaries.Build();

            if (apply && itemsToReveal.Count > 0)
            {
                var revealedItems = new ModelItemCollection();
                revealedItems.AddRange(itemsToReveal);
                document.Models.SetHidden(revealedItems, false);
            }

            if (apply)
            {
                RestoreSelection(document, selectionSnapshot);

                if (document.ActiveView != null)
                    document.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All);
            }

            return new UnhideSelectedResponse
            {
                Apply = apply,
                Scope = scope,
                SelectedItemCount = selectedCount,
                WouldRevealItemCount = itemsToReveal.Count,
                RevealedItemCount = apply ? (int?)itemsToReveal.Count : null,
                AffectedRootCount = rootSummaryResult.TotalRootCount,
                AffectedRootSummariesTruncated = rootSummaryResult.Truncated,
                AffectedRootSummaries = rootSummaryResult.Summaries,
                AffectedItemsPreviewTruncated = itemsToReveal.Count > previewLimit,
                AffectedItemsPreview = BuildVisibilityPreview(itemsToReveal, previewLimit),
            };
        }

        public RevealSelectedResponse RevealSelected(Document document, RevealSelectedRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            var apply = request.Apply == true;
            var previewLimit = ClampVisibilityPreviewLimit(request.PreviewLimit);

            var selectedItems = document.CurrentSelection.SelectedItems;
            if (selectedItems == null || selectedItems.Count == 0)
                throw new AgentCommandException(ErrorCodes.NoSelection, "There is no active selection.");
            var selectedCount = selectedItems.Count;
            var selectionSnapshot = SnapshotSelection(selectedItems);

            var seenItems = new HashSet<ModelItem>();
            var visitedNodes = new HashSet<ModelItem>();
            var itemsToReveal = new List<ModelItem>();
            var rootSummaries = new VisibilityRootSummaryAccumulator();

            foreach (ModelItem item in selectedItems)
            {
                CollectHiddenSelectedItems(item, seenItems, visitedNodes, itemsToReveal, true, GetRootItem(item), rootSummaries, true);
            }
            var rootSummaryResult = rootSummaries.Build();

            if (apply && itemsToReveal.Count > 0)
            {
                var revealedItems = new ModelItemCollection();
                revealedItems.AddRange(itemsToReveal);
                document.Models.SetHidden(revealedItems, false);
            }

            if (apply)
            {
                RestoreSelection(document, selectionSnapshot);

                if (document.ActiveView != null)
                    document.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All);
            }

            return new RevealSelectedResponse
            {
                Apply = apply,
                SelectedItemCount = selectedCount,
                WouldRevealItemCount = itemsToReveal.Count,
                RevealedItemCount = apply ? (int?)itemsToReveal.Count : null,
                AffectedRootCount = rootSummaryResult.TotalRootCount,
                AffectedRootSummariesTruncated = rootSummaryResult.Truncated,
                AffectedRootSummaries = rootSummaryResult.Summaries,
                AffectedItemsPreviewTruncated = itemsToReveal.Count > previewLimit,
                AffectedItemsPreview = BuildVisibilityPreview(itemsToReveal, previewLimit),
            };
        }

        public IsolateSelectedResponse IsolateSelected(Document document, IsolateSelectedRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            var apply = request.Apply == true;
            var previewLimit = ClampVisibilityPreviewLimit(request.PreviewLimit);

            var selectedItems = document.CurrentSelection.SelectedItems;
            if (selectedItems == null || selectedItems.Count == 0)
                throw new AgentCommandException(ErrorCodes.NoSelection, "There is no active selection.");
            var selectedCount = selectedItems.Count;
            var selectionSnapshot = SnapshotSelection(selectedItems);

            var hiddenItems = FindHiddenItems(document);
            var hiddenCount = hiddenItems.Count;
            var hideResponse = HideUnselected(document, new HideUnselectedRequest
            {
                Apply = false,
                PreviewLimit = previewLimit,
            });

            if (apply)
            {
                if (hiddenCount > 0)
                    document.Models.SetHidden(hiddenItems, false);

                RestoreSelection(document, selectionSnapshot);

                var hiddenItemCount = 0;
                if (hideResponse.WouldHideItemCount > 0)
                {
                    var reappliedHideResponse = HideUnselected(document, new HideUnselectedRequest
                    {
                        Apply = true,
                        PreviewLimit = previewLimit,
                    });
                    hiddenItemCount = reappliedHideResponse.HiddenItemCount.GetValueOrDefault();
                }
                else if (document.ActiveView != null)
                {
                    document.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All);
                }

                return new IsolateSelectedResponse
                {
                    Apply = true,
                    SelectedItemCount = selectedCount,
                    PreviouslyHiddenItemCount = hiddenCount,
                    WouldHideItemCount = hideResponse.WouldHideItemCount,
                    WouldKeepVisibleItemCount = hideResponse.WouldKeepVisibleItemCount,
                    RevealedItemCount = hiddenCount,
                    HiddenItemCount = hiddenItemCount,
                    AffectedRootCount = hideResponse.AffectedRootCount,
                    AffectedRootSummariesTruncated = hideResponse.AffectedRootSummariesTruncated,
                    AffectedRootSummaries = hideResponse.AffectedRootSummaries,
                    AffectedItemsPreviewTruncated = hideResponse.AffectedItemsPreviewTruncated,
                    AffectedItemsPreview = hideResponse.AffectedItemsPreview,
                };
            }

            return new IsolateSelectedResponse
            {
                Apply = apply,
                SelectedItemCount = selectedCount,
                PreviouslyHiddenItemCount = hiddenCount,
                WouldHideItemCount = hideResponse.WouldHideItemCount,
                WouldKeepVisibleItemCount = hideResponse.WouldKeepVisibleItemCount,
                RevealedItemCount = apply ? (int?)hiddenCount : null,
                HiddenItemCount = apply ? (int?)0 : null,
                AffectedRootCount = hideResponse.AffectedRootCount,
                AffectedRootSummariesTruncated = hideResponse.AffectedRootSummariesTruncated,
                AffectedRootSummaries = hideResponse.AffectedRootSummaries,
                AffectedItemsPreviewTruncated = hideResponse.AffectedItemsPreviewTruncated,
                AffectedItemsPreview = hideResponse.AffectedItemsPreview,
            };
        }

        public ShowAllResponse ShowAll(Document document, ShowAllRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            var apply = request.Apply == true;
            var previewLimit = ClampVisibilityPreviewLimit(request.PreviewLimit);

            var deadline = HostRequestDeadline.Current;
            if (deadline != null && deadline.ShouldStop)
                throw new AgentCommandException(deadline.IsCancelled ? ErrorCodes.OperationCancelled : ErrorCodes.RequestTimeout,
                    "show_all stopped before the initial visibility search.");
            var selectionSnapshot = SnapshotSelection(document.CurrentSelection.SelectedItems);
            var hiddenItems = FindHiddenItems(document);
            var hiddenCount = hiddenItems.Count;
            var rootSummaries = new VisibilityRootSummaryAccumulator();
            foreach (ModelItem hiddenItem in hiddenItems)
                rootSummaries.Add(GetRootItem(hiddenItem), hiddenItem);
            var rootSummaryResult = rootSummaries.Build();

            var response = new ShowAllResponse
            {
                Apply = apply,
                CurrentlyHiddenItemCount = hiddenCount,
                WouldRevealItemCount = hiddenCount,
                RevealedItemCount = null,
                AffectedRootCount = rootSummaryResult.TotalRootCount,
                AffectedRootSummariesTruncated = rootSummaryResult.Truncated,
                AffectedRootSummaries = rootSummaryResult.Summaries,
                AffectedItemsPreviewTruncated = hiddenItems.Count > previewLimit,
                AffectedItemsPreview = BuildVisibilityPreview(hiddenItems, previewLimit),
            };

            if (apply)
            {
                try
                {
                    response.RevealInPasses(hiddenItems.Cast<ModelItem>().ToList(),
                        () =>
                        {
                            using (var pending = FindHiddenItems(document)) return pending.Cast<ModelItem>().ToList();
                        },
                        pending =>
                        {
                            using (var batch = new ModelItemCollection())
                            {
                                batch.AddRange(pending);
                                if (HostRequestDeadline.Current.ShouldStop)
                                    throw new OperationCanceledException("Visibility pass cancelled before SetHidden.");
                                document.Models.SetHidden(batch, false);
                            }
                        });
                }
                finally
                {
                    RestoreSelection(document, selectionSnapshot);
                    try
                    {
                        if (document.ActiveView != null)
                            document.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All);
                    }
                    catch (Exception ex) { response.Warnings.Add("Could not request redraw: " + ex.Message); }
                }
            }
            return response;
        }
    }
}
