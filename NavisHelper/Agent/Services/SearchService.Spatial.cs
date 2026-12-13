using System;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics;
using System.Linq;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Session;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    internal sealed partial class SearchService
    {
        private const int MaxSpatialSearchMilliseconds = 10000;

        public FindItemsByBboxResponse FindItemsByBbox(Document document, FindItemsByBboxRequest request, MatchSessionStore sessionStore)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (sessionStore == null)
                throw new ArgumentNullException(nameof(sessionStore));

            request = request ?? new FindItemsByBboxRequest();
            try
            {
                SpatialSearchOptionsHelper.ValidateBounds(request.Min, request.Max);
            }
            catch (ArgumentException ex)
            {
                throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message);
            }

            string matchMode;
            try
            {
                matchMode = SpatialSearchOptionsHelper.NormalizeMatchMode(request.MatchMode);
            }
            catch (ArgumentException ex)
            {
                throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message);
            }

            var maxScannedItems = SpatialSearchOptionsHelper.ClampMaxScannedItems(request.MaxScannedItems);
            var maxResults = SpatialSearchOptionsHelper.ClampMaxResults(request.MaxResults);
            var previewLimit = SpatialSearchOptionsHelper.ClampPreviewLimit(request.PreviewLimit);
            var includeHidden = request.IncludeHidden.GetValueOrDefault(true);
            var includeContainers = request.IncludeContainers.GetValueOrDefault(false);
            var sourceFileContains = (request.SourceFileContains ?? string.Empty).Trim();
            var nameContains = (request.NameContains ?? string.Empty).Trim();
            var excludeNameContains = (request.ExcludeNameContains ?? string.Empty).Trim();
            var filterNames = nameContains.Length != 0 || excludeNameContains.Length != 0;
            var isCenterMode = string.Equals(matchMode, SpatialSearchOptionsHelper.Center, StringComparison.OrdinalIgnoreCase);
            var started = Stopwatch.StartNew();
            var matches = new List<SpatialMatch>();
            var response = new FindItemsByBboxResponse
            {
                CoordinateSpace = "document_global",
                Min = request.Min,
                Max = request.Max,
                MatchMode = matchMode,
            };
            using (var failures = new CatchFailureSummary("Spatial search", "AgentHost"))
            {
            var seenItems = new HashSet<ModelItem>();

            if (document.Models != null)
            {
                // Per model rather than over document.Models.RootItemDescendantsAndSelf, so
                // that a model ruled out below is never enumerated. The flat enumeration
                // could only be filtered item by item, which is the reason this tool had no
                // lever except raising maxScannedItems: every filter ran after the counter.
                foreach (ModelItem modelRoot in EnumerateCandidateModels(document, request, sourceFileContains, response, failures))
                {
                    // The walk is per subtree now, not per item. `isolate_by_box` always
                    // skipped an item whose box missed the zone, and Autodesk defines
                    // BoundingBox() as the box of the item *and its children*, so such a
                    // subtree is provably empty in every match mode. The walker asks, after
                    // this loop body has run for an item, whether to skip that item's
                    // children -- so a plain `continue` below means "keep descending", and
                    // only the prune sets the flag.
                    var skipThisSubtree = false;
                    // The walker owns the wrappers it yields: a fresh ModelItem on
                    // every access, each this loop's alone -- except those that went
                    // into matches, which seenItems holds for the handle and the
                    // preview. Release runs after the item's subtree, so a stored
                    // ancestor is kept while its descendants are still disposed.
                    foreach (ModelItem item in SpatialSubtreeWalk.Walk(
                                 modelRoot,
                                 ChildItems,
                                 node => skipThisSubtree,
                                 node =>
                                 {
                                     // The model root may be Navisworks' own cached wrapper; only
                                     // the walk's descendants are provably fresh (TECH-W13 probe).
                                     if (!ReferenceEquals(node, modelRoot) && !seenItems.Contains(node))
                                         DisposeItem(node, failures);
                                 }))
                    {
                        skipThisSubtree = false;

                        if (response.ScannedItemCount >= maxScannedItems || started.ElapsedMilliseconds >= MaxSpatialSearchMilliseconds)
                        {
                            response.TraversalTruncated = true;
                            break;
                        }

                        if (item == null)
                            continue;

                        response.ScannedItemCount++;
                        // Navisworks hides an item's descendants with the item, so a hidden
                        // item's whole subtree is hidden: skip it, do not descend into it.
                        if (!includeHidden && item.IsHidden)
                        {
                            skipThisSubtree = true;
                            continue;
                        }

                        // The box is read before the container check, and for containers
                        // too, because it is now the prune test: a parent box that misses
                        // the zone rules out every descendant, so the walk need not
                        // enumerate them. The cost of reading container boxes that used
                        // to be skipped is the price of the prune, and it is measured on
                        // the rig -- a zone that spans the site prunes nothing and pays
                        // it everywhere.
                        BoundingBox3D box;
                        try
                        {
                            box = item.BoundingBox();
                        }
                        catch (Exception ex)
                        {
                            failures.Record(ex);
                            if (response.Warnings.Count < 10)
                                response.Warnings.Add("Skipped item with unreadable bounding box: " + ex.Message);
                            continue;
                        }

                        // Every read of Min or Max hands back a fresh native wrapper,
                        // so both corners are read once here and shared by the prune
                        // below and the match at the bottom of the loop.
                        var itemMin = ToSpatialPoint(box, takeMin: true);
                        var itemMax = ToSpatialPoint(box, takeMin: false);

                        // The same mode-independent test that rules out whole models,
                        // read on the item's own box: it encloses the item's children,
                        // so non-overlap rules out every mode for the whole subtree. An
                        // unreadable (null) box fails open here -- the item does not
                        // match below, but its children are still walked.
                        if (!SpatialModelPruning.ModelExtentsCanHoldAMatch(
                                itemMin,
                                itemMax,
                                request.Min,
                                request.Max))
                        {
                            response.OutsideItemCount++;
                            skipThisSubtree = true;
                            DisposeBox(box, failures);
                            continue;
                        }

                        // Any(), not Count() > 0. ModelItemEnumerableCollection implements
                        // IEnumerable<ModelItem> and nothing else -- no ICollection<T>, no
                        // Count property, checked against the 2027 assembly -- so LINQ's
                        // Count() enumerates every child, allocating a wrapper each, to
                        // answer whether there is at least one. Any() stops at the first.
                        // The collection itself is read once for the same reason every
                        // other native wrapper in this loop is.
                        var childItems = item.Children;
                        if (!includeContainers && childItems != null && childItems.Any())
                        {
                            DisposeBox(box, failures);
                            continue;
                        }

                        // A rejected container can have matching children. Keep walking.
                        if (filterNames && !SpatialSearchOptionsHelper.MatchesName(item.DisplayName, nameContains, excludeNameContains))
                        {
                            DisposeBox(box, failures);
                            continue;
                        }

                        // Deferred. TryGetSourceFile walks every property category on the
                        // item and, failing that, every ancestor doing the same -- the most
                        // expensive thing available per item. It used to run for every
                        // scanned item, including the ones about to fail the box test, and
                        // including when no source-file filter was asked for at all. It is
                        // now read only when it is the filter, or when the item is going
                        // into the result and the record needs it.
                        string sourceFile = null;
                        if (!string.IsNullOrEmpty(sourceFileContains))
                        {
                            sourceFile = TryGetSourceFile(item) ?? string.Empty;
                            if (sourceFile.IndexOf(sourceFileContains, StringComparison.OrdinalIgnoreCase) < 0)
                            {
                                DisposeBox(box, failures);
                                continue;
                            }
                        }

                        if (!SpatialBoxMatch.Matches(
                                itemMin,
                                itemMax,
                                isCenterMode ? ToCenterPoint(box) : null,
                                request.Min,
                                request.Max,
                                matchMode))
                        {
                            DisposeBox(box, failures);
                            continue;
                        }

                        response.MatchedItemCount++;
                        if (matches.Count >= maxResults)
                        {
                            response.ResultsTruncated = true;
                            DisposeBox(box, failures);
                            continue;
                        }

                        // ModelItem identity avoids merging distinct leaves with the same path.
                        // Only returned items enter the set, bounding it by maxResults and
                        // avoiding retention of native item wrappers for later zone matches.
                        if (!seenItems.Add(item))
                        {
                            DisposeBox(box, failures);
                            continue;
                        }

                        // The path is still what the result is presented and sorted by;
                        // it is simply no longer what identity is decided by, and it is
                        // now built only for the items that are actually returned. The
                        // source file is read here for the same reason, unless the filter
                        // already needed it above.
                        if (sourceFile == null)
                            sourceFile = TryGetSourceFile(item) ?? string.Empty;

                        matches.Add(new SpatialMatch(item, BuildItemPath(item), sourceFile, box));
                    }

                    if (response.TraversalTruncated)
                        break;
                }
            }

            matches.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path));
            response.ReturnedItemCount = matches.Count;
            if (matches.Count > 0)
            {
                response.MatchHandle = sessionStore.Add(matches.Select(match => match.Item).ToList());
                response.Preview = matches.Take(previewLimit).Select(BuildSpatialPreviewItem).ToList();
            }

            // "Narrow the zone" is a lever again, and that is new. It still cannot make
            // any single item cheaper -- the zone is read after the item is counted --
            // but the walk now stops at an item whose own box misses the zone, so a
            // tighter zone reaches fewer items at all.
            //
            // sourceFileContains prunes whatever the geometry: a zone that spans the
            // site prunes nothing inside a model and pays one extra box read per
            // container, while the file filter rules out whole appended models
            // unconditionally.
            if (response.TraversalTruncated)
            {
                response.Warnings.Add(
                    "Traversal stopped at " + response.ScannedItemCount.ToString(CultureInfo.InvariantCulture) +
                    " scanned items, so this answer is partial and items outside it were never examined. " +
                    "Raise maxScannedItems (maximum " + SpatialSearchOptionsHelper.MaxMaxScannedItems.ToString(CultureInfo.InvariantCulture) +
                    "); a " + MaxSpatialSearchMilliseconds.ToString(CultureInfo.InvariantCulture) +
                    " ms budget stops the traversal after that. To scan less rather than allow more, narrow the zone" +
                    (response.OutsideItemCount > 0
                        ? " (" + response.OutsideItemCount.ToString(CultureInfo.InvariantCulture) + " items outside the zone were not descended into on this call)"
                        : ": items whose boxes miss it are not descended into") +
                    ", or set sourceFileContains: it skips whole appended models before their items are counted" +
                    (response.PrunedModelCount > 0
                        ? " (" + response.PrunedModelCount.ToString(CultureInfo.InvariantCulture) + " models skipped on this call)"
                        : string.Empty) +
                    ".");
            }
            if (response.ResultsTruncated)
                response.Warnings.Add("Result limit reached; narrow the zone or increase maxResults up to the documented maximum.");

            Logger.Info(
                "find_items_by_bbox mode=" + matchMode + " scanned=" + response.ScannedItemCount + " matched=" + response.MatchedItemCount + " returned=" + response.ReturnedItemCount + " traversal_truncated=" + response.TraversalTruncated + " results_truncated=" + response.ResultsTruncated + " elapsed_ms=" + started.ElapsedMilliseconds,
                "AgentHost");
            return response;
            }
        }

        /// <summary>
        /// The root item of each model worth scanning, model by model, skipping whole
        /// models that cannot hold a match. A skipped model contributes nothing to
        /// `scannedItemCount`, which is the point: every other filter in this method
        /// runs after the counter has already counted the item. The subtree walk over
        /// each root is the caller's -- it owns the per-item prune decision.
        /// </summary>
        private static IEnumerable<ModelItem> EnumerateCandidateModels(
            Document document,
            FindItemsByBboxRequest request,
            string sourceFileContains,
            FindItemsByBboxResponse response,
            CatchFailureSummary failures)
        {
            foreach (Model model in document.Models)
            {
                if (model == null)
                    continue;

                var rootItem = model.RootItem;
                if (rootItem == null)
                    continue;

                if (!SpatialModelPruning.ModelFileCanSatisfyFilter(TryGetModelSourceFile(model, response, failures), sourceFileContains))
                {
                    response.PrunedModelCount++;
                    continue;
                }

                // Read once: the reader walks the model and can warn, so asking twice would
                // pay for it twice and could report the same failure twice.
                var modelBox = TryGetModelBox(model, response, failures);
                if (!SpatialModelPruning.ModelExtentsCanHoldAMatch(
                        ToSpatialPoint(modelBox, takeMin: true),
                        ToSpatialPoint(modelBox, takeMin: false),
                        request.Min,
                        request.Max))
                {
                    response.PrunedModelCount++;
                    continue;
                }

                yield return rootItem;
            }
        }

        // The walker's children delegate. A null Children collection reads as "no
        // children": the walker drops it without enumerating, the same way it never
        // asks for the children of a skipped item.
        private static IEnumerable<ModelItem> ChildItems(ModelItem item)
        {
            return item.Children;
        }

        // Both readers fail open. A model whose extents or file cannot be read is scanned,
        // because "we could not tell" must not be recorded as "nothing here" -- the whole
        // value of a prune is that it is provably empty, and an unreadable model is not.
        private static BoundingBox3D TryGetModelBox(Model model, FindItemsByBboxResponse response, CatchFailureSummary failures)
        {
            try
            {
                return model.RootItem == null ? null : model.RootItem.BoundingBox();
            }
            catch (Exception ex)
            {
                failures.Record(ex);
                if (response.Warnings.Count < 10)
                    response.Warnings.Add("Could not read a model's extents, so it was scanned rather than skipped: " + ex.Message);
                return null;
            }
        }

        private static string TryGetModelSourceFile(Model model, FindItemsByBboxResponse response, CatchFailureSummary failures)
        {
            try
            {
                return model.SourceFileName;
            }
            catch (Exception ex)
            {
                failures.Record(ex);
                // Said out loud, not swallowed. The contract promises that a model whose file
                // name cannot be read is scanned rather than skipped *and* that the caller is
                // told, because the alternative is a silently slower call with no explanation
                // for why a source-file filter pruned nothing.
                if (response.Warnings.Count < 10)
                    response.Warnings.Add("Could not read a model's source file, so it was scanned rather than skipped: " + ex.Message);
                return null;
            }
        }

        private static SpatialPoint ToSpatialPoint(BoundingBox3D box, bool takeMin)
        {
            if (box == null)
                return null;

            var point = takeMin ? box.Min : box.Max;
            return new SpatialPoint { X = point.X, Y = point.Y, Z = point.Z };
        }

        // The center is a native wrapper read like the corners are; in center mode it
        // is read once, here, and handed to the pure match. Corner and center points are
        // not disposed: a box may hand back its own points, and a stored box still needs them.
        private static SpatialPoint ToCenterPoint(BoundingBox3D box)
        {
            if (box == null)
                return null;

            var center = box.Center;
            return new SpatialPoint { X = center.X, Y = center.Y, Z = center.Z };
        }

        // A native wrapper this search owns -- an item below the model root, or a box
        // that did not go into the result -- is
        // released as soon as the code is done with it, not left to the finalizer:
        // a heap of stale wrappers slows every later search in the session. Dispose
        // is an interop call that can throw on a torn-down document, so each
        // release is wrapped and failures are summarized -- cleanup must never
        // become the failure the caller sees.
        private static void DisposeItem(ModelItem item, CatchFailureSummary failures)
        {
            if (item == null)
                return;
            try { item.Dispose(); } catch (Exception ex) { failures.Record(ex); }
        }

        private static void DisposeBox(BoundingBox3D box, CatchFailureSummary failures)
        {
            if (box == null)
                return;
            try { box.Dispose(); } catch (Exception ex) { failures.Record(ex); }
        }

        private static SpatialSearchItem BuildSpatialPreviewItem(SpatialMatch match)
        {
            return new SpatialSearchItem
            {
                DisplayName = match.Item.DisplayName,
                Path = match.Path,
                SourceFile = match.SourceFile,
                Min = new SpatialPoint { X = match.Box.Min.X, Y = match.Box.Min.Y, Z = match.Box.Min.Z },
                Max = new SpatialPoint { X = match.Box.Max.X, Y = match.Box.Max.Y, Z = match.Box.Max.Z },
            };
        }

        private sealed class SpatialMatch
        {
            public SpatialMatch(ModelItem item, string path, string sourceFile, BoundingBox3D box)
            {
                Item = item;
                Path = path;
                SourceFile = sourceFile;
                Box = box;
            }

            public ModelItem Item { get; private set; }
            public string Path { get; private set; }
            public string SourceFile { get; private set; }
            public BoundingBox3D Box { get; private set; }
        }
    }
}
