using NavisHelper.Agent.Contracts;
using Newtonsoft.Json;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class OpeningReviewTests
{
    private static OpeningEvidence E(string id = "lower", double z = 0, string kind = "explicit_opening") => new()
    {
        SourceId = "record:" + id, WallKey = "wall", OpeningKey = id, EvidenceKind = kind,
        MinMm = new[] { 0d, 0, z }, MaxMm = new[] { 1000d, 200, z + 1000 }
    };
    private static OpeningInventory I(string source, params OpeningEvidence[] rows) => new()
    {
        SourceId = source, FilterId = source + ":opening-search", Complete = true, UnambiguousWalls = true,
        WallKeys = new[] { "wall" }, Openings = rows
    };
    private static OpeningReviewRequest R(params OpeningEvidence[] right) => new()
    {
        Left = I("left", E()), Right = I("right", right), AlignmentId = "fixture:document-frame"
    };
    private static OpeningReviewRow One(OpeningReviewRequest r) => Assert.Single(OpeningReview.Execute(r));

    [Theory]
    [InlineData(0, "identical_extents")]
    [InlineData(10, "identical_extents")]
    [InlineData(11, "changed_extents")]
    public void ExplicitOpeningExtentsRespectToleranceAndKeepIdentity(double shift, string reason)
    {
        var r = R(E(z: shift)); var row = One(r);
        Assert.True(row.Confirmed); Assert.Equal(reason, row.Reason);
        Assert.Same(r.Left.Openings[0], Assert.Single(row.Left));
        Assert.Same(r.Right.Openings[0], Assert.Single(row.Right));
        Assert.Equal(new[] { -100d, -100, -100 }, row.ViewMinMm);
        Assert.Equal(new[] { 1100d, 300, 1100 + shift }, row.ViewMaxMm);
        Assert.Equal(0, r.Left.Openings[0].MinMm[2]);
    }

    [Fact]
    public void MissingAndStackedOpeningsRemainSeparateInBothDirections()
    {
        var r = R(E(), E("upper", 3000, "geometry_void"));
        r.Left.Openings = new[] { E("upper", 3000), E() };
        Assert.All(OpeningReview.Execute(r), x => Assert.Equal("identical_extents", x.Reason));
        r.Right.Openings = new[] { E() };
        var missing = OpeningReview.Execute(r).Single(x => x.Reason == "missing_right");
        Assert.True(missing.Confirmed); Assert.Equal("upper", Assert.Single(missing.Left).OpeningKey);
        (r.Left, r.Right) = (r.Right, r.Left);
        Assert.True(OpeningReview.Execute(r).Single(x => x.Reason == "missing_left").Confirmed);
    }

    [Theory]
    [InlineData("incomplete")][InlineData("segmentation")][InlineData("alignment")][InlineData("wall")]
    [InlineData("box")][InlineData("duplicate")][InlineData("identity")][InlineData("renamed")]
    [InlineData("repeatedId")]
    public void MissingCannotBeConfirmedFromIncompleteOrAmbiguousData(string problem)
    {
        var r = R();
        switch (problem)
        {
            case "incomplete": r.Right.Complete = false; break;
            case "segmentation": r.Right.UnambiguousWalls = false; break;
            case "alignment": r.AlignmentId = null; break;
            case "wall": r.Right.WallKeys = new[] { "segment-a", "segment-b" }; break;
            case "box": r.Left.Openings[0].EvidenceKind = "bounding_box"; break;
            case "duplicate": r.Left.Openings = new[] { E(), E() }; break;
            case "repeatedId":
                r.Left.Openings = [E(), E("other")]; r.Left.Openings[1].SourceId = E().SourceId; r.Right.Openings = [E()]; break;
            case "identity": r.Left.Openings[0].SourceId = null; break;
            case "renamed": r.Right.Openings = new[] { E("different-key") }; break;
        }
        Assert.All(OpeningReview.Execute(r), x => { Assert.False(x.Confirmed); Assert.StartsWith("unresolved:", x.Reason); });
    }

    [Fact]
    public void NearbySolidIsUnresolvedAndCannotStandInForAnOpening()
    {
        var r = R(E(), E("nearby-pipe", 1, "solid"));
        var rows = OpeningReview.Execute(r);
        Assert.Equal("identical_extents", rows[0].Reason);
        Assert.False(rows[1].Confirmed); Assert.Equal("nearby-pipe", Assert.Single(rows[1].Right).OpeningKey);
        r.Right.Openings = Array.Empty<OpeningEvidence>(); r.Left.Openings[0].EvidenceKind = null;
        Assert.False(One(r).Confirmed);
    }

    [Theory]
    [InlineData(double.NaN)][InlineData(double.PositiveInfinity)][InlineData(-1)]
    public void RejectsInvalidTolerance(double tolerance)
    {
        var r = R(); r.ToleranceMm = tolerance;
        Assert.Throws<ArgumentException>(() => OpeningReview.Execute(r));
    }

    [Fact]
    public void InvalidBoundsAndEmptyInventoriesProduceExplicitUnresolvedResults()
    {
        var r = R(E()); r.Right.Openings[0].MinMm[2] = double.NaN;
        Assert.False(One(r).Confirmed); Assert.Null(One(r).ViewMinMm);
        r.Left.Openings = r.Right.Openings = Array.Empty<OpeningEvidence>();
        Assert.False(One(r).Confirmed); Assert.Contains("no opening records", One(r).Reason);
    }

    [Theory]
    [InlineData("units")][InlineData("source")][InlineData("filter")][InlineData("null")][InlineData("limit")]
    public void MalformedOrOversizedInventoriesAreRejected(string problem)
    {
        var r = R();
        switch (problem)
        {
            case "units": r.Units = "m"; break;
            case "source": r.Right.SourceId = r.Left.SourceId; break;
            case "filter": r.Left.FilterId = " "; break;
            case "null": r.Left.Openings = new OpeningEvidence[] { null! }; break;
            case "limit": r.Left.Openings = Enumerable.Repeat(E(), 5001).ToArray(); break;
        }
        Assert.Throws<ArgumentException>(() => OpeningReview.Execute(r));
    }

    [Theory]
    [InlineData("short")][InlineData("flat")][InlineData("reversed")][InlineData("infinity")][InlineData("range")]
    public void InvalidGeometryNeverConfirmsAnOpening(string problem)
    {
        var r = R(E()); var e = r.Right.Openings[0];
        if (problem == "short") e.MinMm = new double[2];
        if (problem == "flat") e.MaxMm[0] = 0;
        if (problem == "reversed") e.MinMm[0] = 2000;
        if (problem == "infinity") e.MaxMm[0] = double.PositiveInfinity;
        if (problem == "range") e.MaxMm[0] = 1e13;
        Assert.False(One(r).Confirmed); Assert.Null(One(r).ViewMinMm);
    }

    [Fact]
    public void OptionalRequestSurvivesTransportAndRejectsConflictingNativeInputs()
    {
        var request = new CompareItemsRequest { MatchBy = "name", Select = "none", OpeningReview = R() };
        request = JsonConvert.DeserializeObject<CompareItemsRequest>(JsonConvert.SerializeObject(request))!;
        Assert.Empty(CompareItemsCommand.Validate(request)); Assert.Equal("missing_right", One(request.OpeningReview).Reason);
        request.UseSelection = true; Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(request));
        request.UseSelection = false; request.LeftRootIndex = 0; Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(request));
        request.LeftRootIndex = null; request.ResultKind = "different"; Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(request));
        request.ResultKind = "none"; request.Fingerprint = "old"; Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(request));
        request.Fingerprint = null;
        request.LeftHandle = "handle"; Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(request));
        request.LeftHandle = null; request.Apply = true; Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(request));
        request.Apply = false; request.RightHandle = "handle"; Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(request));
        request.RightHandle = null; request.Select = "different"; Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(request));
        request.Select = "none"; request.MatchBy = "geometry"; Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(request));
        request.MatchBy = "name";
        request.Apply = false; request.Compare = new[] { "geometry" };
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(request));
        request.OpeningReview = null; request.Compare = null; request.LeftHandle = "a"; request.RightHandle = "b";
        Assert.Equal(new[] { "geometry", "properties" }, CompareItemsCommand.Validate(request));
    }
}
