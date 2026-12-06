using System;
using System.Collections.Generic;
using System.Linq;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #752 (slice alpha-2 of #747).
// Navisworks quaternion layout: A,B,C,D = x,y,z,w. The camera looks along -Z with +Y up
// in its own frame. BCF Direction of a clipping plane points to the clipped side.
public sealed class BcfViewpointConversionAcceptanceTests
{
    private const double Tol = 1e-9;
    private const double Mm = 0.001;

    [Fact]
    public void ToBcf_TopViewLooksDownWithNorthUp()
    {
        var vp = BcfViewpointConversion.ToBcf(Camera(0, 0, 0, -1, "perspective", Math.PI / 4), null, Mm);

        Assert.NotNull(vp.PerspectiveCamera);
        Assert.Null(vp.OrthogonalCamera);
        AssertVector(0, 0, -1, vp.PerspectiveCamera.Direction);
        AssertVector(0, 1, 0, vp.PerspectiveCamera.UpVector);
    }

    [Fact]
    public void ToBcf_LevelViewNorthHasZUp()
    {
        var s = Math.Sqrt(0.5);
        var vp = BcfViewpointConversion.ToBcf(Camera(s, 0, 0, s, "perspective", Math.PI / 4), null, Mm);

        AssertVector(0, 1, 0, vp.PerspectiveCamera.Direction);
        AssertVector(0, 0, 1, vp.PerspectiveCamera.UpVector);
    }

    [Fact]
    public void ToBcf_RollAboutTheViewAxisTurnsOnlyTheUpVector()
    {
        var half = 15 * Math.PI / 180;
        var vp = BcfViewpointConversion.ToBcf(
            Camera(0, 0, Math.Sin(half), Math.Cos(half), "perspective", Math.PI / 4), null, Mm);

        AssertVector(0, 0, -1, vp.PerspectiveCamera.Direction);
        AssertVector(-0.5, Math.Sqrt(3) / 2, 0, vp.PerspectiveCamera.UpVector);
    }

    [Fact]
    public void ToBcf_ScalesThePositionAndConvertsTheFieldOfViewToDegrees()
    {
        var camera = Camera(0, 0, 0, 1, "perspective", Math.PI / 4);
        camera.PositionX = 1000;
        camera.PositionY = -2500;
        camera.PositionZ = 300;

        var vp = BcfViewpointConversion.ToBcf(camera, null, Mm);

        AssertVector(1, -2.5, 0.3, vp.PerspectiveCamera.ViewPoint);
        Assert.Equal(45, vp.PerspectiveCamera.FieldOfView, 9);
        Assert.True(vp.ClippingPlanes == null || vp.ClippingPlanes.Count == 0);
    }

    [Fact]
    public void ToBcf_OrthographicHeightBecomesViewToWorldScaleInMetres()
    {
        var camera = Camera(0, 0, 0, -1, "Orthographic", 5000);
        camera.PositionZ = 10000;

        var vp = BcfViewpointConversion.ToBcf(camera, null, Mm);

        Assert.Null(vp.PerspectiveCamera);
        Assert.NotNull(vp.OrthogonalCamera);
        Assert.Equal(5, vp.OrthogonalCamera.ViewToWorldScale, 9);
        AssertVector(0, 0, 10, vp.OrthogonalCamera.ViewPoint);
        AssertVector(0, 0, -1, vp.OrthogonalCamera.Direction);
    }

    [Fact]
    public void ToBcf_SectionBoxBecomesSixOutwardPlanesOnItsFaces()
    {
        var vp = BcfViewpointConversion.ToBcf(Camera(0, 0, 0, -1, "perspective", 1), Box(0, 0, 0, 2000, 4000, 6000), Mm);

        Assert.Equal(6, vp.ClippingPlanes.Count);
        var centre = new BcfVector(1, 2, 3);
        foreach (var plane in vp.ClippingPlanes)
        {
            Assert.Equal(1, Length(plane.Direction), 9);
            Assert.True(Dot(Sub(centre, plane.Location), plane.Direction) < 0, "box centre must stay visible");
        }

        var directions = new HashSet<(int, int, int)>(vp.ClippingPlanes.Select(p => Axis(p.Direction)));
        Assert.Equal(6, directions.Count);
        Assert.Subset(new HashSet<(int, int, int)> { (1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1) },
            directions);

        var top = vp.ClippingPlanes.Single(p => p.Direction.Z > 0.5);
        Assert.Equal(6, top.Location.Z, 9);
        var west = vp.ClippingPlanes.Single(p => p.Direction.X < -0.5);
        Assert.Equal(0, west.Location.X, 9);
        var beyondTop = new BcfVector(1, 2, 6.5);
        Assert.True(Dot(Sub(beyondTop, top.Location), top.Direction) > 0, "a point above the box is clipped");
    }

    [Fact]
    public void RoundTrip_RestoresPoseHeightAndBox()
    {
        var axis = Normalize(new BcfVector(1, 2, 3));
        var half = 35 * Math.PI / 180;
        var camera = Camera(axis.X * Math.Sin(half), axis.Y * Math.Sin(half), axis.Z * Math.Sin(half), Math.Cos(half),
            "perspective", 0.9);
        camera.PositionX = 12345;
        camera.PositionY = -678;
        camera.PositionZ = 910;
        var box = Box(-100, 200, -300, 400, 500, 600);

        var back = BcfViewpointConversion.FromBcf(BcfViewpointConversion.ToBcf(camera, box, Mm), Mm);

        Assert.Equal("perspective", back.Camera.Projection, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(12345, back.Camera.PositionX, 6);
        Assert.Equal(-678, back.Camera.PositionY, 6);
        Assert.Equal(910, back.Camera.PositionZ, 6);
        Assert.Equal(0.9, back.Camera.HeightField.Value, 9);
        AssertSameRotation(camera, back.Camera);
        AssertBox(box, back.SectionBox);
    }

    [Fact]
    public void RoundTrip_OrthographicKeepsHeightInDocumentUnits()
    {
        var s = Math.Sqrt(0.5);
        var camera = Camera(s, 0, 0, s, "orthographic", 7500);

        var back = BcfViewpointConversion.FromBcf(BcfViewpointConversion.ToBcf(camera, null, Mm), Mm);

        Assert.Equal("orthographic", back.Camera.Projection, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(7500, back.Camera.HeightField.Value, 6);
        AssertSameRotation(camera, back.Camera);
        Assert.Null(back.SectionBox);
    }

    [Fact]
    public void FromBcf_KeepsTheDirectionAndOrthogonalisesATiltedUp()
    {
        var vp = Perspective(new BcfVector(0, 1, 0), new BcfVector(0, 0.2, 1));

        var camera = BcfViewpointConversion.FromBcf(vp, Mm).Camera;

        AssertVector(0, 1, 0, Rotate(camera, new BcfVector(0, 0, -1)));
        AssertVector(0, 0, 1, Rotate(camera, new BcfVector(0, 1, 0)));
    }

    [Fact]
    public void FromBcf_UpParallelToTheDirectionStillGivesAValidCamera()
    {
        var vp = Perspective(new BcfVector(0, 0, -1), new BcfVector(0, 0, 1));

        var camera = BcfViewpointConversion.FromBcf(vp, Mm).Camera;

        var direction = Rotate(camera, new BcfVector(0, 0, -1));
        var up = Rotate(camera, new BcfVector(0, 1, 0));
        AssertVector(0, 0, -1, direction);
        Assert.Equal(1, Length(up), 9);
        Assert.Equal(0, Dot(up, direction), 9);
    }

    [Fact]
    public void FromBcf_PlanesThatAreNotABoxGiveNoSectionBox()
    {
        var single = Perspective(new BcfVector(0, 0, -1), new BcfVector(0, 1, 0));
        single.ClippingPlanes.Add(new BcfClippingPlane { Location = new BcfVector(0, 0, 1), Direction = new BcfVector(0, 0, 1) });
        var tilted = BcfViewpointConversion.ToBcf(Camera(0, 0, 0, -1, "perspective", 1), Box(0, 0, 0, 1000, 1000, 1000), Mm);
        tilted.ClippingPlanes[0].Direction = Normalize(new BcfVector(1, 1, 0));

        Assert.Null(BcfViewpointConversion.FromBcf(single, Mm).SectionBox);
        Assert.Null(BcfViewpointConversion.FromBcf(tilted, Mm).SectionBox);
    }

    [Fact]
    public void FromBcf_WithoutACameraReturnsNoCamera()
    {
        var back = BcfViewpointConversion.FromBcf(new BcfViewpoint(), Mm);

        Assert.Null(back.Camera);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void BothDirectionsRejectAnInvalidUnitFactor(double factor)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BcfViewpointConversion.ToBcf(Camera(0, 0, 0, 1, "perspective", 1), null, factor));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BcfViewpointConversion.FromBcf(Perspective(new BcfVector(0, 0, -1), new BcfVector(0, 1, 0)), factor));
    }

    [Fact]
    public void NullInputsAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => BcfViewpointConversion.ToBcf(null, null, Mm));
        Assert.Throws<ArgumentNullException>(() => BcfViewpointConversion.FromBcf(null, Mm));
    }

    // Pre-PR review of #752.
    [Fact]
    public void FromBcf_CrossedOppositePlanesGiveNoSectionBox()
    {
        var vp = BcfViewpointConversion.ToBcf(Camera(0, 0, 0, -1, "perspective", 1), Box(0, 0, 0, 1000, 1000, 1000), Mm);
        foreach (var plane in vp.ClippingPlanes.Where(p => Math.Abs(p.Direction.X) > 0.5))
            plane.Location = new BcfVector(plane.Direction.X > 0 ? 1 : 2, plane.Location.Y, plane.Location.Z);

        Assert.Null(BcfViewpointConversion.FromBcf(vp, Mm).SectionBox);
    }

    [Fact]
    public void ToBcf_PerspectiveHeightOfAHalfTurnOrMoreUsesTheDefaultFieldOfView()
    {
        var vp = BcfViewpointConversion.ToBcf(Camera(0, 0, 0, 1, "perspective", 4), null, Mm);

        Assert.Equal(60, vp.PerspectiveCamera.FieldOfView, 9);
    }

    [Fact]
    public void BothDirectionsRejectCoordinatesThatOverflowAfterScaling()
    {
        var camera = Camera(0, 0, 0, 1, "perspective", 1);
        camera.PositionX = 1e308;
        var vp = Perspective(new BcfVector(0, 0, -1), new BcfVector(0, 1, 0));
        vp.PerspectiveCamera.ViewPoint = new BcfVector(1e308, 0, 0);

        Assert.Throws<ArgumentException>(() => BcfViewpointConversion.ToBcf(camera, null, 2));
        Assert.Throws<ArgumentException>(() => BcfViewpointConversion.FromBcf(vp, Mm));
    }

    [Fact]
    public void ToBcf_IgnoresNonFiniteValuesInFieldsItDoesNotUse()
    {
        var camera = Camera(0, 0, 0, 1, "perspective", 1);
        camera.FarPlaneDistance = double.PositiveInfinity;
        camera.NearPlaneDistance = double.NaN;
        camera.AspectRatio = double.NaN;
        camera.FocalDistance = double.PositiveInfinity;
        camera.WorldUpZ = double.NaN;
        var box = Box(0, 0, 0, 1000, 1000, 1000);
        box.Center = new Point3Info { X = double.NaN };
        box.Size = new Point3Info { Y = double.PositiveInfinity };

        var vp = BcfViewpointConversion.ToBcf(camera, box, Mm);

        Assert.Equal(6, vp.ClippingPlanes.Count);
    }

    // Follow-up #753.
    [Fact]
    public void FromBcf_ANearlyAxialPlaneUsesItsOffsetNotItsLocationPoint()
    {
        var vp = BcfViewpointConversion.ToBcf(Camera(0, 0, 0, -1, "perspective", 1), Box(0, 0, 0, 1000, 1000, 1000), Mm);
        var west = vp.ClippingPlanes.Single(p => p.Direction.X < -0.5);
        west.Direction = new BcfVector(-1, 5e-7, 0);
        // The plane through (0, 0.5, 0.5) with that normal, named through a point far along its tangent.
        var offset = 5e-7 * 0.5;
        var y = 2000000.0;
        west.Location = new BcfVector(5e-7 * y - offset, y, 0.5);

        var box = BcfViewpointConversion.FromBcf(vp, Mm).SectionBox;

        Assert.NotNull(box);
        Assert.True(Math.Abs(box.Min.X) < 1, "min X " + box.Min.X);
    }

    [Fact]
    public void FromBcf_ScaledNormalsStillGiveTheBox()
    {
        var box = Box(-100, 200, -300, 400, 500, 600);
        var vp = BcfViewpointConversion.ToBcf(Camera(0, 0, 0, -1, "perspective", 1), box, Mm);
        foreach (var plane in vp.ClippingPlanes)
            plane.Direction = new BcfVector(plane.Direction.X * 0.5, plane.Direction.Y * 0.5, plane.Direction.Z * 0.5);

        AssertBox(box, BcfViewpointConversion.FromBcf(vp, Mm).SectionBox);
    }

    [Fact]
    public void FromBcf_OverflowIsTheSameErrorInAnyPlaneOrderAndTiltedPlanesStillMeanNoBox()
    {
        var vp = BcfViewpointConversion.ToBcf(Camera(0, 0, 0, -1, "perspective", 1), Box(0, 0, 0, 1000, 1000, 1000), Mm);
        vp.ClippingPlanes.Single(p => p.Direction.X > 0.5).Location = new BcfVector(1e308, 0.5, 0.5);
        Assert.Throws<ArgumentException>(() => BcfViewpointConversion.FromBcf(vp, Mm));
        vp.ClippingPlanes.Reverse();
        Assert.Throws<ArgumentException>(() => BcfViewpointConversion.FromBcf(vp, Mm));

        vp.ClippingPlanes.Single(p => p.Direction.Z > 0.5).Direction = Normalize(new BcfVector(0, 1, 1));
        Assert.Null(BcfViewpointConversion.FromBcf(vp, Mm).SectionBox);
        vp.ClippingPlanes.Reverse();
        Assert.Null(BcfViewpointConversion.FromBcf(vp, Mm).SectionBox);
    }

    [Fact]
    public void FromBcf_ABoxWhoseSizeOverflowsIsRejected()
    {
        var vp = BcfViewpointConversion.ToBcf(Camera(0, 0, 0, -1, "perspective", 1), Box(0, 0, 0, 1, 1, 1), 1);
        vp.ClippingPlanes.Single(p => p.Direction.X > 0.5).Location = new BcfVector(1e308, 0.5, 0.5);
        vp.ClippingPlanes.Single(p => p.Direction.X < -0.5).Location = new BcfVector(-1e308, 0.5, 0.5);

        Assert.Throws<ArgumentException>(() => BcfViewpointConversion.FromBcf(vp, 1));
    }

    [Fact]
    public void ToBcf_ATinyOrthographicHeightStaysPositiveThroughTheRoundTrip()
    {
        var vp = BcfViewpointConversion.ToBcf(Camera(0, 0, 0, -1, "orthographic", double.Epsilon), null, Mm);

        Assert.True(vp.OrthogonalCamera.ViewToWorldScale > 0);
        var back = BcfViewpointConversion.FromBcf(vp, Mm).Camera;
        Assert.True(back.HeightField.HasValue && back.HeightField.Value > 0);
    }

    // Pre-PR review of #753.
    [Fact]
    public void FromBcf_ANearlyAxialPlaneFarFromTheOriginIsEvaluatedAtTheBox()
    {
        var vp = new BcfViewpoint();
        vp.ClippingPlanes.Add(new BcfClippingPlane { Location = new BcfVector(0, -2000000, 0), Direction = new BcfVector(-1, 5e-7, 0) });
        vp.ClippingPlanes.Add(new BcfClippingPlane { Location = new BcfVector(0.5, -1999999.5, 0.5), Direction = new BcfVector(1, 0, 0) });
        vp.ClippingPlanes.Add(new BcfClippingPlane { Location = new BcfVector(0.25, -2000000, 0.5), Direction = new BcfVector(0, -1, 0) });
        vp.ClippingPlanes.Add(new BcfClippingPlane { Location = new BcfVector(0.25, -1999999, 0.5), Direction = new BcfVector(0, 1, 0) });
        vp.ClippingPlanes.Add(new BcfClippingPlane { Location = new BcfVector(0.25, -1999999.5, 0), Direction = new BcfVector(0, 0, -1) });
        vp.ClippingPlanes.Add(new BcfClippingPlane { Location = new BcfVector(0.25, -1999999.5, 1), Direction = new BcfVector(0, 0, 1) });

        var box = BcfViewpointConversion.FromBcf(vp, 1).SectionBox;

        Assert.NotNull(box);
        Assert.True(Math.Abs(box.Min.X) < 1e-3, "min X " + box.Min.X);
        Assert.Equal(0.5, box.Max.X, 9);
    }

    [Fact]
    public void ToBcf_TinyOrthographicHeightsKeepTheirOrder()
    {
        var smaller = BcfViewpointConversion.ToBcf(Camera(0, 0, 0, -1, "orthographic", double.Epsilon), null, Mm).OrthogonalCamera.ViewToWorldScale;
        var larger = BcfViewpointConversion.ToBcf(Camera(0, 0, 0, -1, "orthographic", 1000 * double.Epsilon), null, Mm).OrthogonalCamera.ViewToWorldScale;

        Assert.True(smaller <= larger, smaller + " > " + larger);
    }

    private static SavedViewpointTransferCamera Camera(double a, double b, double c, double d, string projection, double heightField)
    {
        return new SavedViewpointTransferCamera
        {
            RotationA = a,
            RotationB = b,
            RotationC = c,
            RotationD = d,
            Projection = projection,
            HeightField = heightField,
            AspectRatio = 1.5,
        };
    }

    private static BoundingBoxInfo Box(double x0, double y0, double z0, double x1, double y1, double z1)
    {
        return new BoundingBoxInfo
        {
            Min = new Point3Info { X = x0, Y = y0, Z = z0 },
            Max = new Point3Info { X = x1, Y = y1, Z = z1 },
        };
    }

    private static BcfViewpoint Perspective(BcfVector direction, BcfVector up)
    {
        return new BcfViewpoint
        {
            PerspectiveCamera = new BcfPerspectiveCamera
            {
                ViewPoint = new BcfVector(1, 2, 3),
                Direction = direction,
                UpVector = up,
                FieldOfView = 60,
            },
        };
    }

    private static void AssertSameRotation(SavedViewpointTransferCamera expected, SavedViewpointTransferCamera actual)
    {
        foreach (var axis in new[] { new BcfVector(1, 0, 0), new BcfVector(0, 1, 0), new BcfVector(0, 0, 1) })
        {
            var e = Rotate(expected, axis);
            AssertVector(e.X, e.Y, e.Z, Rotate(actual, axis));
        }
    }

    private static void AssertBox(BoundingBoxInfo expected, BoundingBoxInfo actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Min.X, actual.Min.X, 6);
        Assert.Equal(expected.Min.Y, actual.Min.Y, 6);
        Assert.Equal(expected.Min.Z, actual.Min.Z, 6);
        Assert.Equal(expected.Max.X, actual.Max.X, 6);
        Assert.Equal(expected.Max.Y, actual.Max.Y, 6);
        Assert.Equal(expected.Max.Z, actual.Max.Z, 6);
    }

    // Independent reference rotation: v' = q v q*, with q = (x,y,z,w) normalised.
    private static BcfVector Rotate(SavedViewpointTransferCamera c, BcfVector v)
    {
        var n = Math.Sqrt(c.RotationA * c.RotationA + c.RotationB * c.RotationB + c.RotationC * c.RotationC + c.RotationD * c.RotationD);
        double x = c.RotationA / n, y = c.RotationB / n, z = c.RotationC / n, w = c.RotationD / n;
        var t = Cross(new BcfVector(x, y, z), v);
        t = new BcfVector(2 * t.X, 2 * t.Y, 2 * t.Z);
        var u = Cross(new BcfVector(x, y, z), t);
        return new BcfVector(v.X + w * t.X + u.X, v.Y + w * t.Y + u.Y, v.Z + w * t.Z + u.Z);
    }

    private static void AssertVector(double x, double y, double z, BcfVector actual)
    {
        Assert.True(Math.Abs(x - actual.X) < Tol && Math.Abs(y - actual.Y) < Tol && Math.Abs(z - actual.Z) < Tol,
            $"expected ({x}, {y}, {z}), got ({actual.X}, {actual.Y}, {actual.Z})");
    }

    private static (int, int, int) Axis(BcfVector v) => ((int)Math.Round(v.X), (int)Math.Round(v.Y), (int)Math.Round(v.Z));

    private static BcfVector Sub(BcfVector a, BcfVector b) => new BcfVector(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    private static double Dot(BcfVector a, BcfVector b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    private static double Length(BcfVector a) => Math.Sqrt(Dot(a, a));

    private static BcfVector Normalize(BcfVector a)
    {
        var l = Length(a);
        return new BcfVector(a.X / l, a.Y / l, a.Z / l);
    }

    private static BcfVector Cross(BcfVector a, BcfVector b) =>
        new BcfVector(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
}
