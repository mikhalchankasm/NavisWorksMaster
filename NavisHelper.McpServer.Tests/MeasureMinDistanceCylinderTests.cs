using NavisHelper.Agent.Services;
using Xunit;
using V = NavisHelper.Agent.Services.InnerCylinderPair.V;

namespace NavisHelper.McpServer.Tests;

public sealed class MeasureMinDistanceCylinderTests
{
    private static List<V> Wall(double r, int n = 32, double offset = 0, double height = 3, double scale = 1)
    {
        // Tilted axis, translated away from the origin.
        V Point(int i, double t)
        {
            var a = 2 * Math.PI * i / n;
            var y = r * Math.Sin(a) * scale;
            return new V(120 + offset + r * Math.Cos(a), 42 + .8 * y + .6 * t, .8 * t - .6 * y);
        }
        var mesh = new List<V>();
        for (int i = 0; i < n; ++i)
        {
            var a = Point(i, 0);
            var b = Point(i + 1, 0);
            var c = Point(i, height);
            var d = Point(i + 1, height);
            mesh.AddRange(new[] { a, b, c, b, c, d });
        }
        return mesh;
    }

    private static int Select(List<V> a, List<V> b) => InnerCylinderPair.Select(a, b, out _, out _);

    [Fact]
    public void NestedSiblingsAreOrderIndependentEvenWithDifferentTessellations()
    {
        var inner = Wall(.1, 24);
        var outer = Wall(.2);
        outer.Reverse();
        Assert.Equal(0, Select(inner, outer));
        Assert.Equal(1, Select(outer, inner));
        inner.InsertRange(0, new[] { inner[0], inner[1], inner[7] });
        Assert.Equal(0, Select(inner, outer));
    }

    [Fact]
    public void TiesIntersectingSurfacesEccentricOrShorterTubesAndEllipsesAreAmbiguous()
    {
        var inner = Wall(1);
        foreach (var other in new[] { Wall(1), Wall(1.0001), Wall(2, offset: .04), Wall(2, height: 2), Wall(2, scale: .87), Wall(2, 4) })
            Assert.Equal(-1, Select(inner, other));
    }

    [Fact]
    public void MissingOrRepeatedFacesInvalidVerticesAndMixedShapesReject()
    {
        var mesh = Wall(1);
        mesh.RemoveRange(0, 6);
        Assert.Equal(-1, Select(mesh, Wall(2)));
        mesh.AddRange(mesh.Take(6).ToArray());
        Assert.Equal(-1, Select(mesh, Wall(2)));
        mesh = Wall(1);
        mesh[0] = new V(double.NaN, 0, 0);
        Assert.Equal(-1, Select(mesh, Wall(2)));
        Assert.Equal(-1, Select(Wall(1).Concat(Wall(.2)).ToList(), Wall(2)));
    }
}
