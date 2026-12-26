using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashStatusBepAcceptance
{
    [Fact]
    public void AReviewCarriesExplicitRulesWithoutAuthorizingChanges()
    {
        var request = new ClashSetStatusRequest { Bep = new ClashBepReview { ToleranceMm = 10 } };
        Assert.Empty(request.Bep.AuthorizedRuleIds);
        Assert.NotEqual(true, request.Apply);
    }
}
