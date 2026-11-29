using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class SpatialBboxOverlapIndexTests
{
    [Fact]
    public void NormalizeLevelModeAndSpatialIndexRoutingWork()
    {
        Assert.Equal("fixed_depth", ClashBboxOptionHelper.NormalizeLevelMode(null));
        Assert.Equal("fixed_depth", ClashBboxOptionHelper.NormalizeLevelMode("depth"));
        Assert.Equal("penultimate", ClashBboxOptionHelper.NormalizeLevelMode("penultimate"));
        Assert.Equal("penultimate", ClashBboxOptionHelper.NormalizeLevelMode("leaf_parent"));
        Assert.Null(ClashBboxOptionHelper.NormalizeLevelMode("unknown"));

        Assert.False(ClashBboxOptionHelper.ShouldUseSpatialIndex("fixed_depth", 2, false));
        Assert.True(ClashBboxOptionHelper.ShouldUseSpatialIndex("fixed_depth", 3, false));
        Assert.True(ClashBboxOptionHelper.ShouldUseSpatialIndex("penultimate", 1, false));
        Assert.True(ClashBboxOptionHelper.ShouldUseSpatialIndex("fixed_depth", 1, true));
    }

    [Fact]
    public void BvhOverlapMatchesBruteForceExactlyAcrossRandomizedMultiRootScenes()
    {
        var rng = new Random(42557);
        const int rootCount = 6;
        const int boxesPerRoot = 120;
        var allBoxes = new List<IndexedElementBox>(rootCount * boxesPerRoot);
        var perRoot = new List<IndexedElementBox>[rootCount];

        for (var r = 0; r < rootCount; r++)
        {
            perRoot[r] = new List<IndexedElementBox>(boxesPerRoot);
            var offsetX = (r % 3) * 15.0;
            var offsetY = (r / 3) * 15.0;
            for (var i = 0; i < boxesPerRoot; i++)
            {
                var x = offsetX + rng.NextDouble() * 25.0;
                var y = offsetY + rng.NextDouble() * 25.0;
                var z = rng.NextDouble() * 10.0;
                var dx = 0.2 + rng.NextDouble() * 2.5;
                var dy = 0.2 + rng.NextDouble() * 2.5;
                var dz = 0.2 + rng.NextDouble() * 2.0;
                var box = new IndexedElementBox(r, i, x, y, z, x + dx, y + dy, z + dz);
                perRoot[r].Add(box);
                allBoxes.Add(box);
            }
        }

        var index = SpatialBboxOverlapIndex.Build(rootCount, allBoxes);
        var pairs = new List<Tuple<int, int>>();
        for (var a = 0; a < rootCount; a++)
            for (var b = a + 1; b < rootCount; b++)
                pairs.Add(Tuple.Create(a, b));

        foreach (var tol in new[] { 0.0, 0.25, 1.5 })
        {
            var results = index.QueryPairs(pairs, tol);
            Assert.Equal(pairs.Count, results.Count);

            var totalChecked = 0;
            var totalBrute = 0;
            for (var p = 0; p < pairs.Count; p++)
            {
                var rA = pairs[p].Item1;
                var rB = pairs[p].Item2;
                var boxesA = perRoot[rA];
                var boxesB = perRoot[rB];

                var bruteCount = 0;
                var hitA = new HashSet<int>();
                var hitB = new HashSet<int>();
                for (var ia = 0; ia < boxesA.Count; ia++)
                {
                    for (var ib = 0; ib < boxesB.Count; ib++)
                    {
                        totalBrute++;
                        if (SpatialBboxOverlapIndex.BoxesOverlap(boxesA[ia], boxesB[ib], tol))
                        {
                            bruteCount++;
                            hitA.Add(ia);
                            hitB.Add(ib);
                        }
                    }
                }

                var actual = results[p];
                Assert.False(actual.StoppedByBudget);
                Assert.Equal(bruteCount, actual.ProximityPairCount);
                Assert.Equal(hitA.Count, actual.DistinctElementsACount);
                Assert.Equal(hitB.Count, actual.DistinctElementsBCount);
                totalChecked += actual.CheckedPairCount;
            }

            // Prove BVH pruned the majority of non-overlapping comparisons.
            Assert.True(totalChecked < totalBrute / 2,
                $"Expected BVH pruning (< {totalBrute / 2}), checked {totalChecked} of {totalBrute}.");
        }
    }

    [Fact]
    public void LongCorridorRootsWithDisjointElementsAreRejectedDespiteOverlappingRootBounds()
    {
        // Two L-shaped / diagonal pipe racks spanning [0..100, 0..100] whose root AABBs
        // completely overlap, yet their actual elements are separated by 10m everywhere.
        var boxes = new List<IndexedElementBox>();
        for (var i = 0; i < 40; i++)
        {
            // Root 0 along bottom & left edges
            boxes.Add(new IndexedElementBox(0, i, i * 2.5, 0, 0, i * 2.5 + 1.0, 1.0, 1.0));
            // Root 1 along top & right edges (min separation >= 80m on one axis)
            boxes.Add(new IndexedElementBox(1, i, i * 2.5, 98.0, 0, i * 2.5 + 1.0, 99.0, 1.0));
        }

        var index = SpatialBboxOverlapIndex.Build(2, boxes);
        var overlap = index.QueryPair(0, 1, tolerance: 0.5);
        Assert.Equal(0, overlap.ProximityPairCount);
        Assert.Equal(0, overlap.DistinctElementsACount);
        Assert.Equal(0, overlap.DistinctElementsBCount);
        Assert.Equal(0, overlap.CheckedPairCount); // Pruned at root BVH nodes!
    }
}
