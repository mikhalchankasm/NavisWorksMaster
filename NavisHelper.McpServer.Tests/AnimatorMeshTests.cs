using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class AnimatorMeshTests
{
    private static readonly double[] Face = [0, 0, 0, 2, 0, 0, 0, 2, 0];
    private static AnimatorMesh.WorkBudget Budget(int units = 1000000) => new(units);
    private static AnimatorMesh Mesh(double[] points) => new(points, Budget());
    private static double[] Map(double[] points, int orientation = 0, double offset = 0, double x = 0)
    {
        var result = new double[points.Length];
        for (var i = 0; i < points.Length; i += 3)
        {
            var a = points[i] + x; var b = points[i + 1]; var c = points[i + 2];
            (result[i], result[i + 1], result[i + 2]) = orientation switch
            {
                1 => (c, a, b), 2 => (b, c, a),
                3 => ((-10 * a + 2 * b + 11 * c) / 15, (2 * a - b + 2 * c) / 3, (5 * a + 14 * b + 2 * c) / 15),
                _ => (a, b, c)
            };
            for (var j = 0; j < 3; j++) result[i + j] += offset;
        }
        return result;
    }

    [Theory]
    [InlineData(0, 0)] [InlineData(1, 0)] [InlineData(2, 0)] [InlineData(3, 0)]
    [InlineData(0, 900000000)] [InlineData(3, 900000000)]
    public void CrossingTouchingCoplanarAndBoxFalsePositiveAreDistinct(int orientation, double offset)
    {
        var a = Mesh(Map(Face, orientation, offset));
        double[][] contacts =
        [
            [.5, .5, -1, .5, .5, 1, 1.5, .5, 0], // crossing
            [2, 0, 0, 3, 0, 1, 3, 1, 0], // vertex
            [0, 0, 0, 2, 0, 0, 1, -1, 1], // edge
            [2, 0, 0, 3, 0, 0, 2, 1, 0], // coplanar vertex
            [0, 0, 0, 2, 0, 0, 1, -1, 0], // coplanar edge
            [.2, .2, 0, 1, .2, 0, .2, 1, 0], // coplanar interior
            [0, 0, 0, 0, 2, 0, 2, 0, 0] // reversed winding
        ];
        foreach (var points in contacts)
        {
            var b = Mesh(Map(points, orientation, offset));
            Assert.Equal(AnimatorMeshContact.SurfaceContact, a.Query(b, 0, 0, 0, Budget()));
            Assert.Equal(AnimatorMeshContact.SurfaceContact, b.Query(a, 0, 0, 0, Budget()));
        }
        var falsePositive = Mesh(Map([1.1, 1.1, 0, 2, 1.1, 0, 1.1, 2, 0], orientation, offset));
        Assert.Equal(AnimatorMeshContact.CandidateOnly, a.Query(falsePositive, 0, 0, 0, Budget()));
        Assert.Equal(AnimatorMeshContact.Separated, a.Query(Mesh(Map(Face, orientation, offset, 10)), 0, 0, 0, Budget()));
    }

    [Fact]
    public void OnlyMovingMeshEndpointIsTranslatedAndNoSweptOrContainmentClaimIsMade()
    {
        var moving = Mesh(Face); var obstacle = Mesh(Map(Face, x: 5));
        Assert.Equal(AnimatorMeshContact.Separated, moving.Query(obstacle, 0, 0, 0, Budget()));
        Assert.Equal(AnimatorMeshContact.SurfaceContact, moving.Query(obstacle, 5, 0, 0, Budget()));
        Assert.Equal(AnimatorMeshContact.Separated, moving.Query(obstacle, 10, 0, 0, Budget()));
        Assert.Equal(AnimatorMeshContact.Separated, moving.Query(obstacle, 0, 0, 0, Budget()));
        double[] tetrahedron = [0, 0, 0, 10, 0, 0, 0, 10, 0, 0, 0, 0, 0, 0, 10, 10, 0, 0,
            0, 0, 0, 0, 10, 0, 0, 0, 10, 10, 0, 0, 0, 0, 10, 0, 10, 0];
        Assert.NotEqual(AnimatorMeshContact.SurfaceContact,
            Mesh([1, 1, 1, 2, 1, 1, 1, 2, 1]).Query(Mesh(tetrahedron), 0, 0, 0, Budget()));
    }

    [Fact]
    public void UnresolvedNormalsAreRejectedBeforeProjectionRegardlessOfVertexOrder()
    {
        double[][] cases = [
            [0, 0, 0, 800000001, 800000000, 800000000, 400000000, 400000001, 400000000],
            [0, 0, 0, 880000000, 920000000, 0, 660000000, 690000000 + 12 * Math.Pow(2, -23), 0]
        ];
        foreach (var points in cases)
            for (int i = 0; i < 9; i += 3)
                Assert.Throws<NotSupportedException>(() => Mesh([.. points[i..], .. points[..i]]));
    }

    [Fact]
    public void ProjectionToleranceIsExplicitAndInputIsCopied()
    {
        var points = (double[])Face.Clone(); var mesh = Mesh(points);
        Array.Fill(points, double.NaN);
        Assert.Equal(1e-6, AnimatorMesh.Tolerance);
        Assert.Equal(AnimatorMeshContact.SurfaceContact, mesh.Query(Mesh(Face), 0, 0, AnimatorMesh.Tolerance / 2, Budget()));
        Assert.Equal(AnimatorMeshContact.Separated, mesh.Query(Mesh(Face), 0, 0, AnimatorMesh.Tolerance * 2, Budget()));
        Assert.Equal(AnimatorMeshContact.SurfaceContact, mesh.Query(Mesh(Map(Face, x: 7)), 7, 0, 0, Budget()));
    }

    [Fact]
    public void NoncoplanarBoxCandidateIsRejectedAndCandidateDoesNotHideLaterContact()
    {
        double[] miss = [.5, 1.9, -1, .5, 3, 1, -1, 3, 1];
        var mesh = Mesh(Face);
        Assert.Equal(AnimatorMeshContact.CandidateOnly, mesh.Query(Mesh(miss), 0, 0, 0, Budget()));
        var combined = Mesh(miss.Concat(Face).ToArray());
        Assert.Equal(AnimatorMeshContact.SurfaceContact, mesh.Query(combined, 0, 0, 0, Budget()));
        Assert.Throws<InvalidOperationException>(() => mesh.Query(combined, 0, 0, 0, Budget(5)));
        var repeated = Mesh(Enumerable.Range(0, 128).SelectMany(_ => Face).ToArray());
        Assert.Equal(AnimatorMeshContact.SurfaceContact, mesh.Query(repeated, 0, 0, 0, Budget()));
    }

    // #1191: tessellated CAD geometry has zero-area triangles; one of them used to stop the whole check.
    [Fact]
    public void ZeroAreaTrianglesAreSkippedAndCountedWithoutChangingContacts()
    {
        double[] point = [5, 5, 5, 5, 5, 5, 5, 5, 5], line = [0, 0, 9, 1, 1, 9, 2, 2, 9];
        var plain = Mesh(Face);
        var mixed = Mesh([.. point, .. Face, .. line]);
        Assert.Equal(0, plain.SkippedTriangleCount);
        Assert.Equal(2, mixed.SkippedTriangleCount);
        foreach (var z in new[] { 0d, 0.5, 5, 9 })
            Assert.Equal(plain.Query(Mesh(Face), 0, 0, z, Budget()), mixed.Query(Mesh(Face), 0, 0, z, Budget()));
        Assert.Throws<ArgumentException>(() => Mesh([.. point, .. line]));
    }

    // #1216: the exact determinant is d*d, but both products round to x*x, so the normal came out as zero.
    [Fact]
    public void AFaceWhoseNormalOnlyRoundsToZeroIsRefusedInsteadOfSkipped()
    {
        const double x = 1024, d = 1.0 / 131072;
        double[] rounded = [0, 0, 0, x, x + d, 0, x - d, x, 0], elsewhere = [1, 0, 100, 2, 0, 100, 1, 1, 100];

        // Mesh b touches the first face at the origin; skipping that face reported Separated.
        Assert.Throws<NotSupportedException>(() => Mesh([.. rounded, .. elsewhere]));
        Assert.Throws<NotSupportedException>(() => Mesh(rounded));
        // The normal of a face this small is lost to underflow, not to its shape.
        Assert.Throws<NotSupportedException>(() => Mesh([0, 0, 0, 1e-170, 0, 0, 0, 1e-170, 0, .. elsewhere]));
        Assert.Throws<NotSupportedException>(() => Mesh([0, 0, 0, double.Epsilon, 0, 0, 0, double.Epsilon, 0, .. elsewhere]));

        foreach (var flat in new double[][] {
            [0, 0, 0, x, x + d, 0, 2 * x, 2 * (x + d), 0], [0.1, 0.2, 0.3, 0.1, 0.2, 0.3, 7, 8, 9],
            [-1e9, -1e9, 1e9, 0.1, 0.1, 1e9, 1e9, 1e9, 1e9], [3, 1, 2, 3, 1, 2, 3, 1, 2],
            // On the line y = 2x exactly; the rounded edges leave a normal that is not zero.
            [0.1, 0.2, 0, 4249.797938042226, 8499.595876084452, 0, 327599.258314637, 655198.516629274, 0],
            [1 / 3d, 0, 2 / 3d, 1e6 / 7, 0, 2e6 / 7, 1e5 / 3, 0, 2e5 / 3] })
            Assert.Equal(1, Mesh([.. flat, .. elsewhere]).SkippedTriangleCount);
    }

    [Fact]
    public void InvalidAndUnsupportedInputsNeverProduceAContactResult()
    {
        Assert.Throws<ArgumentNullException>(() => Mesh(null!));
        foreach (var points in new double[][] { [], new double[8], new double[9], new double[9 * 8193],
            [0, 0, 0, 1, 1, 1, 2, 2, 2], [0, 0, 0, 0, 0, 0, 1, 0, 0] })
            Assert.Throws<ArgumentException>(() => Mesh(points));
        foreach (var value in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            var points = (double[])Face.Clone(); points[8] = value;
            Assert.Throws<ArgumentException>(() => Mesh(points));
            for (var axis = 0; axis < 3; axis++)
            {
                var d = new double[3]; d[axis] = value;
                Assert.Throws<ArgumentException>(() => Mesh(Face).Query(Mesh(Face), d[0], d[1], d[2], Budget()));
            }
        }
        Assert.Throws<NotSupportedException>(() => Mesh(Map(Face, offset: 1e10)));
        Assert.Throws<NotSupportedException>(() => Mesh([0, 0, 0, 1, 0, 0, 1, 1e-8, 0]));
        Assert.Throws<NotSupportedException>(() => Mesh(Face).Query(Mesh(Face), 1e10, 0, 0, Budget()));
        Assert.Throws<ArgumentNullException>(() => new AnimatorMesh(Face, null!));
        Assert.Throws<ArgumentNullException>(() => Mesh(Face).Query(null!, 0, 0, 0, Budget()));
        Assert.Throws<ArgumentNullException>(() => Mesh(Face).Query(Mesh(Face), 0, 0, 0, null!));
    }

    [Fact]
    public void ReusableHierarchyPrunesAndConstructionAndQueriesShareABoundedBudget()
    {
        var points = Enumerable.Range(0, AnimatorMesh.MaxTriangles).SelectMany(i => Map(Face, x: i * 4)).ToArray();
        var shared = Budget(); var mesh = new AnimatorMesh(points, shared); var one = new AnimatorMesh(Face, shared);
        var before = shared.Remaining;
        Assert.Equal(AnimatorMeshContact.SurfaceContact, mesh.Query(one, 0, 0, 0, shared));
        Assert.InRange(before - shared.Remaining, 1, 100);
        Assert.Equal(AnimatorMeshContact.SurfaceContact, mesh.Query(one, -4 * (AnimatorMesh.MaxTriangles - 1), 0, 0, shared));
        Assert.Throws<InvalidOperationException>(() => new AnimatorMesh(points, Budget(100)));
        // Expires within hierarchy construction, after all input triangles have been read.
        Assert.Throws<InvalidOperationException>(() => new AnimatorMesh(points, Budget(AnimatorMesh.MaxTriangles + 2)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Budget(-1));
        var queryBudget = Budget(30);
        Assert.Equal(AnimatorMeshContact.SurfaceContact, one.Query(one, 0, 0, 0, queryBudget));
        Assert.True(queryBudget.Remaining < 30);
        Assert.Throws<InvalidOperationException>(() => one.Query(one, 0, 0, 0, queryBudget));
        Assert.Equal(0, queryBudget.Remaining);
        Assert.Throws<InvalidOperationException>(() => one.Query(one, 100, 0, 0, queryBudget));
    }

    [Fact]
    public void CancellationAndDeadlinesInterruptConstructionHierarchyAndNarrowPhase()
    {
        var mesh = Mesh(Face);
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            using var scope = HostRequestDeadline.Begin(100, () => 0, cancelled.Token);
            Assert.Throws<OperationCanceledException>(() => Mesh(Face));
            Assert.Throws<OperationCanceledException>(() => mesh.Query(mesh, 0, 0, 0, Budget()));
        }
        var reads = 0;
        var points = Enumerable.Range(0, 64).SelectMany(i => Map(Face, x: i * 4)).ToArray();
        using (HostRequestDeadline.Begin(70, () => ++reads))
            Assert.Throws<OperationCanceledException>(() => Mesh(points));
        Assert.Equal(70, reads);
        reads = 0;
        using (HostRequestDeadline.Begin(10, () => ++reads))
            Assert.Throws<OperationCanceledException>(() => mesh.Query(mesh, 0, 0, 0, Budget()));
        Assert.Equal(10, reads);
    }
}
