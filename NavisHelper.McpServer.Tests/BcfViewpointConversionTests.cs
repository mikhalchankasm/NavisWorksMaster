using System;
using System.Linq;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class BcfViewpointConversionTests
{
    [Fact]
    public void ZeroQuaternionIsRejected()
    {
        Assert.Throws<ArgumentException>(() => BcfViewpointConversion.ToBcf(new SavedViewpointTransferCamera(), null, 1));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    [InlineData(-2.0)]
    public void MissingOrNonPositiveHeightUsesProjectionDefault(double? height)
    {
        var camera = new SavedViewpointTransferCamera { RotationD = 1, HeightField = height, Projection = "perspective" };
        var perspective = BcfViewpointConversion.ToBcf(camera, null, 0.001);
        Assert.Equal(60, perspective.PerspectiveCamera.FieldOfView);
        Assert.Equal(Guid.Empty, perspective.Guid);
        Assert.True(perspective.DefaultVisibility);
        Assert.Empty(perspective.SelectedComponents);
        camera.Projection = "orthographic";
        Assert.Equal(1, BcfViewpointConversion.ToBcf(camera, null, 0.001).OrthogonalCamera.ViewToWorldScale);
    }

    [Fact]
    public void SwappedBoundsAreOrderedAndDerivedBoxFieldsAreFilled()
    {
        var box = new BoundingBoxInfo
        {
            Min = new Point3Info { X = 8, Y = -4, Z = 6 },
            Max = new Point3Info { X = -2, Y = 10, Z = -8 },
        };
        var viewpoint = BcfViewpointConversion.ToBcf(new SavedViewpointTransferCamera { RotationD = 1 }, box, 0.5);
        var back = BcfViewpointConversion.FromBcf(viewpoint, 0.5).SectionBox;
        Assert.Equal(new[] { -2.0, -4.0, -8.0 }, new[] { back.Min.X, back.Min.Y, back.Min.Z });
        Assert.Equal(new[] { 8.0, 10.0, 6.0 }, new[] { back.Max.X, back.Max.Y, back.Max.Z });
        Assert.Equal(new[] { 3.0, 3.0, -1.0 }, new[] { back.Center.X, back.Center.Y, back.Center.Z });
        Assert.Equal(new[] { 10.0, 14.0, 14.0 }, new[] { back.Size.X, back.Size.Y, back.Size.Z });
        box.Min = null;
        Assert.Empty(BcfViewpointConversion.ToBcf(new SavedViewpointTransferCamera { RotationD = 1 }, box, 1).ClippingPlanes);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void NonFiniteInputsAreRejectedOnlyInUsedFields(double invalid)
    {
        var camera = new SavedViewpointTransferCamera { RotationD = 1, AspectRatio = invalid };
        Assert.NotNull(BcfViewpointConversion.ToBcf(camera, null, 1).PerspectiveCamera);
        camera.AspectRatio = null;
        camera.HeightField = invalid;
        Assert.Throws<ArgumentException>(() => BcfViewpointConversion.ToBcf(camera, null, 1));
        camera.HeightField = null;
        camera.PositionZ = invalid;
        Assert.Throws<ArgumentException>(() => BcfViewpointConversion.ToBcf(camera, null, 1));
        camera.PositionZ = 0;
        var box = new BoundingBoxInfo { Center = new Point3Info { X = invalid } };
        Assert.Empty(BcfViewpointConversion.ToBcf(camera, box, 1).ClippingPlanes);
        var viewpoint = BcfViewpointConversion.ToBcf(camera, null, 1);
        viewpoint.OrthogonalCamera = new BcfOrthogonalCamera { ViewToWorldScale = invalid };
        Assert.NotNull(BcfViewpointConversion.FromBcf(viewpoint, 1).Camera);
        var perspective = viewpoint.PerspectiveCamera;
        viewpoint.PerspectiveCamera = null;
        Assert.Throws<ArgumentException>(() => BcfViewpointConversion.FromBcf(viewpoint, 1));
        viewpoint.PerspectiveCamera = perspective;
        viewpoint.OrthogonalCamera = null;
        viewpoint.ClippingPlanes.Add(new BcfClippingPlane { Location = new BcfVector(0, invalid, 0) });
        Assert.Throws<ArgumentException>(() => BcfViewpointConversion.FromBcf(viewpoint, 1));
        viewpoint.ClippingPlanes.Clear();
        viewpoint.PerspectiveCamera.UpVector = new BcfVector(0, 1, invalid);
        Assert.Throws<ArgumentException>(() => BcfViewpointConversion.FromBcf(viewpoint, 1));
    }

    [Fact]
    public void ZeroDirectionIsRejectedAndZeroUpGetsFallback()
    {
        var camera = new BcfPerspectiveCamera { FieldOfView = 60 };
        var viewpoint = new BcfViewpoint { PerspectiveCamera = camera };
        Assert.Throws<ArgumentException>(() => BcfViewpointConversion.FromBcf(viewpoint, 1));
        camera.Direction = new BcfVector(0, 2, 0);
        var back = BcfViewpointConversion.FromBcf(viewpoint, 1).Camera;
        var converted = BcfViewpointConversion.ToBcf(back, null, 1).PerspectiveCamera;
        Assert.Equal(1, converted.Direction.Y, 9);
        Assert.Equal(1, converted.UpVector.Z, 9);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void HalfTurnAroundEachAxisRoundTripsWithScaledQuaternion(int axis)
    {
        var camera = new SavedViewpointTransferCamera
        {
            RotationA = axis == 0 ? 1e300 : 0,
            RotationB = axis == 1 ? 1e300 : 0,
            RotationC = axis == 2 ? 1e300 : 0,
        };
        var back = BcfViewpointConversion.FromBcf(BcfViewpointConversion.ToBcf(camera, null, 1), 1).Camera;
        var q = new[] { back.RotationA, back.RotationB, back.RotationC, back.RotationD };
        Assert.Equal(1, Math.Abs(q[axis]), 9);
        Assert.Equal(1, q.Sum(v => v * v), 9);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(180.0)]
    public void InvalidPerspectiveFieldOfViewImportsAsMissingHeight(double fieldOfView)
    {
        var viewpoint = BcfViewpointConversion.ToBcf(new SavedViewpointTransferCamera { RotationD = 1 }, null, 1);
        viewpoint.PerspectiveCamera.FieldOfView = fieldOfView;
        viewpoint.OrthogonalCamera = new BcfOrthogonalCamera { ViewToWorldScale = 5 };
        Assert.Null(BcfViewpointConversion.FromBcf(viewpoint, 1).Camera.HeightField);
        viewpoint.PerspectiveCamera = null;
        viewpoint.OrthogonalCamera.Direction = new BcfVector(0, 0, -1);
        viewpoint.OrthogonalCamera.ViewToWorldScale = -1;
        Assert.Null(BcfViewpointConversion.FromBcf(viewpoint, 1).Camera.HeightField);
    }
}
