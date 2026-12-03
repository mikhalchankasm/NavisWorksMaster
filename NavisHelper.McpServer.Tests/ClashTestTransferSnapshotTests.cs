using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashTestTransferSnapshotTests
{
    [Fact]
    public void CollectReferencedSetPaths_NormalizesDeduplicatesAndPreservesOrder()
    {
        var tests = new List<ClashTestTransferSnapshotItem>
        {
            new()
            {
                Name = "MEP vs STR",
                SideA = new ClashTestTransferSideSnapshot
                {
                    Kind = ClashTestTransferSnapshotConstants.SideKindSelectionSets,
                    SelectionSetPaths = new List<string> { " Disciplines\\MEP ", "/Disciplines/MEP" },
                },
                SideB = new ClashTestTransferSideSnapshot
                {
                    Kind = ClashTestTransferSnapshotConstants.SideKindSelectionSets,
                    SelectionSetPaths = new List<string> { "Disciplines/STR" },
                },
            },
            new()
            {
                Name = "MEP vs AR",
                SideA = new ClashTestTransferSideSnapshot
                {
                    Kind = ClashTestTransferSnapshotConstants.SideKindSelectionSets,
                    SelectionSetPaths = new List<string> { "disciplines/mep" },
                },
                SideB = new ClashTestTransferSideSnapshot
                {
                    Kind = ClashTestTransferSnapshotConstants.SideKindSelectionSets,
                    SelectionSetPaths = new List<string> { "Disciplines/AR" },
                },
            },
        };

        var paths = ClashTestTransferSnapshotHelper.CollectReferencedSetPaths(tests);
        Assert.Equal(new[] { "Disciplines/MEP", "Disciplines/STR", "Disciplines/AR" }, paths);
    }

    [Fact]
    public void ResolveProjectDataOrder_EnforcesStrictDependencyOrder()
    {
        Assert.Equal(
            new[] { "selection_sets", "clash_tests", "viewpoints" },
            ClashTestTransferSnapshotHelper.ResolveProjectDataOrder(null));

        Assert.Equal(
            new[] { "selection_sets", "clash_tests", "viewpoints" },
            ClashTestTransferSnapshotHelper.ResolveProjectDataOrder(new[] { "viewpoints", "clash", "sets" }));

        Assert.Equal(
            new[] { "selection_sets", "clash_tests" },
            ClashTestTransferSnapshotHelper.ResolveProjectDataOrder(new[] { "clashes", "search_sets" }));

        Assert.Equal(
            new[] { "clash_tests", "viewpoints" },
            ClashTestTransferSnapshotHelper.ResolveProjectDataOrder(new[] { "saved_viewpoints", "clash_tests" }));

        Assert.Null(ClashTestTransferSnapshotHelper.ResolveProjectDataOrder(new[] { "viewpoints", "unknown_category" }));
    }

    [Fact]
    public void ResolveDuplicateTestName_IncrementsNumericSuffix()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "HVAC vs Beams",
            "HVAC vs Beams (2)",
        };

        Assert.Equal("HVAC vs Beams (3)", ClashTestTransferSnapshotHelper.ResolveDuplicateTestName("HVAC vs Beams", existing));
        Assert.Equal("New Test", ClashTestTransferSnapshotHelper.ResolveDuplicateTestName("New Test", existing));
        Assert.Equal("HVAC vs Beams (3)", SelectionSetTransferHelper.ResolveDuplicateSetName("HVAC vs Beams", existing));
        Assert.Equal("New Set", SelectionSetTransferHelper.ResolveDuplicateSetName("New Set", existing));
    }

    [Fact]
    public void ValidatePackage_RejectsBadSchemaVersionAndBrokenEmbeddedSets()
    {
        Assert.NotNull(ClashTestTransferSnapshotHelper.ValidatePackage(null));
        Assert.NotNull(ClashTestTransferSnapshotHelper.ValidatePackage(new ClashTestTransferSnapshotPackage { Schema = "wrong" }));
        Assert.NotNull(ClashTestTransferSnapshotHelper.ValidatePackage(new ClashTestTransferSnapshotPackage { Version = 99 }));
        Assert.NotNull(ClashTestTransferSnapshotHelper.ValidatePackage(new ClashTestTransferSnapshotPackage { Tests = null }));
        Assert.NotNull(ClashTestTransferSnapshotHelper.ValidatePackage(new ClashTestTransferSnapshotPackage
        {
            ReferencedSetsPackage = new SelectionSetTransferPackage { Schema = "wrong_sets_schema" },
        }));
        Assert.NotNull(ClashTestTransferSnapshotHelper.ValidatePackage(new ClashTestTransferSnapshotPackage
        {
            Tests = new List<ClashTestTransferSnapshotItem>
            {
                new()
                {
                    Name = "Bad side kind",
                    SideA = new ClashTestTransferSideSnapshot { Kind = "selection_set" },
                },
            },
        }));

        Assert.Null(ClashTestTransferSnapshotHelper.ValidatePackage(new ClashTestTransferSnapshotPackage
        {
            ReferencedSetsPackage = new SelectionSetTransferPackage(),
        }));
    }

    [Fact]
    public void WriteAndReadClashTestPackage_RoundTripsWithEmbeddedSetsAndRejectsEmptyJson()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "nh_clash_transfer_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var pkgPath = Path.Combine(tempDir, "clashes.json");
            var pkg = new ClashTestTransferSnapshotPackage
            {
                SourceDocument = "D:\\models\\source.nwf",
                SourceUnits = "Meters",
                TestCount = 1,
                ReferencedSetPaths = new List<string> { "MEP/Ducts", "STR/Beams" },
                ReferencedSetsPackage = new SelectionSetTransferPackage
                {
                    SourceDocument = "D:\\models\\source.nwf",
                    SearchSetCount = 2,
                    Nodes = new List<SelectionSetTransferNode>
                    {
                        new() { Type = "search_set", Name = "Ducts", RelativePath = "MEP/Ducts" },
                        new() { Type = "search_set", Name = "Beams", RelativePath = "STR/Beams" },
                    },
                },
                Tests = new List<ClashTestTransferSnapshotItem>
                {
                    new()
                    {
                        Name = "Ducts vs Beams",
                        TestType = "Hard",
                        ToleranceMm = 25.0,
                        MergeComposites = true,
                        Priority = 1,
                        DefaultAssignee = "Coordinator",
                        EnabledIgnoreRuleNames = new List<string> { "Items in same file" },
                        SideA = new ClashTestTransferSideSnapshot
                        {
                            Kind = ClashTestTransferSnapshotConstants.SideKindSelectionSets,
                            SelectionSetPaths = new List<string> { "MEP/Ducts" },
                        },
                        SideB = new ClashTestTransferSideSnapshot
                        {
                            Kind = ClashTestTransferSnapshotConstants.SideKindSelectionSets,
                            SelectionSetPaths = new List<string> { "STR/Beams" },
                        },
                    },
                },
            };

            var written = NavisworksTransferTools.WriteJsonPackage(pkgPath, pkg, overwrite: false);
            Assert.True(written.BytesWritten > 0);
            Assert.Equal(64, written.Sha256.Length);

            var loaded = NavisworksTransferTools.ReadClashTestPackage(pkgPath);
            Assert.Equal(ClashTestTransferSnapshotConstants.Schema, loaded.Schema);
            Assert.Single(loaded.Tests);
            Assert.Equal("Ducts vs Beams", loaded.Tests[0].Name);
            Assert.Equal(25.0, loaded.Tests[0].ToleranceMm);
            Assert.Equal(new[] { "MEP/Ducts", "STR/Beams" }, loaded.ReferencedSetPaths);
            Assert.NotNull(loaded.ReferencedSetsPackage);
            Assert.Equal(2, loaded.ReferencedSetsPackage.Nodes.Count);

            var emptyJsonPath = Path.Combine(tempDir, "empty.json");
            File.WriteAllText(emptyJsonPath, "{}");
            Assert.Throws<InvalidOperationException>(() => NavisworksTransferTools.ReadClashTestPackage(emptyJsonPath));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
