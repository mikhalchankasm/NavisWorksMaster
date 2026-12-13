using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class MeasureMinDistanceTests
{
    [Theory]
    [InlineData("A", 2, false)]
    [InlineData("B", 10, false)]
    [InlineData("A", 11, true)]
    public void AmbiguityProvidesOneHandlePerIdentityAndBoundsWhenAvailable(string side, int count, bool truncated)
    {
        var items = Enumerable.Range(0, count).Select(_ => new string('x', 3)).ToList();
        var stored = new Dictionary<string, string>();
        var preview = MeasurePathAmbiguity.Preview(side, "Meters", items, batch =>
        {
            var id = $"mh_{stored.Count}";
            stored.Add(id, Assert.Single(batch));
            return id;
        }, item => ReferenceEquals(item, items[0]) ? new BoundingBoxInfo { Min = new Point3Info { X = 3 } } : null);
        Assert.Equal(count, preview.CandidateCount);
        Assert.Equal(side, preview.Side);
        Assert.Equal("Meters", preview.DocumentUnits);
        Assert.Equal(truncated, preview.CandidatesTruncated);
        Assert.Equal(Math.Min(count, 10), stored.Count);
        Assert.Equal(stored.Count, preview.Candidates.Count);
        for (int i = 0; i < stored.Count; i++)
            Assert.Same(items[i], stored[preview.Candidates[i].MatchHandle]);
        Assert.Equal(3, preview.Candidates[0].Bounds.Min.X);
        Assert.Null(preview.Candidates[1].Bounds);
    }

    [Fact]
    public void OnlyAnActualSingleGeometryLeafCanBeIdentified()
    {
        Assert.True(MeasureMinDistanceRules.CanIdentifyMeasuredLeaf(1, true, false));
        Assert.False(MeasureMinDistanceRules.CanIdentifyMeasuredLeaf(0, true, false));
        Assert.False(MeasureMinDistanceRules.CanIdentifyMeasuredLeaf(1, true, true));
        Assert.False(MeasureMinDistanceRules.CanIdentifyMeasuredLeaf(1, false, false));
        Assert.False(MeasureMinDistanceRules.CanIdentifyMeasuredLeaf(2, true, false));
        Assert.False(MeasureMinDistanceRules.CanIdentifyMeasuredLeaf(MeasureMinDistanceRules.SeedCandidateCount, true, false));
    }

    [Fact]
    public void Validate_AcceptsExactlyOneSelectorPerSide()
    {
        Assert.Null(MeasureMinDistanceRules.Validate(new MeasureMinDistanceRequest
        {
            MatchHandleA = "mh_000001",
            PathB = "Plant.nwd / Road",
        }));

        Assert.Null(MeasureMinDistanceRules.Validate(new MeasureMinDistanceRequest
        {
            SelectionSetA = "Pipes/Main",
            SelectionSetB = "Roads",
        }));
    }

    [Fact]
    public void Validate_RejectsMissingOrMultipleSelectorsOnEitherSide()
    {
        Assert.NotNull(MeasureMinDistanceRules.Validate(null));
        Assert.Contains("Side A requires", MeasureMinDistanceRules.Validate(new MeasureMinDistanceRequest { PathB = "A" }));
        Assert.Contains("Side B requires", MeasureMinDistanceRules.Validate(new MeasureMinDistanceRequest { PathA = "A" }));
        Assert.Contains("Side A must specify only one", MeasureMinDistanceRules.Validate(new MeasureMinDistanceRequest
        {
            MatchHandleA = "mh_1",
            PathA = "A",
            PathB = "B",
        }));
        Assert.Contains("Side B must specify only one", MeasureMinDistanceRules.Validate(new MeasureMinDistanceRequest
        {
            PathA = "A",
            PathB = "B",
            SelectionSetB = "SetB",
        }));
    }

    [Fact]
    public void ComputeMetrics_ReturnsExact3DHorizontalVerticalAndMmValues()
    {
        var a = new Point3Info { X = 1.0, Y = 2.0, Z = 3.0 };
        var b = new Point3Info { X = 4.0, Y = 6.0, Z = 15.0 };

        // dx=3, dy=4 -> horizontal=5, dz=12 -> 3D distance = 13 meters = 13000 mm
        var metrics = MeasureMinDistanceRules.ComputeMetrics(a, b, 1000.0);

        Assert.Equal(13.0, metrics.DistanceDocUnits, 6);
        Assert.Equal(13000.0, metrics.DistanceMm, 4);
        Assert.Equal(3.0, metrics.DeltaXDocUnits, 6);
        Assert.Equal(4.0, metrics.DeltaYDocUnits, 6);
        Assert.Equal(12.0, metrics.DeltaZDocUnits, 6);
        Assert.Equal(5000.0, metrics.HorizontalDistanceMm, 4);
        Assert.Equal(12000.0, metrics.VerticalDistanceMm, 4);
    }

    [Fact]
    public void ComputeBboxMinDistanceDocUnits_HandlesOverlappingAndSeparatedBoxes()
    {
        var boxA = new BoundingBoxInfo
        {
            Min = new Point3Info { X = 0, Y = 0, Z = 0 },
            Max = new Point3Info { X = 10, Y = 10, Z = 10 },
        };
        var overlapping = new BoundingBoxInfo
        {
            Min = new Point3Info { X = 5, Y = 5, Z = 5 },
            Max = new Point3Info { X = 15, Y = 15, Z = 15 },
        };
        var separated = new BoundingBoxInfo
        {
            Min = new Point3Info { X = 13, Y = 14, Z = 10 },
            Max = new Point3Info { X = 20, Y = 20, Z = 20 },
        };

        Assert.Equal(0.0, MeasureMinDistanceRules.ComputeBboxMinDistanceDocUnits(boxA, overlapping).Value, 6);
        Assert.Equal(5.0, MeasureMinDistanceRules.ComputeBboxMinDistanceDocUnits(boxA, separated).Value, 6);
        Assert.Null(MeasureMinDistanceRules.ComputeBboxMinDistanceDocUnits(boxA, null));
    }

    [Fact]
    public void ServiceUsesNativeTryCalculateMinimumClearance()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "NavisHelper.sln")))
            directory = directory.Parent;
        Assert.NotNull(directory);

        var source = File.ReadAllText(Path.Combine(directory!.FullName, "NavisHelper", "Agent", "Services", "MeasureMinDistanceService.cs"));
        Assert.Contains("TryCalculateMinimumClearance(", source, StringComparison.Ordinal);
        Assert.Contains("MeasureMinDistanceRules.Validate(", source, StringComparison.Ordinal);
        Assert.Contains("ErrorCodes.TooHeavy", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_ChecksMaxSecondsAndMaxSearchRadiusMm()
    {
        Assert.NotNull(MeasureMinDistanceRules.Validate(new MeasureMinDistanceRequest { PathA = "A", PathB = "B", MaxSeconds = 0 }));
        Assert.NotNull(MeasureMinDistanceRules.Validate(new MeasureMinDistanceRequest { PathA = "A", PathB = "B", MaxSeconds = 500 }));
        Assert.NotNull(MeasureMinDistanceRules.Validate(new MeasureMinDistanceRequest { PathA = "A", PathB = "B", MaxSearchRadiusMm = -1 }));
        Assert.NotNull(MeasureMinDistanceRules.Validate(new MeasureMinDistanceRequest { PathA = "A", PathB = "B", MaxSearchRadiusMm = double.NaN }));
        Assert.Null(MeasureMinDistanceRules.Validate(new MeasureMinDistanceRequest { PathA = "A", PathB = "B", MaxSeconds = 30, MaxSearchRadiusMm = 5000 }));
    }

    [Fact]
    public void DescribeComplexityError_EnforcesDefaultPairAndHardLimits()
    {
        Assert.Null(MeasureMinDistanceRules.DescribeComplexityError(10, 500, allowHeavy: false));
        Assert.NotNull(MeasureMinDistanceRules.DescribeComplexityError(97, 16189, allowHeavy: false));
        Assert.NotNull(MeasureMinDistanceRules.DescribeComplexityError(1, 2001, allowHeavy: false));
        Assert.Null(MeasureMinDistanceRules.DescribeComplexityError(97, 16189, allowHeavy: true));
        Assert.NotNull(MeasureMinDistanceRules.DescribeComplexityError(1, 25001, allowHeavy: true));
    }

    [Fact]
    public void ComputeBboxOverlapAndClassifyContact_DistinguishesSeparatedTouchingAndOverlapping()
    {
        var boxA = new BoundingBoxInfo { Min = new Point3Info { X = 0, Y = 0, Z = 0 }, Max = new Point3Info { X = 1, Y = 1, Z = 1 } };
        var touching = new BoundingBoxInfo { Min = new Point3Info { X = 1, Y = 0, Z = 0 }, Max = new Point3Info { X = 2, Y = 1, Z = 1 } };
        var overlapping = new BoundingBoxInfo { Min = new Point3Info { X = 0.8, Y = 0.5, Z = 0.2 }, Max = new Point3Info { X = 2, Y = 2, Z = 2 } };

        Assert.Null(MeasureMinDistanceRules.ComputeBboxOverlapDepthDocUnits(boxA, touching));
        Assert.Equal(0.2, MeasureMinDistanceRules.ComputeBboxOverlapDepthDocUnits(boxA, overlapping).Value, 6);

        Assert.Equal("separated", MeasureMinDistanceRules.ClassifyContact(5.0, null));
        Assert.Equal("touching", MeasureMinDistanceRules.ClassifyContact(0.0, null));
        Assert.Equal("penetrating_or_touching", MeasureMinDistanceRules.ClassifyContact(0.0, 200.0));
    }
}
