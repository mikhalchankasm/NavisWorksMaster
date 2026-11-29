using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    /// <summary>
    /// Two-phase spatial BBox overlap planner for <c>clash_bbox_pair_plan</c> (#557):
    /// Phase 1 walks each participating root once on the UI thread (fixed depth up to 12 or
    /// penultimate leaf-parent level) copying boxes into compact value-type structs and
    /// immediately disposing native ModelItem / BoundingBox3D wrappers.
    /// Phase 2 runs a pure-C# flat BVH dual-tree overlap query per root pair with tolerance,
    /// returning exact nearby element pair counts without early exit at count=1.
    /// </summary>
    internal sealed class ClashBboxSpatialPlannerService
    {
        internal sealed class RootInput
        {
            public ModelItem Item { get; set; }
            public BoundingBox3D RootBox { get; set; }
            public ClashBboxRootItem Info { get; set; }
        }

        internal sealed class SpatialPlanExecution
        {
            public int IndexedElementCount { get; set; }
            public bool StoppedByCandidateLimit { get; set; }
        }

        public SpatialPlanExecution EvaluatePairs(
            IList<RootInput> roots,
            string targetRootName,
            string levelMode,
            int refineDepth,
            double toleranceUnits,
            int maxCandidatePairs,
            bool includeRejected,
            Func<ClashBboxRootItem, string, bool> matchesTargetRoot,
            Func<ModelItem, ModelItem, bool> isAncestorOrDescendant,
            ClashBboxPairPlanResponse fullResponse)
        {
            var execution = new SpatialPlanExecution();
            if (roots == null || roots.Count < 2)
                return execution;

            var rootPairCandidates = new List<Tuple<int, int>>();
            var participatingRoots = new bool[roots.Count];

            // Pre-filter root pairs by root AABB, targetRootName, and ancestor/descendant first,
            // so roots with zero overlapping partners never need subtree extraction.
            for (var i = 0; i < roots.Count; i++)
            {
                var a = roots[i];
                for (var j = i + 1; j < roots.Count; j++)
                {
                    fullResponse.RootPairCount++;
                    var b = roots[j];
                    if (!string.IsNullOrWhiteSpace(targetRootName) &&
                        !matchesTargetRoot(a == null ? null : a.Info, targetRootName) &&
                        !matchesTargetRoot(b == null ? null : b.Info, targetRootName))
                    {
                        fullResponse.TargetFilteredPairCount++;
                        continue;
                    }

                    if (isAncestorOrDescendant(a == null ? null : a.Item, b == null ? null : b.Item))
                    {
                        RecordRejected(fullResponse, a, b, "ancestor_descendant", string.Empty, includeRejected);
                        continue;
                    }

                    if (a == null || b == null || a.RootBox == null || b.RootBox == null || a.RootBox.IsEmpty || b.RootBox.IsEmpty)
                    {
                        RecordRejected(fullResponse, a, b, "missing_root_bbox", string.Empty, includeRejected);
                        continue;
                    }

                    if (!RootBoxesOverlap(a.RootBox, b.RootBox, toleranceUnits))
                    {
                        RecordRejected(fullResponse, a, b, "root_bbox_disjoint", string.Empty, includeRejected);
                        continue;
                    }

                    participatingRoots[i] = true;
                    participatingRoots[j] = true;
                    rootPairCandidates.Add(Tuple.Create(i, j));
                }
            }

            if (rootPairCandidates.Count == 0)
                return execution;

            // Phase 1: extract compact value-type boxes once per participating root.
            var extractedBoxes = new List<IndexedElementBox>();
            var isPenultimate = string.Equals(levelMode, ClashBboxOptionHelper.LevelModePenultimate, StringComparison.OrdinalIgnoreCase);

            using (var failures = new CatchFailureSummary("Clash spatial bbox extraction cleanup", "Clash"))
            {
                for (var rootIndex = 0; rootIndex < roots.Count; rootIndex++)
                {
                    if (!participatingRoots[rootIndex])
                        continue;

                    EnsureWithinDeadline("extracting boxes for root " + (rootIndex + 1).ToString(CultureInfo.InvariantCulture));
                    var rootItem = roots[rootIndex].Item;
                    if (rootItem == null)
                        continue;

                    if (isPenultimate)
                        ExtractPenultimateBoxes(rootItem, rootIndex, extractedBoxes, failures);
                    else
                        ExtractFixedDepthBoxes(rootItem, rootIndex, refineDepth, extractedBoxes, failures);
                }
            }

            execution.IndexedElementCount = extractedBoxes.Count;

            // Phase 2: pure-C# flat BVH build + dual-tree overlap counting.
            var index = SpatialBboxOverlapIndex.Build(roots.Count, extractedBoxes);
            var pairResults = index.QueryPairs(
                rootPairCandidates,
                toleranceUnits,
                () =>
                {
                    var deadline = HostRequestDeadline.Current;
                    return deadline != null && deadline.Expired;
                });

            foreach (var overlap in pairResults)
            {
                if (overlap.StoppedByBudget)
                {
                    throw new AgentCommandException(
                        ErrorCodes.RequestTimeout,
                        "clash_bbox_pair_plan exceeded the host request deadline during spatial index overlap evaluation. Narrow rootNames/targetRootName or use background=true.");
                }

                var a = roots[overlap.RootA];
                var b = roots[overlap.RootB];
                if (overlap.ProximityPairCount > 0)
                {
                    fullResponse.CandidatePairCount++;
                    fullResponse.CandidatePairs.Add(new ClashBboxCandidatePair
                    {
                        Index = fullResponse.CandidatePairCount,
                        A = a.Info,
                        B = b.Info,
                        CheckedChildPairCount = overlap.CheckedPairCount,
                        ChildIntersectingPairCount = overlap.ProximityPairCount,
                        ProximityPairCount = overlap.ProximityPairCount,
                        DistinctElementsACount = overlap.DistinctElementsACount,
                        DistinctElementsBCount = overlap.DistinctElementsBCount,
                        Reason = isPenultimate ? "penultimate_spatial_bbox_intersects" : "spatial_bbox_intersects",
                    });

                    if (fullResponse.CandidatePairCount >= maxCandidatePairs)
                    {
                        execution.StoppedByCandidateLimit = true;
                        fullResponse.CandidatePairsTruncated = true;
                        fullResponse.Warnings.Add("Candidate pair limit reached; increase maxCandidatePairs to continue scanning.");
                        break;
                    }
                }
                else
                {
                    var reason = index.GetElementCount(overlap.RootA) == 0 || index.GetElementCount(overlap.RootB) == 0
                        ? "missing_element_bbox"
                        : "refined_bbox_disjoint";
                    RecordRejected(fullResponse, a, b, reason, string.Empty, includeRejected);
                }
            }

            return execution;
        }

        private static void ExtractFixedDepthBoxes(
            ModelItem rootItem,
            int rootIndex,
            int targetDepth,
            List<IndexedElementBox> output,
            CatchFailureSummary failures)
        {
            if (targetDepth <= 0)
            {
                TryAppendBox(rootItem, rootIndex, output, failures);
                return;
            }

            var stack = new Stack<DepthFrame>();
            stack.Push(new DepthFrame(rootItem, 0, isRoot: true));
            var steps = 0;

            while (stack.Count > 0)
            {
                steps++;
                if ((steps & 1023) == 0)
                    EnsureWithinDeadline("extracting fixed-depth boxes");

                var frame = stack.Pop();
                var item = frame.Item;
                try
                {
                    if (frame.Depth >= targetDepth)
                    {
                        TryAppendBox(item, rootIndex, output, failures);
                        continue;
                    }

                    var children = EnumerateChildrenSafe(item, failures);
                    if (children.Count == 0)
                    {
                        TryAppendBox(item, rootIndex, output, failures);
                        continue;
                    }

                    for (var i = children.Count - 1; i >= 0; i--)
                        stack.Push(new DepthFrame(children[i], frame.Depth + 1, isRoot: false));
                }
                finally
                {
                    if (!frame.IsRoot)
                        DisposeItem(item, failures);
                }
            }
        }

        private static void ExtractPenultimateBoxes(
            ModelItem rootItem,
            int rootIndex,
            List<IndexedElementBox> output,
            CatchFailureSummary failures)
        {
            var stack = new Stack<DepthFrame>();
            stack.Push(new DepthFrame(rootItem, 0, isRoot: true));
            var steps = 0;

            while (stack.Count > 0)
            {
                steps++;
                if ((steps & 1023) == 0)
                    EnsureWithinDeadline("extracting penultimate boxes");

                var frame = stack.Pop();
                var item = frame.Item;
                try
                {
                    var children = EnumerateChildrenSafe(item, failures);
                    if (children.Count == 0)
                    {
                        TryAppendBox(item, rootIndex, output, failures);
                        continue;
                    }

                    var containerChildren = new List<ModelItem>();
                    var leafChildren = new List<ModelItem>();
                    for (var i = 0; i < children.Count; i++)
                    {
                        var child = children[i];
                        if (HasAnyChild(child, failures))
                            containerChildren.Add(child);
                        else
                            leafChildren.Add(child);
                    }

                    if (containerChildren.Count == 0)
                    {
                        // Every child is a leaf -> current item is a penultimate element.
                        TryAppendBox(item, rootIndex, output, failures);
                        for (var i = 0; i < leafChildren.Count; i++)
                            DisposeItem(leafChildren[i], failures);
                    }
                    else
                    {
                        // Mixed container: record direct leaf children as elements and keep descending into containers.
                        for (var i = 0; i < leafChildren.Count; i++)
                        {
                            TryAppendBox(leafChildren[i], rootIndex, output, failures);
                            DisposeItem(leafChildren[i], failures);
                        }
                        for (var i = containerChildren.Count - 1; i >= 0; i--)
                            stack.Push(new DepthFrame(containerChildren[i], frame.Depth + 1, isRoot: false));
                    }
                }
                finally
                {
                    if (!frame.IsRoot)
                        DisposeItem(item, failures);
                }
            }
        }

        private static bool HasAnyChild(ModelItem item, CatchFailureSummary failures)
        {
            if (item == null)
                return false;
            var children = item.Children;
            if (children == null)
                return false;
            try
            {
                var enumerator = children.GetEnumerator();
                try
                {
                    if (!enumerator.MoveNext())
                        return false;
                    var first = enumerator.Current;
                    if (first != null)
                        DisposeItem(first, failures);
                    return true;
                }
                finally
                {
                    if (enumerator is IDisposable disposableEnum)
                    {
                        try { disposableEnum.Dispose(); }
                        catch (Exception ex) { failures.Record(ex); }
                    }
                }
            }
            finally
            {
                if (children is IDisposable disposableChildren)
                {
                    try { disposableChildren.Dispose(); }
                    catch (Exception ex) { failures.Record(ex); }
                }
            }
        }

        private static List<ModelItem> EnumerateChildrenSafe(ModelItem item, CatchFailureSummary failures)
        {
            var result = new List<ModelItem>();
            if (item == null)
                return result;
            var children = item.Children;
            if (children == null)
                return result;
            try
            {
                foreach (ModelItem child in children)
                {
                    if (child != null)
                        result.Add(child);
                }
            }
            finally
            {
                if (children is IDisposable disposable)
                {
                    try { disposable.Dispose(); }
                    catch (Exception ex) { failures.Record(ex); }
                }
            }
            return result;
        }

        private static void TryAppendBox(
            ModelItem item,
            int rootIndex,
            List<IndexedElementBox> output,
            CatchFailureSummary failures)
        {
            if (item == null)
                return;
            BoundingBox3D box = null;
            try
            {
                box = item.BoundingBox();
                if (box == null || box.IsEmpty)
                    return;
                var min = box.Min;
                var max = box.Max;
                if (min == null || max == null)
                    return;
                if (double.IsNaN(min.X) || double.IsInfinity(min.X) ||
                    double.IsNaN(max.X) || double.IsInfinity(max.X))
                    return;
                output.Add(new IndexedElementBox(rootIndex, 0, min.X, min.Y, min.Z, max.X, max.Y, max.Z));
            }
            catch (Exception ex)
            {
                failures.Record(ex);
            }
            finally
            {
                if (box != null)
                {
                    try { box.Dispose(); }
                    catch (Exception ex) { failures.Record(ex); }
                }
            }
        }

        private static void DisposeItem(ModelItem item, CatchFailureSummary failures)
        {
            if (item == null)
                return;
            try { item.Dispose(); }
            catch (Exception ex) { failures.Record(ex); }
        }

        private static bool RootBoxesOverlap(BoundingBox3D a, BoundingBox3D b, double tol)
        {
            return a.Min.X - tol <= b.Max.X && a.Max.X + tol >= b.Min.X &&
                   a.Min.Y - tol <= b.Max.Y && a.Max.Y + tol >= b.Min.Y &&
                   a.Min.Z - tol <= b.Max.Z && a.Max.Z + tol >= b.Min.Z;
        }

        private static void RecordRejected(
            ClashBboxPairPlanResponse response,
            RootInput a,
            RootInput b,
            string reason,
            string warning,
            bool includeRejected)
        {
            response.SkippedPairCount++;
            int current;
            response.SkippedReasonCounts[reason] = response.SkippedReasonCounts.TryGetValue(reason, out current)
                ? current + 1
                : 1;
            if (!string.IsNullOrWhiteSpace(warning))
                response.Warnings.Add(warning);
            if (includeRejected)
            {
                response.RejectedPairs.Add(new ClashBboxRejectedPair
                {
                    Index = response.SkippedPairCount,
                    A = a == null ? null : a.Info,
                    B = b == null ? null : b.Info,
                    Reason = reason,
                    Warning = warning,
                });
            }
        }

        private static void EnsureWithinDeadline(string stage)
        {
            var deadline = HostRequestDeadline.Current;
            if (deadline != null && deadline.Expired)
            {
                throw new AgentCommandException(
                    ErrorCodes.RequestTimeout,
                    "clash_bbox_pair_plan exceeded the host request deadline while " + stage + ". Narrow rootNames/targetRootName or use background=true.");
            }
        }

        private struct DepthFrame
        {
            public DepthFrame(ModelItem item, int depth, bool isRoot)
            {
                Item = item;
                Depth = depth;
                IsRoot = isRoot;
            }

            public ModelItem Item;
            public int Depth;
            public bool IsRoot;
        }
    }
}
