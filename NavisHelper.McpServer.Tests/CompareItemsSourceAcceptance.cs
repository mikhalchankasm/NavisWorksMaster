using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class CompareItemsSourceAcceptance
{
    [Fact]
    public void TwoSourcesAndConflictingSelectorsFailBeforeComparison()
    {
        var r = new CompareItemsRequest { MatchBy = "geometry", Select = "none", UseSelection = true };
        Assert.Equal(new[] { "geometry", "properties" }, CompareItemsCommand.Validate(r));
        r.LeftRootIndex = 0;
        r.RightRootIndex = 1;
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(r));
        r.UseSelection = false;
        Assert.Equal(new[] { "geometry", "properties" }, CompareItemsCommand.Validate(r));
        r.RightRootIndex = 0;
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(r));
        r.RightRootIndex = 1;
        r.LeftHandle = "stale";
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(r));
    }
}
