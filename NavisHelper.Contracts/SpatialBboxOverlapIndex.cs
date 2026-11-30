using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    public struct IndexedElementBox
    {
        public int RootIndex;
        public int ElementIndex;
        public double MinX;
        public double MinY;
        public double MinZ;
        public double MaxX;
        public double MaxY;
        public double MaxZ;

        public IndexedElementBox(
            int rootIndex,
            int elementIndex,
            double minX,
            double minY,
            double minZ,
            double maxX,
            double maxY,
            double maxZ)
        {
            RootIndex = rootIndex;
            ElementIndex = elementIndex;
            MinX = minX;
            MinY = minY;
            MinZ = minZ;
            MaxX = maxX;
            MaxY = maxY;
            MaxZ = maxZ;
        }
    }

    public sealed class SpatialBboxPairOverlap
    {
        public int RootA { get; set; }
        public int RootB { get; set; }
        public int ProximityPairCount { get; set; }
        public int DistinctElementsACount { get; set; }
        public int DistinctElementsBCount { get; set; }
        public int CheckedPairCount { get; set; }
        public bool StoppedByBudget { get; set; }
    }

    /// <summary>
    /// Pure-C# flat BVH per root + dual-tree traversal engine for exact AABB overlap
    /// and proximity counting with an arbitrary tolerance. Zero native references;
    /// deterministic and exact relative to O(N*M) brute force.
    /// </summary>
    public sealed class SpatialBboxOverlapIndex
    {
        private const int LeafMaxItems = 8;

        private readonly RootBvh[] _rootTrees;
        private readonly int _maxElementsInAnyRoot;

        private SpatialBboxOverlapIndex(RootBvh[] rootTrees, int maxElementsInAnyRoot)
        {
            _rootTrees = rootTrees;
            _maxElementsInAnyRoot = maxElementsInAnyRoot;
        }

        public int RootCount
        {
            get { return _rootTrees.Length; }
        }

        public static SpatialBboxOverlapIndex Build(int rootCount, IList<IndexedElementBox> boxes)
        {
            if (rootCount < 0)
                throw new ArgumentOutOfRangeException(nameof(rootCount));

            var buckets = new List<IndexedElementBox>[rootCount];
            for (var i = 0; i < rootCount; i++)
                buckets[i] = new List<IndexedElementBox>();

            if (boxes != null)
            {
                for (var i = 0; i < boxes.Count; i++)
                {
                    var box = boxes[i];
                    if (box.RootIndex >= 0 && box.RootIndex < rootCount)
                    {
                        var list = buckets[box.RootIndex];
                        box.ElementIndex = list.Count;
                        list.Add(box);
                    }
                }
            }

            var trees = new RootBvh[rootCount];
            var maxElements = 0;
            for (var i = 0; i < rootCount; i++)
            {
                var arr = buckets[i].ToArray();
                if (arr.Length > maxElements)
                    maxElements = arr.Length;
                trees[i] = BuildTree(arr);
            }

            return new SpatialBboxOverlapIndex(trees, maxElements);
        }

        public int GetElementCount(int rootIndex)
        {
            if (rootIndex < 0 || rootIndex >= _rootTrees.Length)
                return 0;
            return _rootTrees[rootIndex].Boxes.Length;
        }

        public SpatialBboxPairOverlap QueryPair(
            int rootA,
            int rootB,
            double tolerance,
            Func<bool> shouldStop = null)
        {
            var stampA = _maxElementsInAnyRoot > 0 ? new int[_maxElementsInAnyRoot] : Array.Empty<int>();
            var stampB = _maxElementsInAnyRoot > 0 ? new int[_maxElementsInAnyRoot] : Array.Empty<int>();
            var stamp = 1;
            return QueryPairWithScratch(rootA, rootB, tolerance, stampA, stampB, ref stamp, shouldStop);
        }

        public List<SpatialBboxPairOverlap> QueryPairs(
            IList<Tuple<int, int>> candidateRootPairs,
            double tolerance,
            Func<bool> shouldStop = null)
        {
            var results = new List<SpatialBboxPairOverlap>(candidateRootPairs == null ? 0 : candidateRootPairs.Count);
            if (candidateRootPairs == null || candidateRootPairs.Count == 0)
                return results;

            var stampA = _maxElementsInAnyRoot > 0 ? new int[_maxElementsInAnyRoot] : Array.Empty<int>();
            var stampB = _maxElementsInAnyRoot > 0 ? new int[_maxElementsInAnyRoot] : Array.Empty<int>();
            var stamp = 0;

            for (var i = 0; i < candidateRootPairs.Count; i++)
            {
                if (shouldStop != null && shouldStop())
                {
                    results.Add(new SpatialBboxPairOverlap
                    {
                        RootA = candidateRootPairs[i].Item1,
                        RootB = candidateRootPairs[i].Item2,
                        StoppedByBudget = true,
                    });
                    break;
                }

                stamp++;
                if (stamp == int.MaxValue)
                {
                    Array.Clear(stampA, 0, stampA.Length);
                    Array.Clear(stampB, 0, stampB.Length);
                    stamp = 1;
                }

                var pair = candidateRootPairs[i];
                results.Add(QueryPairWithScratch(pair.Item1, pair.Item2, tolerance, stampA, stampB, ref stamp, shouldStop));
            }

            return results;
        }

        private SpatialBboxPairOverlap QueryPairWithScratch(
            int rootA,
            int rootB,
            double tolerance,
            int[] stampA,
            int[] stampB,
            ref int stamp,
            Func<bool> shouldStop)
        {
            var result = new SpatialBboxPairOverlap
            {
                RootA = rootA,
                RootB = rootB,
            };
            if (rootA < 0 || rootA >= _rootTrees.Length || rootB < 0 || rootB >= _rootTrees.Length)
                return result;

            var treeA = _rootTrees[rootA];
            var treeB = _rootTrees[rootB];
            if (treeA.Nodes.Length == 0 || treeB.Nodes.Length == 0)
                return result;

            var tol = tolerance < 0 ? 0 : tolerance;
            var stack = new Stack<NodePair>(64);
            stack.Push(new NodePair(0, 0));

            long proximityCount = 0;
            var distinctA = 0;
            var distinctB = 0;
            long checkedPairs = 0;
            var iterations = 0;

            while (stack.Count > 0)
            {
                iterations++;
                if ((iterations & 1023) == 0 && shouldStop != null && shouldStop())
                {
                    result.StoppedByBudget = true;
                    break;
                }

                var pair = stack.Pop();
                var nodeA = treeA.Nodes[pair.NodeA];
                var nodeB = treeB.Nodes[pair.NodeB];

                if (!BoundsOverlap(nodeA, nodeB, tol))
                    continue;

                var aIsLeaf = nodeA.Left < 0;
                var bIsLeaf = nodeB.Left < 0;

                if (aIsLeaf && bIsLeaf)
                {
                    var endA = nodeA.Start + nodeA.Count;
                    var endB = nodeB.Start + nodeB.Count;
                    for (var ia = nodeA.Start; ia < endA; ia++)
                    {
                        var boxA = treeA.Boxes[ia];
                        for (var ib = nodeB.Start; ib < endB; ib++)
                        {
                            checkedPairs++;
                            var boxB = treeB.Boxes[ib];
                            if (BoxesOverlap(boxA, boxB, tol))
                            {
                                proximityCount++;
                                if (stampA[boxA.ElementIndex] != stamp)
                                {
                                    stampA[boxA.ElementIndex] = stamp;
                                    distinctA++;
                                }
                                if (stampB[boxB.ElementIndex] != stamp)
                                {
                                    stampB[boxB.ElementIndex] = stamp;
                                    distinctB++;
                                }
                            }
                        }
                    }
                }
                else if (aIsLeaf || (!bIsLeaf && SurfaceMeasure(nodeB) > SurfaceMeasure(nodeA)))
                {
                    stack.Push(new NodePair(pair.NodeA, nodeB.Right));
                    stack.Push(new NodePair(pair.NodeA, nodeB.Left));
                }
                else
                {
                    stack.Push(new NodePair(nodeA.Right, pair.NodeB));
                    stack.Push(new NodePair(nodeA.Left, pair.NodeB));
                }
            }

            result.ProximityPairCount = proximityCount > int.MaxValue ? int.MaxValue : (int)proximityCount;
            result.DistinctElementsACount = distinctA;
            result.DistinctElementsBCount = distinctB;
            result.CheckedPairCount = checkedPairs > int.MaxValue ? int.MaxValue : (int)checkedPairs;
            return result;
        }

        public static bool BoxesOverlap(IndexedElementBox a, IndexedElementBox b, double tol)
        {
            return a.MinX - tol <= b.MaxX && a.MaxX + tol >= b.MinX &&
                   a.MinY - tol <= b.MaxY && a.MaxY + tol >= b.MinY &&
                   a.MinZ - tol <= b.MaxZ && a.MaxZ + tol >= b.MinZ;
        }

        private static bool BoundsOverlap(BvhNode a, BvhNode b, double tol)
        {
            return a.MinX - tol <= b.MaxX && a.MaxX + tol >= b.MinX &&
                   a.MinY - tol <= b.MaxY && a.MaxY + tol >= b.MinY &&
                   a.MinZ - tol <= b.MaxZ && a.MaxZ + tol >= b.MinZ;
        }

        private static double SurfaceMeasure(BvhNode n)
        {
            var dx = n.MaxX - n.MinX;
            var dy = n.MaxY - n.MinY;
            var dz = n.MaxZ - n.MinZ;
            return dx + dy + dz;
        }

        private static RootBvh BuildTree(IndexedElementBox[] boxes)
        {
            if (boxes.Length == 0)
                return new RootBvh(boxes, Array.Empty<BvhNode>());

            var nodes = new List<BvhNode>(Math.Max(1, boxes.Length / 2));
            nodes.Add(default(BvhNode));

            var buildStack = new Stack<BuildTask>(64);
            buildStack.Push(new BuildTask(0, 0, boxes.Length));

            while (buildStack.Count > 0)
            {
                var task = buildStack.Pop();
                var start = task.Start;
                var count = task.Count;
                var end = start + count;

                var minX = double.PositiveInfinity;
                var minY = double.PositiveInfinity;
                var minZ = double.PositiveInfinity;
                var maxX = double.NegativeInfinity;
                var maxY = double.NegativeInfinity;
                var maxZ = double.NegativeInfinity;

                var cMinX = double.PositiveInfinity;
                var cMinY = double.PositiveInfinity;
                var cMinZ = double.PositiveInfinity;
                var cMaxX = double.NegativeInfinity;
                var cMaxY = double.NegativeInfinity;
                var cMaxZ = double.NegativeInfinity;

                for (var i = start; i < end; i++)
                {
                    var b = boxes[i];
                    if (b.MinX < minX) minX = b.MinX;
                    if (b.MinY < minY) minY = b.MinY;
                    if (b.MinZ < minZ) minZ = b.MinZ;
                    if (b.MaxX > maxX) maxX = b.MaxX;
                    if (b.MaxY > maxY) maxY = b.MaxY;
                    if (b.MaxZ > maxZ) maxZ = b.MaxZ;

                    var cx = 0.5 * (b.MinX + b.MaxX);
                    var cy = 0.5 * (b.MinY + b.MaxY);
                    var cz = 0.5 * (b.MinZ + b.MaxZ);
                    if (cx < cMinX) cMinX = cx;
                    if (cy < cMinY) cMinY = cy;
                    if (cz < cMinZ) cMinZ = cz;
                    if (cx > cMaxX) cMaxX = cx;
                    if (cy > cMaxY) cMaxY = cy;
                    if (cz > cMaxZ) cMaxZ = cz;
                }

                if (count <= LeafMaxItems)
                {
                    nodes[task.NodeIndex] = new BvhNode
                    {
                        MinX = minX, MinY = minY, MinZ = minZ,
                        MaxX = maxX, MaxY = maxY, MaxZ = maxZ,
                        Left = -1, Right = -1,
                        Start = start, Count = count,
                    };
                    continue;
                }

                var ex = cMaxX - cMinX;
                var ey = cMaxY - cMinY;
                var ez = cMaxZ - cMinZ;
                var axis = 0;
                if (ey > ex && ey >= ez) axis = 1;
                else if (ez > ex && ez > ey) axis = 2;

                var midVal = axis == 0
                    ? 0.5 * (cMinX + cMaxX)
                    : (axis == 1 ? 0.5 * (cMinY + cMaxY) : 0.5 * (cMinZ + cMaxZ));

                var split = PartitionByCentroid(boxes, start, end, axis, midVal);
                if (split <= start || split >= end)
                    split = start + (count / 2);

                var leftIdx = nodes.Count;
                nodes.Add(default(BvhNode));
                var rightIdx = nodes.Count;
                nodes.Add(default(BvhNode));

                nodes[task.NodeIndex] = new BvhNode
                {
                    MinX = minX, MinY = minY, MinZ = minZ,
                    MaxX = maxX, MaxY = maxY, MaxZ = maxZ,
                    Left = leftIdx, Right = rightIdx,
                    Start = start, Count = count,
                };

                buildStack.Push(new BuildTask(rightIdx, split, end - split));
                buildStack.Push(new BuildTask(leftIdx, start, split - start));
            }

            return new RootBvh(boxes, nodes.ToArray());
        }

        private static int PartitionByCentroid(IndexedElementBox[] boxes, int start, int end, int axis, double pivot)
        {
            var i = start;
            var j = end - 1;
            while (i <= j)
            {
                var b = boxes[i];
                var c = axis == 0
                    ? 0.5 * (b.MinX + b.MaxX)
                    : (axis == 1 ? 0.5 * (b.MinY + b.MaxY) : 0.5 * (b.MinZ + b.MaxZ));
                if (c < pivot)
                {
                    i++;
                }
                else
                {
                    var tmp = boxes[i];
                    boxes[i] = boxes[j];
                    boxes[j] = tmp;
                    j--;
                }
            }
            return i;
        }

        private sealed class RootBvh
        {
            public RootBvh(IndexedElementBox[] boxes, BvhNode[] nodes)
            {
                Boxes = boxes;
                Nodes = nodes;
            }

            public IndexedElementBox[] Boxes { get; private set; }
            public BvhNode[] Nodes { get; private set; }
        }

        private struct BvhNode
        {
            public double MinX;
            public double MinY;
            public double MinZ;
            public double MaxX;
            public double MaxY;
            public double MaxZ;
            public int Left;
            public int Right;
            public int Start;
            public int Count;
        }

        private struct NodePair
        {
            public int NodeA;
            public int NodeB;

            public NodePair(int nodeA, int nodeB)
            {
                NodeA = nodeA;
                NodeB = nodeB;
            }
        }

        private struct BuildTask
        {
            public int NodeIndex;
            public int Start;
            public int Count;

            public BuildTask(int nodeIndex, int start, int count)
            {
                NodeIndex = nodeIndex;
                Start = start;
                Count = count;
            }
        }
    }
}
