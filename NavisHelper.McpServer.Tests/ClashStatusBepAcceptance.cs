using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashStatusBepAcceptance
{
    [Fact]
    public void AReviewCarriesExplicitRulesWithoutAuthorizingChanges()
    {
        var request = new ClashSetStatusRequest
        {
            TestHandle = "clash-test:1",
            Bep = new ClashBepReview { ToleranceMm = 10 }
        };
        Assert.Equal(10d, request.Bep.ToleranceMm);
        Assert.NotEqual(true, request.Apply);
        Assert.NotNull(typeof(ClashSetStatusResponse).GetProperty("BepEvidence"));
    }
}
