using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class MeasurePointsTests
{
    private readonly MeasurePointsTools _tools = new();

    [Fact]
    public void AreaDoesNotDependOnStartVertexOrExtremeCoordinateSpread()
    {
        double[][] triangle = [[1e15,1e15,0],[0,0,0],[0.1,0,0]];
        Assert.Equal(5e13, _tools.MeasurePoints("area", triangle).Values.Single(), 0.01);
        double[][] tilted = [[0,0,0],[1e11,1e11,1e11],[0,1,6]];
        Assert.Equal(Math.Sqrt(62) * 5e10, _tools.MeasurePoints("area", tilted).Values.Single(), 0.001);
        double[][] nearZero = [[double.Epsilon,0,0],[1e15,0,0],[0,1,0]];
        Assert.Equal(5e14, _tools.MeasurePoints("area", nearZero).Values.Single(), 0.1);
    }

    [Fact]
    public void NonAdjacentVertexOnDiagonalIsAlwaysRejected()
    {
        double[][] polygon = [[-0.4,10,0],[0,0,0],[10,10,0],[10,20,0],[1,1,0]];
        for (var i = 0; i < polygon.Length; i++)
        {
            Assert.Throws<ArgumentException>(() => _tools.MeasurePoints("area", polygon));
            polygon = [..polygon[1..], polygon[0]];
        }
    }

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
    public void PreservesLocalPrecisionAndChecksTopologyBeforeUnitConversion()
    {
        var pairs = _tools.MeasurePoints("pairs", [[1e15,0,0], [1e15,1,0], [0,0,0], [0.05,0,0]]);
        Assert.Equal(new[] { 1d, 0.05 }, pairs.Values);
        Assert.Equal(0.5, _tools.MeasurePoints("area", [[0,0,0],[100000000,99999999,0],[100000001,100000000,0]]).Values.Single());
        Assert.Throws<ArgumentException>(() => _tools.MeasurePoints("area", [[0,0,0],[9,3,0],[9,9,0],[3,1,0],[0,9,0]], "in"));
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
    public void MeasurementLockProjectsAgainstExplicitReference()
    {
        double[][] points = [[0,0,0],[3,4,12]];
        Assert.Equal(5, _tools.MeasurePoints("distance", points, "mm", "parallel", [3,4,0]).Values.Single(), 10);
        double[][] remote = [[0,0,0],[1e15,1.4e14,0]];
        Assert.Equal(0d, _tools.MeasurePoints("distance", remote, "mm", "perpendicular", [50,7,0]).Values.Single());
        Assert.Equal(3d, _tools.MeasurePoints("distance", points, "mm", "parallel", [double.Epsilon,0,0]).Values.Single());
        Assert.Equal(12, _tools.MeasurePoints("distance", points, "mm", "perpendicular", [3,4,0]).Values.Single(), 10);
        Assert.Throws<ArgumentException>(() => _tools.MeasurePoints("distance", points, "mm", "parallel", [0,0,0]));
        Assert.Throws<ArgumentException>(() => _tools.MeasurePoints("angle", [[0,0,0],[0,1,0],[1,1,0]], "mm", "parallel", [1,0,0]));
    }

    [Theory]
    [InlineData("", 7, -2, 2)]
    [InlineData("x", 7, 0, 0)]
    [InlineData("y", 0, -2, 0)]
    [InlineData("z", 0, 0, 2)]
    public void ObjectSnapUsesWorldOffsetAndOptionalAxis(string axis, double x, double y, double z)
    {
        var request = new NavisHelper.Agent.Contracts.TransformItemsRequest
        {
            Operation = "snap", Axis = axis, PivotMm = [3, 4, 0], Values = [10, 2, 2]
        };
        Assert.Equal(new[] { x,y,z }, NavisHelper.Agent.Contracts.TransformItemsCommand.Plan(request).TranslationMm);
        request.Axis = "invalid";
        Assert.Throws<ArgumentException>(() => NavisHelper.Agent.Contracts.TransformItemsCommand.Plan(request));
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
