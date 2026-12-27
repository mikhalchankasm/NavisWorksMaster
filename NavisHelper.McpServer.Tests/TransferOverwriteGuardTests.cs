using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #1187: an overwrite whose source references all miss used to leave an empty set or clash side behind.
public sealed class TransferOverwriteGuardTests
{
    [Theory]
    [InlineData(3, 0, 0, true)]
    [InlineData(3, 1, 0, false)]
    [InlineData(3, 3, 0, false)]
    [InlineData(0, 0, 0, false)]
    [InlineData(3, 0, 1, false)]
    public void OnlyAKnownTotalLossBlocksTheOverwrite(int source, int resolved, int notEvaluated, bool lost) =>
        Assert.Equal(lost, TransferOverwriteGuard.LostEverything(source, resolved, notEvaluated));

    [Fact]
    public void TheReasonNamesWhatWasLostAndThatNothingChanged()
    {
        var reason = TransferOverwriteGuard.Reason("side A", 3);
        Assert.Contains("3 source reference(s) of side A", reason, System.StringComparison.Ordinal);
        Assert.Contains("unchanged", reason, System.StringComparison.Ordinal);
    }
}
