using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class CurrentViewMarkupProjectionTests
{
    [Theory]
    [InlineData(1.75, false)]
    [InlineData(1.25, true)]
    public void FrameWarningTracksRoundedPixelFootprint(double x, bool expected)
    {
        var entry = new MarkupWorldBoxProjection();
        CurrentViewMarkupProjection.ProjectBox(Box(x, 123, 1, x, 123, 1), p => p, 800, 600, 0, 2, out var warning, diagnostic: entry);
        Assert.Equal(expected, entry.CrossesFrame);
        Assert.Equal(expected, warning != null);
    }

    [Theory]
    [InlineData(321.4, 321.4, 1, "projected", true, false, false)]
    [InlineData(799, 803, 1, "crossing_frame", false, false, true)]
    [InlineData(810, 820, 1, "outside_frame", false, true, false)]
    [InlineData(20, 30, -1, "behind_or_camera_plane_crossing", false, null, null)]
    public void Diagnostics_DistinguishPointPartialOutsideAndBehind(double x, double maxX, double z,
        string status, bool point, bool? offFrame, bool? crossesFrame)
    {
        var entry = new MarkupWorldBoxProjection { SourceIndex = 7 };
        var rect = CurrentViewMarkupProjection.ProjectBox(Box(x, 123, z, maxX, 123, z),
            p => p, 800, 600, 0, 2, out _, diagnostic: entry);
        Assert.Equal(7, entry.SourceIndex);
        Assert.Equal(status, entry.Status);
        Assert.Equal(point, entry.IsPoint);
        Assert.Equal(offFrame, entry.OffFrame);
        Assert.Equal(crossesFrame, entry.CrossesFrame);
        Assert.Equal(rect == null, entry.SkippedReason != null);
        if (z > 0)
            Assert.Equal(new[] { x, 123, maxX, 123 }, entry.PixelBounds);
        else
            Assert.Null(entry.PixelBounds);
        if (rect == null) Assert.Null(entry.MarkPixelBounds);
        else Assert.Equal(Array.ConvertAll(rect, Math.Round), entry.MarkPixelBounds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Diagnostics_UnavailableProjectionNeverReportsInventedCoordinates(bool nonFinite)
    {
        var entry = new MarkupWorldBoxProjection();
        Assert.Null(CurrentViewMarkupProjection.ProjectBox(Box(20, 20, 1, 30, 30, 1),
            p => nonFinite ? new SpatialPoint { X = double.NaN, Y = 10, Z = 1 } : null,
            800, 600, 0, 2, out _, diagnostic: entry));
        Assert.Equal("projection_unavailable", entry.Status);
        Assert.NotNull(entry.SkippedReason);
        Assert.Null(entry.PixelBounds);
        Assert.Null(entry.MarkPixelBounds);
        Assert.Null(entry.ArrowTipPixels);
    }

    [Theory]
    [InlineData(100, false)]
    [InlineData(103, true)]
    public void Diagnostics_BoundEntriesInInputOrderIncludingSkippedInputs(int count, bool truncated)
    {
        var report = new MarkupWorldBoxProjectionReport { ViewportWidth = 800, ViewportHeight = 600, TotalCount = count };
        for (var index = 0; index < count; index++)
            CurrentViewMarkupProjection.ProjectBox(Box(100, 100, 1, 100, 100, 1),
                p => index % 2 == 0 ? p : null, 800, 600, 0, 2, out _, diagnostic: report.Add(index));
        Assert.Equal(100, report.Entries.Count);
        Assert.Equal(truncated, report.Truncated);
        Assert.Equal(Enumerable.Range(0, 100), report.Entries.Select(entry => entry.SourceIndex));
        Assert.Equal("projection_unavailable", report.Entries[1].Status);
        Assert.NotNull(report.Entries[2].MarkPixelBounds);
    }

    [Fact]
    public void Diagnostics_ConvertNativeBoundsAndArrowEndpointsToTopLeftPixels()
    {
        var report = new MarkupWorldBoxProjectionReport { ViewportWidth = 800, ViewportHeight = 600, TotalCount = 2 };
        var entry = report.Add(0);
        report.Add(1);
        entry.PixelBounds = new double[] { 10, 450, 30, 650 };
        entry.MarkPixelBounds = new double[] { 8, 448, 32, 652 };
        entry.ArrowTailPixels = new double[] { 100, 410 };
        entry.ArrowTipPixels = new double[] { 30, 510 };
        CurrentViewMarkupProjection.ToViewportPixels(report);
        Assert.Equal(new double[] { 10, -50, 30, 150 }, entry.PixelBounds);
        Assert.Equal(new double[] { 8, -52, 32, 152 }, entry.MarkPixelBounds);
        Assert.Equal(new double[] { 100, 190 }, entry.ArrowTailPixels);
        Assert.Equal(new double[] { 30, 90 }, entry.ArrowTipPixels);
        Assert.Null(report.Entries[1].PixelBounds);
    }

    [Fact]
    public void Diagnostics_CrossingIncludesActualArrowHeadBeyondShaftEndpoints()
    {
        var entry = new MarkupWorldBoxProjection
        {
            MarkPixelBounds = new double[] { 380, 290, 420, 310 }, CrossesFrame = false, Status = "projected",
        };
        CurrentViewMarkupProjection.RecordArrow(entry,
            new MarkupRedlineRect { Left = -2, Top = 1, Right = 2, Bottom = -1 }, 39.9, 0.9, 39.9, -0.9, 800, 600);
        Assert.InRange(entry.ArrowTailPixels[0], 0, 800);
        Assert.InRange(entry.ArrowTipPixels[0], 0, 800);
        Assert.True(entry.CrossesFrame);
        Assert.Equal("crossing_frame", entry.Status);
    }

    [Fact]
    public void SkipPaddedCoordinatesBeyondNativePixelRange()
    {
        var box = Box(50, 50, 1, int.MaxValue, 100, 1);
        Assert.Null(CurrentViewMarkupProjection.ProjectBox(box, p => p, 100, 100, 0.5, 2, out var warning));
        Assert.Contains("coordinate range", warning);
    }

    [Fact]
    public void OffscreenDiamondDoesNotTouchViewportAndExactPointProjectsOnce()
    {
        int calls = 0;
        SpatialPoint Rotate(SpatialPoint p)
        {
            calls++;
            return new SpatialPoint { X = -10 + p.X - p.Y, Y = -10 + p.X + p.Y, Z = 1 };
        }
        Assert.Null(CurrentViewMarkupProjection.ProjectBox(Box(-7.5, -7.5, 1, 7.5, 7.5, 1), Rotate, 100, 100, 0, 2, out _));
        Assert.Equal(4, calls);
        Assert.NotNull(CurrentViewMarkupProjection.ProjectBox(Box(20, 0, 1, 20, 0, 1), Rotate, 100, 100, 0, 2, out _));
        Assert.Equal(5, calls);
    }

    [Theory]
    [InlineData(1600, 800, false)]
    [InlineData(800, 1600, false)]
    [InlineData(1600, 800, true)]
    [InlineData(800, 1600, true)]
    public void Projection_UsesActualViewportAndAllCornerExtents(int width, int height, bool perspective)
    {
        var box = Box(-1, -0.5, -10, 2, 1.5, -5);
        SpatialPoint Project(SpatialPoint p)
        {
            var scale = perspective ? height / (2.0 * -p.Z) : height / 20.0;
            return new SpatialPoint { X = width / 2.0 + p.X * scale, Y = height / 2.0 - p.Y * scale, Z = -p.Z };
        }
        var rect = CurrentViewMarkupProjection.ProjectBox(box, Project, width, height, 0, 2, out var warning);
        Assert.Null(warning);
        var expectedScale = perspective ? height / 10.0 : height / 20.0;
        Assert.Equal(width / 2.0 - expectedScale, rect[0], 8);
        Assert.Equal(height / 2.0 - 1.5 * expectedScale, rect[1], 8);
        Assert.Equal(width / 2.0 + 2 * expectedScale, rect[2], 8);
        Assert.Equal(height / 2.0 + 0.5 * expectedScale, rect[3], 8);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    public void Projection_ExactPointKeepsCenterAndConfigurablePixelRadius(int radius)
    {
        var rect = CurrentViewMarkupProjection.ProjectBox(Box(321, 123, 1, 321, 123, 1),
            p => p, 800, 600, 0.2, radius, out var warning);
        Assert.Null(warning);
        Assert.Equal(new double[] { 321 - radius, 123 - radius, 321 + radius, 123 + radius }, rect);
    }

    [Theory]
    [InlineData(-2, -1, "behind")]
    [InlineData(-1, 1, "behind")]
    [InlineData(0, 0, "behind")]
    public void Projection_RejectsBehindCameraAndCameraPlaneCrossings(double minZ, double maxZ, string message)
    {
        Assert.Null(CurrentViewMarkupProjection.ProjectBox(Box(20, 20, minZ, 30, 30, maxZ),
            p => p, 800, 600, 0, 2, out var warning));
        Assert.Contains(message, warning);
    }

    [Theory]
    [InlineData(799, false)]
    [InlineData(810, true)]
    public void Projection_WarnsWithoutClampingMarksAtFrameEdge(double x, bool skipped)
    {
        var rect = CurrentViewMarkupProjection.ProjectBox(Box(x, 100, 1, x, 100, 1),
            p => p, 800, 600, 0, 2, out var warning);
        Assert.Contains("frame", warning);
        Assert.Equal(skipped, rect == null);
        if (!skipped) Assert.Equal(801, rect[2]);
    }

    [Theory]
    [InlineData(false, 340, 450)]
    [InlineData(true, 370, 375)]
    public void Projection_UsesRotatedAndRolledCamera(bool perspective, double expectedX, double expectedY)
    {
        var camera = new SpatialPoint { X = 10, Y = 20, Z = 30 };
        SpatialPoint Project(SpatialPoint p)
        {
            Assert.True(OrthographicRedlineProjectionHelper.TryProject(p.X, p.Y, p.Z, camera.X, camera.Y, camera.Z,
                -0.5, 0.5, 0.5, 0.5, 20, 800.0 / 600, out var x, out var y));
            var depth = CurrentViewMarkupProjection.CameraDepth(p, camera, -0.5, 0.5, 0.5, 0.5);
            var scale = perspective ? 600 / (2 * depth) : 600 / 20.0;
            return new SpatialPoint { X = 400 + x * scale, Y = 300 - y * scale, Z = depth };
        }
        var rect = CurrentViewMarkupProjection.ProjectBox(Box(15, 0, 32, 15, 0, 32), Project, 800, 600, 0, 2, out var warning);
        Assert.Null(warning);
        Assert.Equal(new[] { expectedX - 2, expectedY - 2, expectedX + 2, expectedY + 2 }, rect);
        Assert.Equal(-5, CurrentViewMarkupProjection.CameraDepth(new SpatialPoint { X = 15, Y = 25, Z = 32 }, camera, -0.5, 0.5, 0.5, 0.5));
        Assert.Null(CurrentViewMarkupProjection.ProjectBox(Box(15, 25, 32, 15, 25, 32), Project, 800, 600, 0, 2, out warning));
        Assert.Contains("behind", warning);
    }

    [Fact]
    public void Projection_WarnsWhenTargetCrosshairAloneCrossesFrame()
    {
        var rect = CurrentViewMarkupProjection.ProjectBox(Box(797, 100, 1, 797, 100, 1),
            p => p, 800, 600, 0, 2, out var warning, 1.7);
        Assert.Contains("frame", warning);
        Assert.Equal(799, rect[2]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(201)]
    public void Projection_RejectsInvalidPixelRadius(int radius)
    {
        Assert.Throws<ArgumentException>(() => CurrentViewMarkupProjection.ProjectBox(Box(1, 1, 1, 1, 1, 1),
            p => p, 800, 600, 0, radius, out _));
    }

    private static MarkupWorldBox Box(double x, double y, double z, double maxX, double maxY, double maxZ) => new()
    {
        Min = new SpatialPoint { X = x, Y = y, Z = z },
        Max = new SpatialPoint { X = maxX, Y = maxY, Z = maxZ },
    };
}
