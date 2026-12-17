using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class SavedViewpointAuditTests
{
    [Fact]
    public void Read_StoredCameraAndDisabledClipping_PreservesZeroAndFalse()
    {
        var audit = SavedViewpointAuditReader.Read(new
        {
            Viewpoint = new { Position = new { X = 0d, Y = 2d, Z = 3d }, Projection = "Orthographic",
                HeightField = 20d, ClipPlanes = new { Enabled = false, Mode = "Box" } },
            Redlines = new EmptyList()
        });
        Assert.Equal(0d, audit.Position.X);
        Assert.Equal("Orthographic", audit.Projection);
        Assert.Equal(20d, audit.HeightField);
        Assert.False(audit.ClippingEnabled);
        Assert.Equal("available", audit.MarkupStatus);
        Assert.Equal(((int?)0, (int?)0, (int?)0), (audit.ArrowCount, audit.RectangleCount, audit.OtherMarkupCount));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("invalid JSON")]
    [InlineData("{\"Type\":\"RedlineCollection\",\"Values\":[{\"Type\":'RedlineArrow'}]}")]
    [InlineData("{\"Type\":\"RedlineCollection\",\"Values\":[null]}")]
    public void Read_UnknownOrMalformedFields_AreUnavailable(string? redlines)
    {
        var audit = SavedViewpointAuditReader.Read(new { Redlines = redlines });
        Assert.Null(audit.Position);
        Assert.Null(audit.HeightField);
        Assert.Null(audit.ClippingEnabled);
        Assert.Equal("unavailable", audit.MarkupStatus);
        Assert.Null(audit.ArrowCount);
        Assert.Null(audit.OtherMarkupCount);
    }

    private sealed class EmptyList { public int Size() => 0; }

    [Fact]
    public void Page_MixedTree_AuditsOnlyReturnedViewsAndKeepsDefaultUnaudited()
    {
        var rows = Enumerable.Range(0, 205).Select(i => new SavedViewpointItemInfo
            { ItemId = "sv:" + i, Type = i == 0 ? "FolderItem" : "SavedViewpoint" }).ToList();
        var reads = new List<int>();
        SavedViewpointAuditInfo Read(int i) { reads.Add(i); return new(); }
        var defaults = SavedViewpointAuditReader.Page(rows, new(), Read);
        Assert.Equal(200, defaults.ReturnedItemCount);
        Assert.Equal(200, defaults.NextOffset);
        Assert.Empty(reads);
        Assert.All(defaults.Items, row => Assert.Null(row.Audit));
        var first = SavedViewpointAuditReader.Page(rows, new() { IncludeAudit = true, Limit = 1000 }, Read);
        Assert.Equal(100, first.ReturnedItemCount);
        Assert.Equal(Enumerable.Range(1, 99), reads);
        Assert.Null(first.Items[0].Audit);
        var second = SavedViewpointAuditReader.Page(rows,
            new() { IncludeAudit = true, Offset = first.NextOffset, Limit = 1000 }, Read);
        Assert.Equal(100, second.Offset);
        Assert.True(second.Truncated);
        var last = SavedViewpointAuditReader.Page(rows, new() { Offset = second.NextOffset }, Read);
        Assert.Equal(5, last.ReturnedItemCount);
        Assert.False(last.Truncated);
        Assert.Null(last.NextOffset);
        Assert.Empty(SavedViewpointAuditReader.Page(rows, new() { Offset = int.MaxValue }, Read).Items);
    }

    [Fact]
    public void Read_ThrowingOrNonFiniteStoredFields_DoNotInventCameraData()
    {
        var audit = SavedViewpointAuditReader.Read(new { Viewpoint = new
            { Position = new { X = double.NaN, Y = 0d, Z = 0d }, HeightField = double.PositiveInfinity } });
        Assert.Null(audit.Position);
        Assert.Null(audit.HeightField);
        Assert.Null(SavedViewpointAuditReader.Read(new ThrowingSavedView()).Position);
    }

    [Fact]
    public void Page_SizeBoundary_IsResumableAndOversizedRowsFailExplicitly()
    {
        var rows = Enumerable.Range(0, 3).Select(i => new SavedViewpointItemInfo
            { Type = "SavedViewpoint", Path = new string('x', 180000) }).ToList();
        var page = SavedViewpointAuditReader.Page(rows, new() { IncludeAudit = true }, _ => new());
        Assert.Equal(2, page.ReturnedItemCount);
        Assert.True(page.Truncated);
        var rest = SavedViewpointAuditReader.Page(rows,
            new() { IncludeAudit = true, Offset = page.NextOffset }, _ => new());
        Assert.Single(rest.Items);
        Assert.False(rest.Truncated);
        rows[0].Path = new string('x', 600000);
        Assert.Throws<InvalidOperationException>(() => SavedViewpointAuditReader.Page(rows, new(), _ => new()));
        Assert.Equal("unavailable", SavedViewpointAuditReader.Read(new { Redlines = rows[0].Path }).MarkupStatus);
    }

    [Fact]
    public void Page_ClampsNegativeOffsetAndZeroLimit_AndOmitsIdsOnRequest()
    {
        var row = new SavedViewpointItemInfo { ItemId = "sv:0000", Type = "SavedViewpoint" };
        var page = SavedViewpointAuditReader.Page(new[] { row },
            new() { Offset = -10, Limit = 0, IncludeItemIds = false }, _ => throw new Exception("Audit was not requested"));
        Assert.Equal(0, page.Offset);
        Assert.Single(page.Items);
        Assert.Null(row.ItemId);
    }

    [Fact]
    public void StoredNativeListReportsTypedPrimitives()
    {
        var audit = SavedViewpointAuditReader.Read(new { Redlines = new StoredList() });
        Assert.Equal("available", audit.MarkupStatus);
        Assert.Equal(1, audit.ArrowCount);
        Assert.Equal(1, audit.OtherMarkupCount);
    }

    [Fact]
    public void RecognizesOrderedHelperGeometryButNotAnExtraLooseLine()
    {
        var lines = new List<double[]> { new[] { 0d, 0, 1, 0 }, new[] { 1d, 0, 1, 1 }, new[] { 1d, 1, 0, 1 }, new[] { 0d, 1, 0, 0 } };
        foreach (var l in ArrowLineGeometryHelper.Build(1, 2, 3, 4))
            lines.Add(new[] { l.StartX, l.StartY, l.EndX, l.EndY });
        lines.Add(new[] { 0d, 0, 2, 2 });
        int a = 0, r = 0, other = 0;
        SavedViewpointAuditReader.CountLines(lines, ref a, ref r, ref other);
        Assert.Equal((1, 1, 1), (a, r, other));
    }

    private sealed class StoredList
    {
        public int Size() => 2;
        public object ItemAt(int i) => i == 0 ? new NativeArrow() : new object();
    }

    private sealed class NativeArrow { public string GetRedlineType() => "eARROW"; }

    private sealed class ThrowingSavedView
    {
        public object Viewpoint => throw new InvalidOperationException("Unreadable stored camera");
    }
}
