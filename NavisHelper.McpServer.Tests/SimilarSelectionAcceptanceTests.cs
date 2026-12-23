using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class SimilarSelectionAcceptanceTests
{
    [Theory]
    [InlineData("instances")]
    [InlineData("same_name")]
    [InlineData("same_type")]
    public void TargetsOnlyTheCurrentSelection(string mode)
    {
        var request = new SelectItemsRequest { Mode = mode };
        Assert.Null(SelectItemsRules.DescribeError(request));
        Assert.Equal(mode, SelectItemsRules.NormalizeMode(mode));
        request.Clear = true;
        Assert.NotNull(SelectItemsRules.DescribeError(request));
        request.Clear = false;
        request.MatchHandles.Add("h");
        Assert.NotNull(SelectItemsRules.DescribeError(request));
    }
}
