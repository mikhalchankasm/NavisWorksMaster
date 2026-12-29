using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #1248: placing a camera on a found item took a selection and a CSV file, because find_items returned no box.
public sealed class FindItemsBoundingBoxesTests
{
    private static BoundingBoxInfo Box(double x) => new() { Center = new Point3Info { X = x } };

    private static FindItemsResponse Response() => new()
    {
        Results =
        {
            new FindItemsResult
            {
                Matches = { new FindItemsMatch { MatchHandle = "h1" }, new FindItemsMatch { MatchHandle = "h2" } },
                ConditionMatches = { new FindItemsConditionMatch { MatchHandle = "h3" }, new FindItemsConditionMatch() },
            },
        },
    };

    [Fact]
    public void EveryHandleGetsItsOwnBox_AndAConditionWithoutAHandleIsSkipped()
    {
        var response = Response();
        FindItemsBoundingBoxes.Fill(response, handle => handle == "h2" ? null : Box(handle[1] - '0'), () => false);

        var result = response.Results[0];
        Assert.Equal(1, result.Matches[0].BoundingBox.Center.X);
        Assert.Null(result.Matches[1].BoundingBox);
        Assert.Equal(3, result.ConditionMatches[0].BoundingBox.Center.X);
        Assert.Null(result.ConditionMatches[1].BoundingBox);
        Assert.Empty(response.Warnings);
    }

    [Fact]
    public void TheTimeLimit_KeepsTheHandlesAndSaysHowManyBoxesAreMissing()
    {
        var response = Response();
        var reads = 0;
        FindItemsBoundingBoxes.Fill(response, _ => Box(++reads), () => reads == 1);

        Assert.Equal(1, reads);
        Assert.NotNull(response.Results[0].Matches[0].BoundingBox);
        Assert.Equal("h2", response.Results[0].Matches[1].MatchHandle);
        Assert.Null(response.Results[0].Matches[1].BoundingBox);
        Assert.Contains("2 match handle(s) have no boundingBox", Assert.Single(response.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void ALargeHandleInterruptedByTheTimeLimit_IsNotReportedAsHavingNoGeometry()
    {
        var response = Response();
        var stopped = false;
        FindItemsBoundingBoxes.Fill(response, _ => { stopped = true; return null; }, () => stopped);

        Assert.Contains("3 match handle(s) have no boundingBox", Assert.Single(response.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void CountOnly_IsRefusedBecauseItReturnsNoHandles()
    {
        Assert.Contains("countOnly", FindItemsBoundingBoxes.Describe(
            new FindItemsRequest { IncludeBoundingBox = true, CountOnly = true }), StringComparison.Ordinal);
        Assert.Null(FindItemsBoundingBoxes.Describe(new FindItemsRequest { IncludeBoundingBox = true }));
        Assert.Null(FindItemsBoundingBoxes.Describe(new FindItemsRequest { CountOnly = true }));
    }
}
