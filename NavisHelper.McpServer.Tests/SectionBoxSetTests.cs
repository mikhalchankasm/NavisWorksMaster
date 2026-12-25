using System.Reflection;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// section_box sets explicit geometry, fits the current selection, or clears sectioning.
// The clipping JSON stores min/max around the centre plus Euler angles from Rotation3D.ToEulerAngles().
public sealed class SectionBoxSetTests
{
    private static BoxVector3 V(double x, double y, double z) => new BoxVector3 { X = x, Y = y, Z = z };

    [Theory]
    [InlineData("meters", 1000, 60, 10, false)]
    [InlineData("meters", 1000, 60.001, 10, true)]
    [InlineData("millimeters", 1, 10000, 60000, false)]
    [InlineData("millimeters", 1, 10000, 60001, true)]
    public void WidthWarningUsesDocumentUnitsAndIgnoresVerticalHeight(string units, double scale, double x, double y, bool expected)
    {
        var box = SectionBoxWriteRules.FromMinMax(V(0, 0, 0), V(x, y, 90000 / scale), units);
        Assert.Equal(expected, SectionBoxWriteRules.ExceedsFramingWidth(box, scale));
    }

    [Fact]
    public void RotatedSixtyMetresDoesNotWarnAtTheBoundary()
    {
        var box = SectionBoxWriteRules.FromMinMax(V(0, 0, 0), V(63, 16, 2), "meters");
        box.Axes[0] = V(0.8, 0.6, 0);
        box.Axes[1] = V(-0.6, 0.8, 0);
        Assert.False(SectionBoxWriteRules.ExceedsFramingWidth(box, 1000));
    }

    [Fact]
    public void WidthWarningAccountsForRotationAndIgnoresClear()
    {
        Assert.False(SectionBoxWriteRules.ExceedsFramingWidth(null, 1000));
        var box = SectionBoxWriteRules.FromMinMax(V(0, 0, 0), V(50, 50, 1), "meters");
        Assert.False(SectionBoxWriteRules.ExceedsFramingWidth(box, 1000));
        box.Axes = SectionBoxGeometryRules.AxesFromQuaternion(0, 0, Math.Sin(Math.PI / 8), Math.Cos(Math.PI / 8));
        Assert.True(SectionBoxWriteRules.ExceedsFramingWidth(box, 1000));
    }

    public static IEnumerable<object[]> Rotations() => new[]
    {
        new object[] { 0.0, 0.0, 0.0, 1.0 },
        new object[] { 0.0, 0.0, 0.3826834324, 0.9238795325 },
        new object[] { 0.1, -0.7, 0.2, 0.3 },
        new object[] { 1.0, 0.0, 0.0, 0.0 },
        new object[] { 0.0, 0.7071067812, 0.7071067812, 0.0 },
    };

    [Theory]
    [MemberData(nameof(Rotations))]
    public void AxesRoundTripThroughTheQuaternion(double x, double y, double z, double w)
    {
        var axes = SectionBoxGeometryRules.AxesFromQuaternion(x, y, z, w);
        var q = SectionBoxWriteRules.QuaternionFromAxes(axes);
        Assert.Equal(4, q.Length);
        Assert.Equal(1.0, Math.Sqrt(q.Sum(value => value * value)), 9);
        var back = SectionBoxGeometryRules.AxesFromQuaternion(q[0], q[1], q[2], q[3]);
        for (var axis = 0; axis < 3; axis++)
        {
            Assert.Equal(axes[axis].X, back[axis].X, 9);
            Assert.Equal(axes[axis].Y, back[axis].Y, 9);
            Assert.Equal(axes[axis].Z, back[axis].Z, 9);
        }
    }

    [Fact]
    public void MinMaxBecomesAnAxisAlignedCanonicalBox()
    {
        var box = SectionBoxWriteRules.FromMinMax(V(-10, 0, 5), V(30, 8, 9), "meters");
        SectionBoxGeometryRules.Validate(box);
        Assert.Equal("meters", box.DocumentUnits);
        Assert.Equal(10, box.Center.X);
        Assert.Equal(4, box.Center.Y);
        Assert.Equal(7, box.Center.Z);
        Assert.Equal(20, box.HalfExtents.X);
        Assert.Equal(4, box.HalfExtents.Y);
        Assert.Equal(2, box.HalfExtents.Z);
        Assert.Equal(1, box.Axes[0].X);
        Assert.Equal(1, box.Axes[1].Y);
        Assert.Equal(1, box.Axes[2].Z);
        var error = Assert.Throws<ArgumentException>(() => SectionBoxWriteRules.FromMinMax(V(0, 0, 0), V(1, 0, 1), "meters"));
        Assert.Equal("max must be greater than min on every axis.", error.Message);
    }

    [Fact]
    public void TheClippingJsonParsesBackToTheSameBox()
    {
        var box = SectionBoxWriteRules.FromMinMax(V(-10, 0, 5), V(30, 8, 9), "meters");
        var json = SectionBoxWriteRules.BuildClippingJson(box, 0.1, -0.2, 0.3);
        var parsed = SectionBoxClippingParser.Parse(json);
        Assert.Equal(-10, parsed.Minimum.X, 12);
        Assert.Equal(0, parsed.Minimum.Y, 12);
        Assert.Equal(5, parsed.Minimum.Z, 12);
        Assert.Equal(30, parsed.Maximum.X, 12);
        Assert.Equal(8, parsed.Maximum.Y, 12);
        Assert.Equal(9, parsed.Maximum.Z, 12);
        Assert.Equal(0.1, parsed.EulerRadians.X, 12);
        Assert.Equal(-0.2, parsed.EulerRadians.Y, 12);
        Assert.Equal(0.3, parsed.EulerRadians.Z, 12);
    }

    [Theory]
    [InlineData("rotate", false, false, false, "operation must be set, clear or fit_selection.")]
    [InlineData("set", false, false, false, "set needs either box or both min and max.")]
    [InlineData("set", true, true, true, "set needs either box or both min and max.")]
    [InlineData("set", false, true, false, "set needs either box or both min and max.")]
    [InlineData("clear", true, false, false, "clear takes no box, min or max.")]
    public void BadRequestsAreRefusedWithAReason(string operation, bool withBox, bool withMin, bool withMax, string message)
    {
        var request = new SectionBoxRequest
        {
            Operation = operation,
            Box = withBox ? SectionBoxWriteRules.FromMinMax(V(0, 0, 0), V(1, 1, 1), "meters") : null,
            Min = withMin ? V(0, 0, 0) : null,
            Max = withMax ? V(1, 1, 1) : null,
        };
        Assert.Equal(message, SectionBoxWriteRules.Describe(request));
        Assert.Null(SectionBoxWriteRules.Describe(new SectionBoxRequest { Operation = "SET", Min = V(0, 0, 0), Max = V(1, 1, 1) }));
        Assert.Null(SectionBoxWriteRules.Describe(new SectionBoxRequest { Operation = "clear" }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FitSelectionAcceptsNoExplicitGeometryEvenWhenApplying(bool apply)
    {
        Assert.Null(SectionBoxWriteRules.Describe(new SectionBoxRequest { Operation = "FIT_SELECTION", Apply = apply }));
        for (var mask = 1; mask < 8; mask++)
        {
            var request = new SectionBoxRequest
            {
                Operation = "fit_selection", Apply = apply,
                Box = (mask & 1) != 0 ? SectionBoxWriteRules.FromMinMax(V(0, 0, 0), V(1, 1, 1), "meters") : null,
                Min = (mask & 2) != 0 ? V(0, 0, 0) : null,
                Max = (mask & 4) != 0 ? V(1, 1, 1) : null,
            };
            Assert.Equal("fit_selection takes no box, min or max.", SectionBoxWriteRules.Describe(request));
        }
    }

    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(1, 0, 1)]
    [InlineData(1, 1, 0)]
    [InlineData(-1, 1, 1)]
    [InlineData(1, -1, 1)]
    [InlineData(1, 1, -1)]
    [InlineData(double.NaN, 1, 1)]
    [InlineData(1, double.PositiveInfinity, 1)]
    [InlineData(1, 1, double.NegativeInfinity)]
    public void SelectionBoundsUseStrictFiniteNonDegenerateValidation(double x, double y, double z)
    {
        Assert.Throws<ArgumentException>(() => SectionBoxWriteRules.FromMinMax(V(0, 0, 0), V(x, y, z), "meters"));
    }

    [Fact]
    public void FitSelectionValidatesBeforeWritingAndUsesTheSharedReadbackWithoutSavingAViewpoint()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "SectionBoxService.cs"));
        var write = service.IndexOf("if (!view.TrySetClippingPlanes(", StringComparison.Ordinal);
        var validation = service.IndexOf("SectionBoxWriteRules.Describe(request)", StringComparison.Ordinal);
        var fit = service.IndexOf("operation == \"fit_selection\" ? FitSelection(document, units)", StringComparison.Ordinal);
        var dryRun = service.IndexOf("if (!result.Apply) return result;", StringComparison.Ordinal);
        var readback = service.IndexOf("result.ReadbackMatches = Matches(planned, result.Readback);", StringComparison.Ordinal);
        Assert.True(validation >= 0 && validation < fit && fit < dryRun && dryRun < write && write < readback);
        Assert.Contains("Enabled = operation != \"clear\"", service, StringComparison.Ordinal);
        var start = service.IndexOf("private static SectionBoxGeometry FitSelection(", StringComparison.Ordinal);
        var end = service.IndexOf("private static SectionBoxGeometry ReadBox(", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var selection = service[start..end];
        Assert.Contains("document.CurrentSelection.SelectedItems", selection, StringComparison.Ordinal);
        Assert.Contains("if (selection.Count == 0)", selection, StringComparison.Ordinal);
        Assert.Contains("bounds == null || bounds.IsEmpty", selection, StringComparison.Ordinal);
        Assert.Contains("throw new ArgumentException", selection, StringComparison.Ordinal);
        Assert.Contains("SectionBoxWriteRules.FromMinMax(", selection, StringComparison.Ordinal);
        foreach (var forbidden in new[] { "SavedViewpoints", "CurrentViewpoint", "ZoomBox", "SetClippingPlanes", "CopyFrom", "SetHidden" })
            Assert.DoesNotContain(forbidden, selection, StringComparison.Ordinal);
        Assert.DoesNotContain("SavedViewpoints", service, StringComparison.Ordinal);
        Assert.DoesNotContain("CurrentViewpoint", service, StringComparison.Ordinal);
    }

    [Fact]
    public void TheToolIsADryRunByDefaultInTheSectionsSet()
    {
        Assert.Equal("section_box", HostCommandNames.SectionBox);
        var type = typeof(NavisworksSectionPlanesTools).Assembly.GetTypes()
            .Single(item => item.GetMethods().Any(method => method.Name == "SectionBox" && method.GetCustomAttributes().Any(a => a.GetType().Name == "McpServerToolAttribute")));
        var parameters = type.GetMethod("SectionBox")!.GetParameters();
        Assert.Equal(false, parameters.Single(item => item.Name == "apply").DefaultValue);
        foreach (var name in new[] { "operation", "box", "min", "max" })
            Assert.Contains(parameters, item => item.Name == name);
        Assert.NotNull(typeof(SectionBoxResponse).GetProperty("ReadbackMatches"));
        Assert.NotNull(typeof(SectionBoxResponse).GetProperty("Box"));
    }

    [Fact]
    public void ThePluginWritesThroughTheContractAndReadsBack()
    {
        var root = Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services");
        var service = File.ReadAllText(Path.Combine(root, "SectionBoxService.cs"));
        foreach (var expected in new[]
        {
            "SectionBoxWriteRules.Describe(", "SectionBoxWriteRules.QuaternionFromAxes(", "SectionBoxWriteRules.BuildClippingJson(",
            ".ToEulerAngles()", "TrySetClippingPlanes(", "SectionBoxClippingParser.Parse(",
        })
            Assert.Contains(expected, service, StringComparison.Ordinal);
    }
}
