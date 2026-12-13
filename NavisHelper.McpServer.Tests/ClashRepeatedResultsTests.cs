using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #509 (Port clash run, 2026-11-17): RVM read from E3D holds most components as two sibling nodes
// with the same parent, name and box, so Clash Detective reports every clash with them twice (52 rows,
// 32 unique). clash_list_results gains dedupe (same items, point and distance within one test, first
// row kept) and find_duplicate_geometry gains excludeSameParentAndName. The plugin cannot compile in
// L0, so its wiring is pinned by source; the rules are tested directly.
public sealed class ClashRepeatedResultsTests
{
    private static ClashResultSummary Row(string test, string name, string a, string b, double x, double? distance = -0.166) => new()
    {
        TestName = test,
        Name = name,
        Item1Names = new List<string> { a },
        Item2Names = new List<string> { b },
        ClashPoint = new Point3Info { X = x, Y = 58.279, Z = 39.581 },
        DistanceMm = distance,
    };

    private sealed class Node
    {
        public string Path { get; set; } = "Root / identical";
    }

    [Fact]
    public void PairFilterUsesNativeIdentitiesAndKeepsTheFirstPointPerTest()
    {
        var a = new Node();
        var twin = new Node();
        var b = new Node();
        var filter = new ClashPairFilter<Node>(new List<string> { " ИЗОЛ ", "service" });
        Assert.True(filter.Excludes("Area / изоляция"));
        Assert.True(filter.Excludes("Root / SERVICE / pipe"));
        Assert.False(filter.Excludes(a.Path));
        Assert.True(filter.KeepPair(1, a, b));
        Assert.False(filter.KeepPair(1, b, a));
        Assert.False(filter.KeepPair(1, a, b));
        Assert.True(filter.KeepPair(1, twin, b));
        Assert.True(filter.KeepPair(2, a, b));
        Assert.True(filter.KeepPair(1, a, null));
        Assert.True(filter.KeepPair(1, a, null));
        Assert.Equal(3, filter.UniquePairCount);
        Assert.Equal(2, filter.UnresolvedPairCount);
        Assert.Throws<ArgumentException>(() => new ClashPairFilter<Node>(new List<string> { "  " }));
        Assert.Throws<ArgumentException>(() => new ClashPairFilter<Node>(Enumerable.Repeat("x", 33).ToList()));
    }

    [Fact]
    public void PagesCoverEverySurvivingPairAfterPathExclusions()
    {
        var a = new Node();
        var nodes = Enumerable.Range(0, 11).Select(i => new Node { Path = i == 4 ? "skip" : "same" }).ToList();
        var filter = new ClashPairFilter<Node>(new List<string> { "skip" });
        var kept = nodes.Concat(nodes).Where(b => !filter.Excludes(a.Path) && !filter.Excludes(b.Path) && filter.KeepPair(1, a, b)).ToList();
        var pages = new List<Node>();
        var offset = 0;
        while (offset < kept.Count)
        {
            var page = ClashResultPagingHelper.CreateLimitPage(offset, 3, kept.Count);
            pages.AddRange(kept.Skip(page.Offset).Take(page.ReturnedCount));
            offset = page.NextOffset;
        }
        Assert.Equal(nodes.Where(x => x.Path != "skip"), pages);
        var listing = Read("NavisHelper", "Agent", "Services", "DocumentCommandService.Clash.Listing.cs");
        Assert.Contains("needItemContext || byPair || filter.HasExclusions", listing);
        int exclude = listing.IndexOf("filter.Excludes(", StringComparison.Ordinal);
        int pair = listing.IndexOf("filter.KeepPair(", StringComparison.Ordinal);
        int sort = listing.IndexOf("SortClashResultSummaries(", StringComparison.Ordinal);
        Assert.True(exclude >= 0 && pair > exclude && sort > pair);
    }

    [Fact]
    public void RepeatedRowsShareAKeyAndTheFirstOneIsKept()
    {
        var rows = new List<ClashResultSummary>
        {
            Row("T1", "Clash2", "A/BOX 2", "B/VALVE 1", 674.680),
            Row("T1", "Clash3", "A/BOX 2", "B/VALVE 1", 674.6800000004),
            Row("T1", "Clash4", "A/BOX 2", "B/VALVE 1", 674.690),
            Row("T2", "Clash2", "A/BOX 2", "B/VALVE 1", 674.680),
            Row("T1", "Clash5", "A/BOX 2", "B/VALVE 1", 674.680, -0.2),
            Row("T1", "Clash6", "B/VALVE 1", "A/BOX 2", 674.680),
        };

        Assert.Equal(ClashResultDuplicateKey.For(rows[0]), ClashResultDuplicateKey.For(rows[1]));
        Assert.NotEqual(ClashResultDuplicateKey.For(rows[0]), ClashResultDuplicateKey.For(rows[2]));

        var deduped = ClashResultDeduper.Dedupe(rows);
        Assert.Equal(1, deduped.FoldedCount);
        Assert.Equal(new[] { "Clash2", "Clash4", "Clash2", "Clash5", "Clash6" }, deduped.Kept.Select(row => row.Name));
        Assert.Equal("T2", deduped.Kept[2].TestName);

        // Review P2: two tests may share a display name; the test index keeps them apart.
        var twin = Row("T1", "Clash2", "A/BOX 2", "B/VALVE 1", 674.680);
        twin.TestIndex = 7;
        Assert.NotEqual(ClashResultDuplicateKey.For(rows[0]), ClashResultDuplicateKey.For(twin));
    }

    [Fact]
    public void SameParentAndNameGroupsCanBeLeftOutBeforeTheGroupLimit()
    {
        var items = new[]
        {
            Item(0, "p1", "VALVE 1", 5), Item(1, "p1", "VALVE 1", 5), Item(2, "p1", "VALVE 1", 5),
            Item(3, "b1", "TUBE 1", 9), Item(4, "b2", "TUBE 1", 9),
        };

        var all = DuplicateGeometryRules.Group(items, 0.01, DuplicateGeometryModes.All, 1, false, out var none);
        Assert.Equal(0, none);
        Assert.True(Assert.Single(all).SameParentAndName);

        var kept = DuplicateGeometryRules.Group(items, 0.01, DuplicateGeometryModes.All, 1, true, out var excluded);
        Assert.Equal(1, excluded);
        Assert.Equal(new[] { 3, 4 }, Assert.Single(kept).ItemIndexes);
    }

    [Fact]
    public void RequestsResponsesAndWiringCarryTheNewOptions()
    {
        Assert.NotNull(typeof(ClashListResultsRequest).GetProperty("Dedupe"));
        Assert.NotNull(typeof(ClashListResultsResponse).GetProperty("DedupedResultCount"));
        Assert.NotNull(typeof(FindDuplicateGeometryRequest).GetProperty("ExcludeSameParentAndName"));
        Assert.NotNull(typeof(FindDuplicateGeometryResponse).GetProperty("ExcludedGroupCount"));

        var listing = Read("NavisHelper", "Agent", "Services", "DocumentCommandService.Clash.Listing.cs");
        int dedupe = listing.IndexOf("ClashResultDeduper.Dedupe(", StringComparison.Ordinal);
        int sort = listing.IndexOf("SortClashResultSummaries(", StringComparison.Ordinal);
        Assert.True(dedupe > 0 && sort > dedupe, "rows are folded before they are sorted and paged");
        Assert.Contains("\"dedupe requires includeItemNames=true.\"", listing, StringComparison.Ordinal);

        var duplicates = Read("NavisHelper", "Agent", "Services", "DuplicateGeometryService.cs");
        Assert.Contains("request.ExcludeSameParentAndName == true", duplicates, StringComparison.Ordinal);

        Assert.Contains("Dedupe = dedupe,", Read("NavisHelper.McpServer", "Tools", "NavisworksClashListingTools.cs"), StringComparison.Ordinal);
        Assert.Contains("ExcludeSameParentAndName = excludeSameParentAndName,", Read("NavisHelper.McpServer", "Tools", "NavisworksDuplicateGeometryTools.cs"), StringComparison.Ordinal);
    }

    private static DuplicateGeometryCandidate Item(int index, string parent, string name, double x) => new()
    {
        Index = index, RootKey = "R", ParentKey = parent, DisplayName = name,
        MinX = x, MinY = 0, MinZ = 0, MaxX = x + 1, MaxY = 0.2, MaxZ = 0.2, PrimitiveCount = 12,
    };

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Root() }.Concat(parts).ToArray()));

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "NavisHelper.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
