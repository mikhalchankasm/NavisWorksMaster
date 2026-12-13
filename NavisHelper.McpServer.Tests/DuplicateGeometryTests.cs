using System.Reflection;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #362, from real modelling work: duplicated pipelines (copies with suffixes _04, _05, ...)
// were found more cheaply than with a clash test, by comparing bounding boxes on a 1 cm
// grid. find_duplicate_geometry keys every geometry item by its rounded box and primitive
// count and reports the groups; RVM from E3D also pairs most fittings with a same-name
// neighbour of identical geometry, which the groups flag.
public sealed class DuplicateGeometryTests
{
    private static DuplicateGeometryCandidate Item(int index, string root, string parent, string name, double x, int primitives = 12) =>
        new DuplicateGeometryCandidate
        {
            Index = index, RootKey = root, ParentKey = parent, DisplayName = name,
            MinX = x, MinY = 0, MinZ = 0, MaxX = x + 1, MaxY = 0.2, MaxZ = 0.2, PrimitiveCount = primitives,
        };

    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    public void MillimetreToleranceCrossesCellsWithoutChaining(double mmPerUnit)
    {
        var items = new[]
        {
            Item(0, "A", "p", "start", -0.125 / mmPerUnit),
            Item(1, "B", "q", "near", 0.150 / mmPerUnit),
            Item(2, "B", "q", "far", 0.475 / mmPerUnit),
            Item(3, "B", "q", "different count", 0.150 / mmPerUnit, 13),
            Item(4, "B", "q", "different max", 0.150 / mmPerUnit),
        };
        items[4].MaxZ += 0.6 / mmPerUnit;
        var groups = DuplicateGeometryRules.Group(items, 0.01, "across_roots", 25, false, out _, 0, out var total, 0.5 / mmPerUnit);
        Assert.Equal(1, total);
        Assert.Equal(new[] { 0, 1 }, Assert.Single(groups).ItemIndexes);
        var within = DuplicateGeometryRules.Group(items, 0.01, "within_root", 25, false, out _, 0, out _, 0.5 / mmPerUnit);
        Assert.Equal(new[] { 1, 2 }, Assert.Single(within).ItemIndexes);
    }

    [Fact]
    public void FirstRepresentativeWinsAndToleranceIsInclusive()
    {
        var items = new[] { Item(0, "A", "p", "a", 0.75), Item(1, "A", "p", "b", -0.25), Item(2, "A", "p", "c", 0.25) };
        var result = DuplicateGeometryRules.Group(items, 0.01, "all", 25, false, out _, 0, out _, 0.5);
        Assert.Equal(new[] { 0, 2 }, Assert.Single(result).ItemIndexes);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    public void GeoreferencedCoordinatesIncludeExactToleranceButRejectLargerShifts(double mmPerUnit)
    {
        foreach (var toleranceMm in new[] { 0.001, 1.0 })
        {
            var items = new[] { 0.0, toleranceMm, toleranceMm + 0.001 }.Select((mm, index) => Item(index, "A", "p", "a", (1e9 + mm) / mmPerUnit));
            var result = DuplicateGeometryRules.Group(items, 0.01, "all", 25, false, out _, 0, out _, toleranceMm / mmPerUnit);
            Assert.Equal(new[] { 0, 1 }, Assert.Single(result).ItemIndexes);
        }
    }

    [Fact]
    public void ScanOrderIsIndependentOfIndexesAndOverflowCannotMatch()
    {
        var items = new[] { Item(2, "A", "p", "a", 0), Item(1, "A", "p", "b", 2), Item(0, "A", "p", "c", 1) };
        var groups = DuplicateGeometryRules.Group(items, 0.01, "all", 25, false, out _, 0, out _, 1);
        Assert.Equal(new[] { 0, 2 }, Assert.Single(groups).ItemIndexes);
        var distant = new[] { Item(1, "A", "p", "a", -1e308), Item(2, "A", "p", "b", 1e308) };
        Assert.Empty(DuplicateGeometryRules.Group(distant, 0.01, "all", 25, false, out _, 0, out _, double.MaxValue));
    }

    [Fact]
    public void InvalidMaxCannotMatchAFiniteBox()
    {
        var items = new[] { Item(0, "A", "p", "a", 1), Item(1, "A", "p", "b", 1) };
        items[1].MaxX = double.PositiveInfinity;
        Assert.Throws<ArgumentException>(() => DuplicateGeometryRules.Group(items, 0.01, "all", 25, false, out _, 0, out _, 0.1));
    }

    [Fact]
    public void DecimalBoundaryInMetresIncludesOnlyTheExpectedPair()
    {
        var items = new[] { 0.7, 0.8, 0.8000001 }.Select((x, index) => Item(index, "A", "p", "a", x));
        var result = DuplicateGeometryRules.Group(items, 0.01, "all", 25, false, out _, 0, out _, 0.1);
        Assert.Equal(new[] { 0, 1 }, Assert.Single(result).ItemIndexes);
    }

    [Fact]
    public void LiteralNameExclusionsRunBeforeGrouping()
    {
        var patterns = DuplicateGeometryRules.NormalizePatterns(new List<string> { " ИЗОЛ ", "insul", "[x]", "изол" });
        Assert.Equal(3, patterns.Count);
        Assert.Null(DuplicateGeometryRules.NormalizePatterns(new List<string>()));
        Assert.Null(DuplicateGeometryRules.ValidateOptions(0.5, patterns));
        Assert.True(DuplicateGeometryRules.Excluded("Pipe Insulation", patterns));
        Assert.True(DuplicateGeometryRules.Excluded("pipe [x]", patterns));
        Assert.False(DuplicateGeometryRules.Excluded("x", patterns));
        var items = new[] { Item(0, "A", "p", "Pipe", 1), Item(1, "A", "p", "труба изоляция", 1) };
        var kept = items.Where(x => !DuplicateGeometryRules.Excluded(x.DisplayName, patterns));
        Assert.Empty(DuplicateGeometryRules.Group(kept, 0.01, "all", 25));
        Assert.NotNull(DuplicateGeometryRules.ValidateOptions(0, null));
        Assert.NotNull(DuplicateGeometryRules.ValidateOptions(double.NaN, null));
        Assert.NotNull(DuplicateGeometryRules.ValidateOptions(double.PositiveInfinity, null));
        Assert.NotNull(DuplicateGeometryRules.ValidateOptions(null, new List<string> { " " }));
    }

    [Fact]
    public void BoxesWithinTheGridShareAKey()
    {
        var a = Item(0, "A", "p", "TUBI 1", 10.000);
        var b = Item(1, "A", "p", "TUBI 1", 10.004);
        var c = Item(2, "A", "p", "TUBI 1", 10.020);
        Assert.Equal(DuplicateGeometryRules.Key(a, 0.01), DuplicateGeometryRules.Key(b, 0.01));
        Assert.NotEqual(DuplicateGeometryRules.Key(a, 0.01), DuplicateGeometryRules.Key(c, 0.01));
        Assert.NotEqual(DuplicateGeometryRules.Key(a, 0.01), DuplicateGeometryRules.Key(Item(3, "A", "p", "TUBI 1", 10.0, primitives: 13), 0.01));
    }

    [Fact]
    public void ModesSplitGroupsByRoot()
    {
        var items = new[]
        {
            Item(0, "PIPE_04", "b1", "TUBI 1", 5), Item(1, "PIPE_05", "b9", "TUBI 1", 5),
            Item(2, "PIPE_04", "b2", "ELBO 1", 8), Item(3, "PIPE_04", "b2", "ELBO 1", 8),
            Item(4, "PIPE_04", "b3", "TEE 1", 20),
        };

        var all = DuplicateGeometryRules.Group(items, 0.01, DuplicateGeometryModes.All, 50);
        Assert.Equal(2, all.Count);

        var across = DuplicateGeometryRules.Group(items, 0.01, DuplicateGeometryModes.AcrossRoots, 50);
        Assert.Single(across);
        Assert.Equal(new[] { 0, 1 }, across[0].ItemIndexes);
        Assert.Equal(2, across[0].RootCount);

        var within = DuplicateGeometryRules.Group(items, 0.01, DuplicateGeometryModes.WithinRoot, 50);
        Assert.Single(within);
        Assert.Equal(new[] { 2, 3 }, within[0].ItemIndexes);
        Assert.True(within[0].SameParentAndName);
        Assert.False(all.Single(group => group.ItemIndexes.Contains(0)).SameParentAndName);
    }

    [Fact]
    public void LargestGroupsComeFirstAndTheCountIsCapped()
    {
        var items = new List<DuplicateGeometryCandidate>();
        for (var i = 0; i < 3; i++) items.Add(Item(i, "R", "p", "A", 1));
        for (var i = 3; i < 5; i++) items.Add(Item(i, "R", "p", "B", 2));
        for (var i = 5; i < 7; i++) items.Add(Item(i, "R", "p", "C", 3));

        var groups = DuplicateGeometryRules.Group(items, 0.01, DuplicateGeometryModes.All, 2);
        Assert.Equal(2, groups.Count);
        Assert.Equal(3, groups[0].ItemIndexes.Count);
    }

    [Theory]
    [InlineData("", "all")]
    [InlineData("ACROSS_ROOTS", "across_roots")]
    [InlineData(" within_root ", "within_root")]
    public void ModesNormalise(string value, string expected)
    {
        Assert.True(DuplicateGeometryModes.TryNormalize(value, out var mode));
        Assert.Equal(expected, mode);
        Assert.False(DuplicateGeometryModes.TryNormalize("roots", out _));
    }

    [Theory]
    [InlineData(null, 0.01)]
    [InlineData(0.0, 0.0001)]
    [InlineData(0.05, 0.05)]
    [InlineData(5.0, 1.0)]
    public void GridIsBounded(double? value, double expected)
    {
        Assert.Equal(expected, DuplicateGeometryRules.ClampGrid(value), 10);
    }

    [Fact]
    public void PagesReassembleAllGroupsAfterExclusionsWithTiesAcrossRoots()
    {
        var items = Enumerable.Range(0, 236).SelectMany(i => new[]
        {
            Item(2 * i, "root" + i, "p", "A", 1),
            Item(2 * i + 1, "root" + i, "p", i == 0 ? "A" : "B", 1),
        }).ToArray();
        var seen = new List<int>();
        foreach (var offset in new[] { 0, 100, 200, 235, int.MaxValue })
        {
            var page = DuplicateGeometryRules.Group(items.Reverse(), 0.01, "within_root", 100, true, out var excluded, offset, out var total);
            Assert.Equal(1, excluded);
            Assert.Equal(235, total);
            Assert.Equal(offset < 200 ? 100 : offset == 200 ? 35 : 0, page.Count);
            seen.AddRange(page.SelectMany(group => group.ItemIndexes));
        }
        Assert.Equal(Enumerable.Range(2, 470), seen);
    }

    [Theory]
    [InlineData(null, 5, 50)]
    [InlineData(-1, 1, 1)]
    [InlineData(2000, 1, 1000)]
    [InlineData(1000, 5, 400)]
    [InlineData(1000, 20, 100)]
    public void PageSizeBoundsPreviewRows(int? requested, int preview, int expected)
        => Assert.Equal(expected, DuplicateGeometryRules.PageSize(requested, preview));

    [Fact]
    public void TheToolIsReadOnlyAndNamed()
    {
        var method = McpReadOnlyMode.RegisteredToolMethods().Single(candidate => candidate.Name == "FindDuplicateGeometry");
        var tool = McpServerTool.Create(method, _ => throw new InvalidOperationException("not invoked"));
        Assert.Equal("find_duplicate_geometry", tool.ProtocolTool.Name);
        Assert.Equal(ToolEffects.None, method.GetCustomAttribute<ToolCapabilitiesAttribute>()!.Effects);
        var schema = JsonNode.Parse(tool.ProtocolTool.InputSchema.GetRawText())!;
        Assert.Equal(0.01, schema["properties"]!["gridSize"]!["default"]!.GetValue<double>(), 10);
        Assert.Equal("all", schema["properties"]!["mode"]!["default"]!.GetValue<string>());
        Assert.Equal(0, schema["properties"]!["offset"]!["default"]!.GetValue<int>());
        Assert.NotNull(schema["properties"]!["toleranceMm"]);
        Assert.NotNull(schema["properties"]!["excludeNamePatterns"]);
        Assert.Equal("find_duplicate_geometry", HostCommandNames.FindDuplicateGeometry);
    }

    [Fact]
    public void ThePluginKeysOnBoxAndPrimitiveCount()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "DuplicateGeometryService.cs"));
        Assert.Contains("DuplicateGeometryRules.Group(", service, StringComparison.Ordinal);
        Assert.Contains("PrimitiveCount", service, StringComparison.Ordinal);
        Assert.Contains("BoundingBox", service, StringComparison.Ordinal);
    }
}
