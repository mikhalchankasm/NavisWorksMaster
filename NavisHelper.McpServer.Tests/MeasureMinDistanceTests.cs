using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class MeasureMinDistanceTests
{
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
    }
}
