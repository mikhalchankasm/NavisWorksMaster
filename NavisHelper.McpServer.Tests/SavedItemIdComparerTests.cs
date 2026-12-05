using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class SavedItemIdComparerTests
{
    [Fact]
    public void DescendingOrderStaysNumericPastNineThousandNineHundredNinetyNineSiblings()
    {
        var ids = new[] { "sv:9999", "sv:10000", "sv:0002", "sv:10001.0003" };

        var ordered = ids.OrderByDescending(id => id, SavedItemIdComparer.Instance).ToArray();

        // Ordinal order would put "sv:9999" first and delete it before "sv:10000",
        // renumbering the later sibling that is still pending.
        Assert.Equal(new[] { "sv:10001.0003", "sv:10000", "sv:9999", "sv:0002" }, ordered);
        Assert.Equal("sv:9999", ids.OrderByDescending(id => id, StringComparer.Ordinal).First());
    }

    [Fact]
    public void DescendantsSortAfterTheirFolderSoTheyAreDeletedFirst()
    {
        var ids = new[] { "sv:0001", "sv:0001.0002", "sv:0001.0002.0000", "sv:0001.0010" };

        var ordered = ids.OrderByDescending(id => id, SavedItemIdComparer.Instance).ToArray();

        Assert.Equal(new[] { "sv:0001.0010", "sv:0001.0002.0000", "sv:0001.0002", "sv:0001" }, ordered);
    }

    [Fact]
    public void MalformedIdsSortAfterNumericOnesSoTheOrderStaysTransitive()
    {
        var comparer = SavedItemIdComparer.Instance;
        Assert.True(comparer.Compare("sv:9999", "sv:10000") < 0);
        Assert.True(comparer.Compare("sv:10000", "sv:2x") < 0);
        Assert.True(comparer.Compare("sv:9999", "sv:2x") < 0);
        Assert.True(comparer.Compare("sv:2x", "sv:3x") < 0);
        Assert.Equal(0, comparer.Compare("sv:0007", "sv:7"));
    }
}
