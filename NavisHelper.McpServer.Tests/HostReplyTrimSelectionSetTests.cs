using NavisHelper.Agent.Host;
using Newtonsoft.Json.Linq;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class HostReplyTrimSelectionSetTests
{
    private static JObject Page(int offset, int count, int total) => new()
    {
        ["offset"] = offset,
        ["next_offset"] = offset + count < total ? new JValue(offset + count) : JValue.CreateNull(),
        ["returned_item_count"] = count,
        ["filtered_item_count"] = total,
        ["truncated"] = offset + count < total,
        ["items"] = new JArray(Enumerable.Range(offset, count)),
    };

    [Fact]
    public void FollowingTrimmedSelectionSetPages_ReturnsEveryRowOnce()
    {
        const int total = 37;
        var seen = new List<int>();
        var offset = 0;
        for (var guard = 0; guard < total; guard++)
        {
            var page = Page(offset, Math.Min(8, total - offset), total);
            while (((JArray)page["items"]!).Count > 2)
                Assert.True(HostReplyArrayTrimmer.TrimLargestArray(page));
            seen.AddRange(page["items"]!.Values<int>());
            if (!page.Value<bool>("truncated"))
                break;
            offset = page.Value<int>("next_offset");
        }

        Assert.Equal(Enumerable.Range(0, total), seen);
    }

    [Fact]
    public void FinalSelectionSetPageWithoutCursor_GetsOneWhenTrimmed()
    {
        var page = Page(10, 4, 14);
        page.Remove("next_offset");

        Assert.True(HostReplyArrayTrimmer.TrimLargestArray(page));

        Assert.Equal(12, page.Value<int>("next_offset"));
        Assert.Equal(2, page.Value<int>("returned_item_count"));
        Assert.True(page.Value<bool>("truncated"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SingleSelectionSetRow_KeepsTheFinalCursorShape(bool omitCursor)
    {
        var page = Page(10, 1, 11);
        if (omitCursor)
            page.Remove("next_offset");
        var original = page.DeepClone();

        Assert.False(HostReplyArrayTrimmer.TrimLargestArray(page));

        Assert.True(JToken.DeepEquals(original, page));
    }

    [Fact]
    public void TrimmingNestedSelectionSetItems_DoesNotChangeOuterPaging()
    {
        var page = Page(10, 2, 20);
        page["nested"] = new JObject { ["items"] = new JArray(Enumerable.Range(0, 8)) };

        Assert.True(HostReplyArrayTrimmer.TrimLargestArray(page));

        Assert.Equal(12, page.Value<int>("next_offset"));
        Assert.Equal(2, page.Value<int>("returned_item_count"));
        Assert.Equal(2, ((JArray)page["items"]!).Count);
        Assert.Equal(4, ((JArray)page["nested"]!["items"]!).Count);
    }
}
