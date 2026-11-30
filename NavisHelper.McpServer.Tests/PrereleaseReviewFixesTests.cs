using System.Xml.Linq;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class PrereleaseReviewFixesTests
{
    [Fact]
    public void InsulationDedup_DistinguishesSameNameElementsUnderDifferentPaths()
    {
        var rows = new List<ClashRuleInputRow>
        {
            new() { Index = 0, TestName = "T1", ResultName = "C1", Item1Name = "PIPE-100", Item2Name = "BEAM-1", Item1Path = "AreaA / PIPE-100", Item2Path = "AreaA / BEAM-1", XMm = 0, YMm = 0, ZMm = 0, DistanceMm = -30 },
            new() { Index = 1, TestName = "T1", ResultName = "C2", Item1Name = "PIPE-100 ИЗОЛ", Item2Name = "BEAM-1", Item1Path = "AreaA / PIPE-100 ИЗОЛ", Item2Path = "AreaA / BEAM-1", XMm = 5, YMm = 0, ZMm = 0, DistanceMm = -10 },
            new() { Index = 2, TestName = "T1", ResultName = "C3", Item1Name = "PIPE-100 ИЗОЛ", Item2Name = "BEAM-1", Item1Path = "AreaB / PIPE-100 ИЗОЛ", Item2Path = "AreaB / BEAM-1", XMm = 50000, YMm = 0, ZMm = 0, DistanceMm = -25 },
        };

        var plan = ClashRuleGroupingEngine.PlanForTest("T1", rows, new ClashGroupByRulesRequest
        {
            InsulationDuplicateAction = "approve_duplicates",
            MergeSamePairAnyDistance = false,
        });

        Assert.Equal(1, plan.DeduplicatedCount);
        Assert.Single(plan.StatusAssignments);
        Assert.Equal(1, plan.StatusAssignments[0].RowIndex);
        var grouped = plan.Groups.SelectMany(g => g.RowIndices).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { 0, 2 }, grouped);
    }

    [Fact]
    public void PenetrationDepth_TreatsPositiveClearancesAsZeroAndRanksNegativePenetrationsHigher()
    {
        var rows = new List<ClashRuleInputRow>
        {
            new() { Index = 0, TestName = "T1", ResultName = "Clearance", Item1Name = "A1", Item2Name = "B1", XMm = 0, YMm = 0, ZMm = 0, DistanceMm = 100.0 },
            new() { Index = 1, TestName = "T1", ResultName = "Penetration", Item1Name = "A2", Item2Name = "B2", XMm = 5000, YMm = 0, ZMm = 0, DistanceMm = -20.0 },
        };

        var plan = ClashRuleGroupingEngine.PlanForTest("T1", rows, new ClashGroupByRulesRequest
        {
            SortBy = "depth_desc",
        });

        Assert.Equal(2, plan.Groups.Count);
        Assert.Equal(20.0, plan.Groups[0].MaxDepthMm);
        Assert.Equal(0.0, plan.Groups[1].MaxDepthMm);
    }

    [Fact]
    public void ValidateRequest_RejectsMalformedRegexInStatusAndExcludeRules()
    {
        Assert.NotNull(ClashRuleGroupingEngine.ValidateRequest(new ClashGroupByRulesRequest
        {
            StatusRules = new List<ClashRuleStatusAction> { new() { NamePattern = "regex:[unterminated", Status = "Approved" } },
        }));
        Assert.NotNull(ClashRuleGroupingEngine.ValidateRequest(new ClashGroupByRulesRequest
        {
            ExcludeNameContains = new List<string> { "regex:(unclosed" },
        }));
    }

    [Fact]
    public void SavedViewpointRedlineXmlParser_IgnoresTextRedlineWithEmptyPos2f()
    {
        var xml = XDocument.Parse(
            "<view><redlines><rltext><pos><pos2f/></pos><text>MissingCoords</text></rltext></redlines></view>");
        var parsed = SavedViewpointRedlineXmlParser.Parse(xml.Root);

        Assert.Empty(parsed.Redlines);
        Assert.NotEmpty(parsed.Warnings);
    }
}
