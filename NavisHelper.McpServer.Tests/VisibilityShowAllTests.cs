using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class VisibilityShowAllTests
{
    [Fact]
    public void LaterMutationFailureRetainsWarningAndDoesNotClaimSuccess()
    {
        var result = new ShowAllResponse { Apply = true };
        result.RevealInPasses(new[] { 1 }, () => new[] { 2 }, items =>
        {
            if (items[0] == 2) throw new InvalidOperationException("failed");
        });
        Assert.Null(result.RemainingHiddenCount);
        Assert.Null(result.RevealedItemCount);
        Assert.Contains(result.Warnings, w => w.Contains("1 confirmed"));
    }

    [Fact]
    public void RechecksNestedItemsByIdentityRatherThanCount()
    {
        var calls = 0;
        var result = new ShowAllResponse { Apply = true };
        result.RevealInPasses(new[] { "parent" }, () => calls == 1 ? new[] { "child" } : Array.Empty<string>(),
            _ => calls++);
        Assert.Equal(2, calls);
        Assert.Equal(2, result.RevealedItemCount);
        Assert.Equal(0, result.RemainingHiddenCount);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void UnchangedHiddenIdentitiesStopAfterOnePass()
    {
        var calls = 0;
        var result = new ShowAllResponse { Apply = true };
        result.RevealInPasses(new[] { "a", "b" }, () => new[] { "b", "a" }, _ => calls++);
        Assert.Equal(1, calls);
        Assert.Equal(0, result.RevealedItemCount);
        Assert.Equal(2, result.RemainingHiddenCount);
        Assert.NotEmpty(result.Warnings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StopsBeforeMutationOnCancellationOrDeadline(bool cancel)
    {
        using var cancellation = new CancellationTokenSource();
        if (cancel) cancellation.Cancel();
        using var deadline = HostRequestDeadline.Begin(10, () => cancel ? 0 : 10, cancellation.Token);
        var result = new ShowAllResponse { Apply = true };
        result.RevealInPasses(new[] { "a" }, () => throw new Exception("searched"), _ => throw new Exception("mutated"));
        Assert.Equal(0, result.RevealedItemCount);
        Assert.Equal(1, result.RemainingHiddenCount);
        Assert.NotEmpty(result.Warnings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationAfterMutationAndVerificationFailureReportUnknownCounts(bool cancel)
    {
        using var cancellation = new CancellationTokenSource();
        using var deadline = HostRequestDeadline.Begin(10000, () => 0, cancellation.Token);
        var result = new ShowAllResponse { Apply = true };
        result.RevealInPasses(new[] { "a" }, () => throw new Exception("native search failed"),
            _ => { if (cancel) cancellation.Cancel(); });
        Assert.Null(result.RevealedItemCount);
        Assert.Null(result.RemainingHiddenCount);
        Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public void PassBudgetBoundsAContinuouslyExposedChain()
    {
        var calls = 0;
        var result = new ShowAllResponse { Apply = true };
        result.RevealInPasses(new[] { 0 }, () => new[] { calls }, _ => calls++);
        Assert.Equal(8, calls);
        Assert.Equal(8, result.RevealedItemCount);
        Assert.Equal(1, result.RemainingHiddenCount);
        Assert.NotEmpty(result.Warnings);
    }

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
