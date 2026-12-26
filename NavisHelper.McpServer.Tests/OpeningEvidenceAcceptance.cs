using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class OpeningEvidenceAcceptance
{
    [Fact]
    public void ABoxWithoutExplicitOpeningEvidenceCannotConfirmMissingVoid()
    {
        var a = new OpeningEvidence { SourceId = "A-77", WallKey = "north", OpeningKey = "top", MinMm = [0, 0, 0], MaxMm = [2, 2, 2] };
        OpeningInventory Side(string id, params OpeningEvidence[] items) => new() { SourceId = id, FilterId = id, Complete = true,
            UnambiguousWalls = true, WallKeys = ["north"], Openings = items };
        var request = new OpeningReviewRequest { Left = Side("A", a), Right = Side("B"), AlignmentId = "aligned" };
        Assert.False(Assert.Single(OpeningReview.Execute(request)).Confirmed);
        a.EvidenceKind = "explicit_opening";
        Assert.True(Assert.Single(OpeningReview.Execute(request)).Confirmed);
    }
}
