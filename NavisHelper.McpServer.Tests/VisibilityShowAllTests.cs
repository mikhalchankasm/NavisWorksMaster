using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class VisibilityShowAllTests
{
    [Theory]
    [InlineData(true, 0, 0, false)]
    [InlineData(true, 2, 2, true)]
    [InlineData(true, 9, 9, true)]
    [InlineData(true, null, null, true)]
    [InlineData(false, 0, null, false)]
    public void OnlyAConfirmedApplyReportsClear(bool apply, int? remaining, int? expected, bool warning)
    {
        var result = new ShowAllResponse { Apply = apply, CurrentlyHiddenItemCount = 5, WouldRevealItemCount = 5 };
        result.RecordRemaining(remaining);
        Assert.Equal(5, result.CurrentlyHiddenItemCount);
        Assert.Equal(5, result.WouldRevealItemCount);
        Assert.Equal(expected, result.RemainingHiddenCount);
        Assert.Equal(warning, result.Warnings.Count > 0);
        var summary = Assert.IsType<Dictionary<string, object>>(ResponseSummaryFormatter.Build(result));
        Assert.Equal(5, summary["currently_hidden_item_count"]);
        Assert.Equal(expected, summary["remaining_hidden_count"]);
    }
}
