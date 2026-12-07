using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Host;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #800 (post-2.30 audit F05): when the host halves a paged array to fit the
// reply frame, the page's own cursor and counts must describe the rows actually returned.
public sealed class HostReplyTrimPagingAcceptanceTests
{
    private static JObject ResultsPage(int offset, int count, int total)
    {
        var results = new JArray(Enumerable.Range(offset, count).Select(index => new JObject { ["index"] = index + 1 }));
        return new JObject
        {
            ["result_offset"] = offset,
            ["returned_result_count"] = count,
            ["next_result_offset"] = Math.Min(offset + count, total),
            ["has_more_results"] = offset + count < total,
            ["truncated"] = offset + count < total,
            ["results"] = results,
        };
    }

    [Fact]
    public void TrimmingResults_RepairsTheCursorAndCounts()
    {
        var page = ResultsPage(offset: 0, count: 500, total: 500);

        Assert.True(HostReplyArrayTrimmer.TrimLargestArray(page));

        var kept = ((JArray)page["results"]!).Count;
        Assert.Equal(250, kept);
        Assert.Equal(kept, (int)page["returned_result_count"]!);
        Assert.Equal(kept, (int)page["next_result_offset"]!);
        Assert.True((bool)page["has_more_results"]!);
        Assert.Contains("results", page["truncated_fields"]!.Select(item => (string)item!));
    }

    [Fact]
    public void FollowingTheRepairedCursor_RetrievesEveryRowOnce()
    {
        const int total = 1000;
        var seen = new List<int>();
        var offset = 0;
        var guard = 0;
        while (guard++ < 100)
        {
            var count = Math.Min(400, total - offset);
            var page = ResultsPage(offset, count, total);
            // The transport keeps halving while the reply is too large; model a frame that holds 100 rows.
            while (((JArray)page["results"]!).Count > 100)
                Assert.True(HostReplyArrayTrimmer.TrimLargestArray(page));
            seen.AddRange(((JArray)page["results"]!).Select(row => (int)row["index"]!));
            if (!(bool)page["has_more_results"]!)
                break;
            offset = (int)page["next_result_offset"]!;
        }

        Assert.Equal(Enumerable.Range(1, total), seen);
    }

    [Theory]
    [InlineData(14)]
    [InlineData(30)]
    public void TrimmingSelectionSets_ReturnsTheCursorForTheRowsActuallySent(int total)
    {
        var serializer = JsonSerializer.Create(HostRequestJsonParser.CreateJsonSettings());
        var page = JObject.FromObject(new ListSelectionSetsResponse
        {
            TotalItemCount = total + 5,
            FilteredItemCount = total,
            Offset = 10,
            NextOffset = total > 14 ? 14 : null,
            ReturnedItemCount = 4,
            Truncated = total > 14,
            Items = Enumerable.Range(10, 4).Select(index => new SelectionSetItemInfo { Index = index }).ToList(),
        }, serializer);

        Assert.True(HostReplyArrayTrimmer.TrimLargestArray(page));

        var returned = page.ToObject<ListSelectionSetsResponse>(serializer)!;
        Assert.Equal(new[] { 10, 11 }, returned.Items.Select(item => item.Index));
        Assert.Equal(2, returned.ReturnedItemCount);
        Assert.Equal(12, returned.NextOffset);
        Assert.True(returned.Truncated);
        Assert.Equal(total, returned.FilteredItemCount);
    }

    [Fact]
    public void TrimmingOtherItems_DoesNotMoveTheirCursor()
    {
        var page = new JObject
        {
            ["offset"] = 10,
            ["next_offset"] = 14,
            ["returned_item_count"] = 4,
            ["items"] = new JArray(Enumerable.Range(10, 4)),
        };

        Assert.True(HostReplyArrayTrimmer.TrimLargestArray(page));

        Assert.Equal(14, page.Value<int>("next_offset"));
        Assert.Equal(2, page.Value<int>("returned_item_count"));
    }

    [Fact]
    public void TrimmingGroups_KeepsItsExistingRepair()
    {
        var page = new JObject
        {
            ["group_offset"] = 10,
            ["groups"] = new JArray(Enumerable.Range(0, 8).Select(index => new JObject { ["n"] = index })),
        };

        HostReplyArrayTrimmer.TrimLargestArray(page);

        Assert.True((bool)page["groups_truncated"]!);
        Assert.Equal(4, (int)page["returned_group_count"]!);
        Assert.Equal(14, (int)page["next_group_offset"]!);
        Assert.True((bool)page["has_more_groups"]!);
    }

    // Pre-PR review: a single oversized paged row must not make the trimmer loop forever on its own bookkeeping.
    [Fact]
    public void ASingleOversizedRow_EventuallyStopsTrimming()
    {
        var page = ResultsPage(offset: 0, count: 1, total: 1);
        page["warnings"] = new JArray("a", "b", "c");

        var passes = 0;
        while (HostReplyArrayTrimmer.TrimLargestArray(page))
            Assert.True(++passes < 20, "trimming terminates");

        Assert.Single((JArray)page["results"]!);
    }

    // Pre-PR review: only a paged array directly on the payload moves the payload's cursor.
    [Fact]
    public void ANestedArray_DoesNotMoveTheOuterCursor()
    {
        var page = ResultsPage(offset: 10, count: 2, total: 20);
        ((JObject)page["results"]![0]!)["results"] = new JArray(Enumerable.Range(0, 8));

        HostReplyArrayTrimmer.TrimLargestArray(page);

        Assert.Equal(12, (int)page["next_result_offset"]!);
        Assert.Equal(2, (int)page["returned_result_count"]!);
        Assert.Equal(2, ((JArray)page["results"]!).Count);
    }

    [Fact]
    public void TheHostDelegatesToTheLinkedTrimmer()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        var host = File.ReadAllText(Path.Combine(root!.FullName, "NavisHelper", "Agent", "Host", "AgentHostService.Response.cs"));
        var props = File.ReadAllText(Path.Combine(root.FullName, "NavisHelper.McpServer.Tests", "LinkedPluginSources.props"));

        Assert.Contains("HostReplyArrayTrimmer.TrimLargestArray(", host, StringComparison.Ordinal);
        Assert.DoesNotContain("private static bool TrimLargestArray(", host, StringComparison.Ordinal);
        Assert.Contains(@"Agent\Host\HostReplyArrayTrimmer.cs", props, StringComparison.Ordinal);
    }
}
