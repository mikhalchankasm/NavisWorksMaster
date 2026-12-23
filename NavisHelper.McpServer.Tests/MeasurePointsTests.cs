using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class MeasurePointsTests
{
    private readonly MeasurePointsTools _tools = new();

    [Fact]
    public void SeparateDistanceModesAndProjection()
    {
        double[][] p = [[0,0,0], [3,4,0], [3,4,12]];
        Assert.Equal(5000d, _tools.MeasurePoints("distance", p[..2], "m").Total);
        Assert.Equal(30d, _tools.MeasurePoints("distance", p[..2], "cm", "x").Total);
        Assert.Equal(new[] { 5d, 13d }, _tools.MeasurePoints("many", p).Values);
        Assert.Equal(17d, _tools.MeasurePoints("path", p).Total);
        Assert.Equal(18d, _tools.MeasurePoints("pairs", [..p, p[0]]).Total);
        Assert.Equal(90d, _tools.MeasurePoints("angle", p).Values.Single(), 9);
    }

    [Fact]
    public void ComputesClosedVerticalAreaAndTranslatedArea()
    {
        double[][] points = [[1,0,0], [1,2,0], [1,2,3], [1,0,3], [1,0,0]];
        Assert.Equal(6000000d, _tools.MeasurePoints("area", points, "m").Values.Single());
        var shifted = points.Select(p => p.Select(v => v + 1e11).ToArray()).ToArray();
        Assert.Equal(6d, _tools.MeasurePoints("area", shifted).Values.Single());
        Assert.Equal(3d, _tools.MeasurePoints("area", [[0,0,0],[2,0,0],[2,1,0],[1,1,0],[1,2,0],[0,2,0]]).Values.Single());
    }

    [Fact]
    public void RejectsInvalidGeometry()
    {
        Assert.Throws<ArgumentException>(() => _tools.MeasurePoints("angle", [[0,0,0],[0,0,0],[2,0,0]]));
        Assert.Throws<ArgumentException>(() => _tools.MeasurePoints("area", [[0,0,0],[1,0,0],[1,1,0],[0,1,1]]));
        Assert.Throws<ArgumentException>(() => _tools.MeasurePoints("area", [[0,0,0],[3,3,0],[2,0,0],[0,1,0]]));
        Assert.Throws<ArgumentException>(() => _tools.MeasurePoints("distance", [[double.NaN,0,0],[3,3,0]]));
        Assert.Throws<ArgumentException>(() => _tools.MeasurePoints("pairs", [[0,0,0],[1,0,0],[2,0,0]]));
    }
}
