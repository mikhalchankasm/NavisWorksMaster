using System.Reflection;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashRuleGroupingTests
{
    [Fact]
    public void NormalizeElementNameStripsInsulationSuffixAndTrims()
    {
        Assert.Equal("PIPE-100", ClashRuleGroupingEngine.NormalizeElementName("PIPE-100 ИЗОЛ", null));
        Assert.Equal("PIPE-100", ClashRuleGroupingEngine.NormalizeElementName("PIPE-100_ИЗОЛ", null));
        Assert.Equal("PIPE-100", ClashRuleGroupingEngine.NormalizeElementName("PIPE-100 изол", null));
        Assert.Equal("VALVE-01", ClashRuleGroupingEngine.NormalizeElementName("VALVE-01-INSUL", new[] { "INSUL" }));
    }

    [Fact]
    public void TieredProximitySharedElementSamePairCompactElementAndInsulationRulesWorkTogether()
    {
        // Row 0 & Row 1: 250 mm apart (< 300 mm), completely different items -> MUST merge (Tier 1).
        // Row 2: 350 mm from Row 0 (300..400 mm), shares PIPE-100 (via "PIPE-100 ИЗОЛ") -> MUST merge (Tier 2).
        // Row 3: 350 mm from Row 0 (300..400 mm), NO shared element -> MUST NOT merge with Row 0!
        // Row 4: 5000 mm from Row 0, SAME PAIR (PIPE-100, BEAM-1) via ИЗОЛ -> MUST merge (Tier 3).
        // Row 5 & Row 6: 9000 mm apart, share compact element VALVE-7 (with PIPE excluded from compact) -> MUST merge (Tier 4).
        // Row 7: 9000 mm from Row 0, shares PIPE-100 (NOT compact!) with different partner -> MUST NOT merge!
        var rows = new List<ClashRuleInputRow>
        {
            new() { Index = 0, ResultName = "C0", Item1Name = "PIPE-100", Item2Name = "BEAM-1", XMm = 0, YMm = 0, ZMm = 0, DistanceMm = -20 },
            new() { Index = 1, ResultName = "C1", Item1Name = "DUCT-A", Item2Name = "WALL-B", XMm = 250, YMm = 0, ZMm = 0, DistanceMm = -15 },
            new() { Index = 2, ResultName = "C2", Item1Name = "PIPE-100 ИЗОЛ", Item2Name = "COL-9", XMm = 0, YMm = 350, ZMm = 0, DistanceMm = -10 },
            new() { Index = 3, ResultName = "C3", Item1Name = "TRAY-1", Item2Name = "SLAB-1", XMm = 0, YMm = -350, ZMm = 0, DistanceMm = -5 },
            new() { Index = 4, ResultName = "C4", Item1Name = "BEAM-1", Item2Name = "PIPE-100 ИЗОЛ", XMm = 5000, YMm = 0, ZMm = 0, DistanceMm = -80 },
            new() { Index = 5, ResultName = "C5", Item1Name = "VALVE-7", Item2Name = "WALL-X", XMm = 20000, YMm = 0, ZMm = 0, DistanceMm = -50 },
            new() { Index = 6, ResultName = "C6", Item1Name = "VALVE-7 ИЗОЛ", Item2Name = "BEAM-Y", XMm = 29000, YMm = 0, ZMm = 0, DistanceMm = -30 },
            new() { Index = 7, ResultName = "C7", Item1Name = "PIPE-100", Item2Name = "WALL-Z", XMm = 40000, YMm = 0, ZMm = 0, DistanceMm = -120 },
        };

        var request = new ClashGroupByRulesRequest
        {
            AlwaysMergeDistanceMm = 300,
            SharedElementMergeDistanceMm = 400,
            MergeSamePairAnyDistance = true,
            MergeSameCompactElementAnyDistance = true,
            CompactElementPatterns = new List<string> { "VALVE", "ОПОР" },
            ExcludeCompactElementPatterns = new List<string> { "PIPE", "ТРУБ" },
            SortBy = "depth_desc",
            GroupNameTemplate = "{index:0000}_{testName}",
        };

        var plan = ClashRuleGroupingEngine.PlanForTest("TK_vs_KM", rows, request);

        Assert.Equal(4, plan.Groups.Count);

        // Sorted by depth_desc:
        // #1: Row 7 (depth 120mm) -> 0001_TK_vs_KM
        Assert.Equal("0001_TK_vs_KM", plan.Groups[0].GroupName);
        Assert.Equal(new[] { 7 }, plan.Groups[0].RowIndices);
        Assert.Equal(120, plan.Groups[0].MaxDepthMm);

        // #2: Rows {0, 1, 2, 4} (max depth 80mm from Row 4) -> 0002_TK_vs_KM
        Assert.Equal("0002_TK_vs_KM", plan.Groups[1].GroupName);
        Assert.Equal(new[] { 0, 1, 2, 4 }, plan.Groups[1].RowIndices.OrderBy(x => x).ToArray());
        Assert.Equal(80, plan.Groups[1].MaxDepthMm);

        // #3: Rows {5, 6} (max depth 50mm, compact VALVE-7) -> 0003_TK_vs_KM
        Assert.Equal("0003_TK_vs_KM", plan.Groups[2].GroupName);
        Assert.Equal(new[] { 5, 6 }, plan.Groups[2].RowIndices.OrderBy(x => x).ToArray());
        Assert.Equal(50, plan.Groups[2].MaxDepthMm);

        // #4: Row 3 (depth 5mm, not merged because 350mm without shared item) -> 0004_TK_vs_KM
        Assert.Equal("0004_TK_vs_KM", plan.Groups[3].GroupName);
        Assert.Equal(new[] { 3 }, plan.Groups[3].RowIndices);
    }

    [Fact]
    public void StatusRulesMatchNameMasksAndApplyApprovedComment()
    {
        var rows = new List<ClashRuleInputRow>
        {
            new() { Index = 0, ResultName = "Clash1", Item1Name = "PIPE-1", Item2Path = "Model / ЗОНА_ДЕМОНТАЖА / BEAM-1", XMm = 0, YMm = 0, ZMm = 0, DistanceMm = -10 },
            new() { Index = 1, ResultName = "Clash2", Item1Name = "PIPE-2", Item2Path = "Model / ACTIVE / BEAM-2", XMm = 5000, YMm = 0, ZMm = 0, DistanceMm = -25 },
        };

        var request = new ClashGroupByRulesRequest
        {
            StatusRules = new List<ClashRuleStatusAction>
            {
                new()
                {
                    NamePattern = "*ДЕМОНТАЖ*",
                    Status = "Approved",
                    Comment = "Зона демонтажа",
                    ExcludeFromGrouping = false,
                },
            },
        };

        var plan = ClashRuleGroupingEngine.PlanForTest("DemoTest", rows, request);
        Assert.Single(plan.StatusAssignments);
        Assert.Equal(0, plan.StatusAssignments[0].RowIndex);
        Assert.Equal("Approved", plan.StatusAssignments[0].Status);
        Assert.Equal("Зона демонтажа", plan.StatusAssignments[0].Comment);
        Assert.Equal(2, plan.Groups.Count);
        Assert.Equal(1, plan.Groups.Single(g => g.RowIndices.Contains(0)).StatusRuleHitCount);
    }

    [Fact]
    public void ValidationRejectsBadParametersAndToolDefaultsToDryRun()
    {
        Assert.NotNull(ClashRuleGroupingEngine.ValidateRequest(new ClashGroupByRulesRequest { AlwaysMergeDistanceMm = -1 }));
        Assert.NotNull(ClashRuleGroupingEngine.ValidateRequest(new ClashGroupByRulesRequest { SortBy = "bogus" }));
        Assert.NotNull(ClashRuleGroupingEngine.ValidateRequest(new ClashGroupByRulesRequest
        {
            StatusRules = new List<ClashRuleStatusAction> { new() { NamePattern = "X", Status = "InvalidStatus" } },
        }));
        Assert.Null(ClashRuleGroupingEngine.ValidateRequest(new ClashGroupByRulesRequest()));

        var method = typeof(NavisworksClashRuleGroupingTools).GetMethod("ClashGroupByRules", BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(method);
        Assert.Equal(false, method!.GetParameters().Single(p => p.Name == "apply").DefaultValue);
        Assert.True(HostCommandEffects.RequiresApproval(HostCommandNames.ClashGroupByRules));
    }

    [Fact]
    public void InsulationDuplicateAction_ApprovesOnlyPairedSuffixedCopiesAndPreservesSoloInsulation()
    {
        var rows = new List<ClashRuleInputRow>
        {
            new() { Index = 0, TestName = "T1", ResultName = "C1", Item1Name = "PIPE-100", Item2Name = "BEAM-1", XMm = 0, YMm = 0, ZMm = 0, DistanceMm = -50 },
            new() { Index = 1, TestName = "T1", ResultName = "C2", Item1Name = "PIPE-100 ИЗОЛ", Item2Name = "BEAM-1", XMm = 10, YMm = 0, ZMm = 0, DistanceMm = -20 },
            new() { Index = 2, TestName = "T1", ResultName = "C3", Item1Name = "PIPE-200 ИЗОЛ", Item2Name = "BEAM-2", XMm = 5000, YMm = 0, ZMm = 0, DistanceMm = -15 },
            new() { Index = 3, TestName = "T1", ResultName = "C4", Item1Name = "TEMP_SCAFFOLD", Item2Name = "BEAM-3", XMm = 9000, YMm = 0, ZMm = 0, DistanceMm = -10 },
        };

        var request = new ClashGroupByRulesRequest
        {
            InsulationDuplicateAction = "approve_duplicates",
            DuplicateStatus = "Approved",
            DuplicateComment = "Дубль изоляции",
            ExcludeNameContains = new List<string> { "SCAFFOLD" },
        };

        Assert.Null(ClashRuleGroupingEngine.ValidateRequest(request));
        var plan = ClashRuleGroupingEngine.PlanForTest("T1", rows, request);

        Assert.Equal(1, plan.DeduplicatedCount);
        Assert.Equal(1, plan.ExcludedByNameCount);
        Assert.Single(plan.StatusAssignments);
        Assert.Equal(1, plan.StatusAssignments[0].RowIndex);
        Assert.Equal("Approved", plan.StatusAssignments[0].Status);
        Assert.Equal("Дубль изоляции", plan.StatusAssignments[0].Comment);

        // Row 0 (bare pipe) and Row 2 (solo insulation clash with no bare-pipe twin) are grouped;
        // Row 1 (duplicate insulation) and Row 3 (excluded by name) are excluded.
        var groupedIndices = plan.Groups.SelectMany(g => g.RowIndices).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { 0, 2 }, groupedIndices);
    }

    [Fact]
    public void InsulationDuplicateAction_RejectsInvalidActionOrStatus()
    {
        Assert.NotNull(ClashRuleGroupingEngine.ValidateRequest(new ClashGroupByRulesRequest { InsulationDuplicateAction = "invalid" }));
        Assert.NotNull(ClashRuleGroupingEngine.ValidateRequest(new ClashGroupByRulesRequest { DuplicateStatus = "NotAStatus" }));
    }

    private static List<ClashRuleInputRow> FarApart(int count) => Enumerable.Range(0, count)
        .Select(i => new ClashRuleInputRow
        {
            Index = i, ResultName = "C" + i, Item1Name = "A" + i, Item2Name = "B" + i, XMm = i * 50000, YMm = 0, ZMm = 0, DistanceMm = i - 100,
        }).ToList();

    // #1183: a second run must not reuse the names of the first run's groups.
    [Fact]
    public void NumberingContinuesPastGroupsThePlanDoesNotOwn()
    {
        var plan = ClashRuleGroupingEngine.PlanForTest("T", FarApart(3), new ClashGroupByRulesRequest(),
            planned => new[] { "0001_T", "0002_t", "Ручная группа" });

        Assert.Equal(new[] { "0003_T", "0004_T", "0005_T" }, plan.Groups.Select(g => g.GroupName));
        Assert.Equal(new[] { 3, 4, 5 }, plan.Groups.Select(g => g.SequenceIndex));
    }

    [Fact]
    public void ThePlanReportsExactlyTheRowsItGroups()
    {
        int[] seen = null!;
        var rows = FarApart(2);
        rows.Add(new ClashRuleInputRow { Index = 2, Item1Name = "A0", Item2Name = "B0", XMm = 10, YMm = 0, ZMm = 0, DistanceMm = -1 });
        ClashRuleGroupingEngine.PlanForTest("T", rows, new ClashGroupByRulesRequest { MinGroupSize = 2 }, planned =>
        {
            seen = planned.OrderBy(i => i).ToArray();
            return Array.Empty<string>();
        });

        Assert.Equal(new[] { 0, 2 }, seen);
    }

    [Fact]
    public void ATemplateWithoutIndexStillGivesUniqueNames()
    {
        var plan = ClashRuleGroupingEngine.PlanForTest("T", FarApart(3), new ClashGroupByRulesRequest { GroupNameTemplate = "Группа {testName}" },
            planned => new[] { "Группа T (2)" });

        Assert.Equal(new[] { "Группа T", "Группа T (3)", "Группа T (4)" }, plan.Groups.Select(g => g.GroupName));
    }

    // The host looks a group up by FindMatchingGroupName, which ignores a leading "12 - " and the letter case.
    [Fact]
    public void AnAllocatedNameNeverResolvesToAnotherGroup()
    {
        var existing = new[] { "7 - Zone 1", "ZONE 2", "Zone 3 [NH:A]" };
        var allocator = new ClashGroupNameAllocator(existing);
        var known = existing.ToList();
        var index = 1;
        for (var i = 0; i < 5; i++, index++)
        {
            var name = allocator.Allocate(value => "Zone " + value, ref index);
            Assert.Null(ClashGroupNameHelper.FindMatchingGroupName(known, name));
            known.Add(name);
        }
        Assert.Equal(new[] { "Zone 3", "Zone 4", "Zone 5", "Zone 6", "Zone 7" }, known.Skip(3));
    }

    [Fact]
    public void ProximityGroupingSharesTheAllocatorAndRunsInOneTransaction()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        var source = File.ReadAllText(Path.Combine(
            root!.FullName, "NavisHelper", "Agent", "Services", "DocumentCommandService.Clash.Workflow.cs"));
        var start = source.IndexOf("ClashGroupByProximity(Document document", StringComparison.Ordinal);
        var body = source.Substring(start, source.IndexOf("ClashIgnoreRules(Document document", start, StringComparison.Ordinal) - start);

        var steps = new[] { "GroupNamesOutsidePlan(", "names.Allocate(", "BeginTransaction(", "UngroupGroup(", "RebuildGroup(", "transaction.Commit()" }
            .Select(step => body.IndexOf(step, StringComparison.Ordinal)).ToArray();
        Assert.DoesNotContain(-1, steps);
        Assert.Equal(steps.OrderBy(position => position), steps);
    }

    [Theory]
    // Planned exactly like the existing group: that group is dissolved, so its name is free.
    [InlineData("", "Zone 1", "Zone 1", "Zone 1")]
    [InlineData("", "7 - Zone 1", "7 - Zone 1", "7 - Zone 1")]
    // Only resolves to it: the group survives, so the plan must not take it over.
    [InlineData("", "7 - Zone 1", "Zone 1", "Zone 1 (2)")]
    [InlineData("", "Zone  1", "Zone 1", "Zone 1 (2)")]
    [InlineData("Zone ", "Zone 1", "Zone 1", "Zone 1")]
    [InlineData("Zone ", "7 - Zone 1", "Zone 1", "Zone 1 (2)")]
    public void DissolvingFirstFreesOnlyTheNamesOfDissolvedGroups(string prefix, string existing, string planned, string expected)
    {
        var index = 1;
        var allocator = ClashGroupNameAllocator.ForUngroupFirst(new[] { existing }, prefix);
        Assert.Equal(expected, allocator.Allocate(_ => planned, ref index));
        Assert.NotEqual(expected, allocator.Allocate(_ => planned, ref index));
    }

    [Fact]
    public void TheLastNumberDoesNotWrap()
    {
        var allocator = new ClashGroupNameAllocator(null);
        var index = int.MaxValue;
        Assert.Equal("Z2147483647", allocator.Allocate(value => "Z" + value, ref index));
        index = ClashGroupNameAllocator.Next(index);
        Assert.Equal("Z2147483647 (2)", allocator.Allocate(value => "Z" + value, ref index));
        Assert.Equal(int.MaxValue, index);
    }

    [Fact]
    public void ATemplateThatRepeatsItselfGetsAnOrdinal()
    {
        var allocator = new ClashGroupNameAllocator(new[] { "Zone 0", "Zone 1" });
        var index = 0;
        Assert.Equal("Zone 0 (2)", allocator.Allocate(value => "Zone " + value % 2, ref index));
    }

    // The group lookup ignores a leading "7 - ", so no number can free such a name.
    [Fact]
    public void ALeadingNumberThatCannotFreeTheNameGetsAnOrdinal()
    {
        var allocator = new ClashGroupNameAllocator(new[] { "Zone 1" });
        var index = 1;
        Assert.Equal("1 - Zone 1 (2)", allocator.Allocate(value => value + " - Zone 1", ref index));
        Assert.Equal(1, index);
        index++;
        Assert.Equal("2 - Zone 1 (2)", allocator.Allocate(value => value + " - Zone 1", ref index));
    }
}
