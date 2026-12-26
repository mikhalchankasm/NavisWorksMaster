using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class OpeningEvidenceAcceptance
{
    [Fact]
    public void ABoxWithoutExplicitOpeningEvidenceCannotConfirmMissingVoid()
    {
        var a = new OpeningEvidence { SourceId = "A-77", WallKey = "north", OpeningKey = "top" };
        var rows = OpeningReview.Compare(new[] { a }, Array.Empty<OpeningEvidence>(), 10);
        var row = Assert.Single(rows);
        Assert.False(row.Confirmed);
        Assert.False(string.IsNullOrWhiteSpace(row.Reason));
    }
}
