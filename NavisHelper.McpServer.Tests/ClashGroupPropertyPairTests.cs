using System.Text.Json;
using ModelContextProtocol;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashGroupPropertyPairTests
{
    private static ClashGroupCustomRequest Request() => new()
    {
        TestHandle = "clash-test:1",
        PropertyPair = new() { CategoryA = "AR", PropertyA = "Model group", CategoryB = "KR", PropertyB = "Description" }
    };
    private static ClashPropertyPairRow Row(int index, string a, string b) => new()
    {
        ResultGuid = new Guid(index, 0, 0, new byte[8]).ToString("D"), ResultHandle = "clash-result:1:" + index, A = a, B = b
    };

    [Fact]
    public void ExistingPairDestinationCanKeepItsNumberAndCase()
    {
        const string existing = "42 - MODEL + Layer";
        Assert.Equal(existing, ClashGroupNameHelper.FindMatchingGroupName(new[] { existing }, "Model + Layer"));
        Assert.Null(ClashGroupNameHelper.FindMatchingGroupName(new[] { existing }, "Model + Other"));
    }

    [Fact]
    public void ClashGroupPropertyPairAccountsFor7804ResultsWithoutMutatingInput()
    {
        var rows = Enumerable.Range(1, 7804).Select(i =>
        {
            var a = i % 19 == 0 ? "ambiguous" : i % 7 == 0 ? "missing" : "value:Model " + i % 13;
            var b = i % 11 == 0 ? "empty" : "value:Description " + i % 17;
            return i % 5 == 0 ? Row(i, b, a) : Row(i, a, b);
        }).ToList();
        var request = Request();
        var plan = ClashPropertyPairPlanner.Build("test-guid", request, rows);
        var handles = plan.Groups.SelectMany(g => g.ResultHandles).ToList();
        Assert.Equal(7804, plan.Counts["source"]);
        Assert.Equal(200, plan.Samples.Count);
        Assert.All(plan.Samples, sample => Assert.Same(rows.Single(r => r.ResultGuid == sample.ResultGuid), sample));
        Assert.Equal(7804, handles.Count + plan.Counts["excludedAmbiguous"]);
        Assert.Equal(handles.Count, handles.Distinct().Count());
        Assert.Equal(rows.Where(r => r.A != "ambiguous" && r.B != "ambiguous").Select(r => r.ResultHandle).Order(), handles.Order());
        Assert.Equal(rows.Count(r => r.A == "missing"), plan.Counts["A:missing"]);
        Assert.Equal(rows.Count(r => r.B == "empty"), plan.Counts["B:empty"]);
        Assert.All(plan.Groups, g => { Assert.Null(g.Status); Assert.Null(g.Comment); Assert.Null(g.AssignedTo); });
        Assert.NotEqual(true, request.Apply);
        Assert.Empty(request.Groups);
        Assert.Equal(plan.PlanSha256, ClashPropertyPairPlanner.Build("test-guid", request, rows.AsEnumerable().Reverse().ToList()).PlanSha256);
    }

    [Fact]
    public void ClashGroupPropertyPairKeepsSidesStatesAndNormalizedLabelCollisionsSeparate()
    {
        var pairs = new[] { ("value:x", "value:y"), ("value:y", "value:x"), ("missing", "value:y"),
            ("empty", "value:y"), ("value:missing", "value:y"), ("value:X", "value:y"),
            ("value: x ", "value:y"), ("value:x / y", "value:z"), ("value:x", "value:y / z"),
            ("value:" + new string('x', 150) + "1", "empty"), ("value:" + new string('x', 150) + "2", "empty") };
        var plan = ClashPropertyPairPlanner.Build("test-guid", Request(), pairs.Select((p, i) => Row(i + 1, p.Item1, p.Item2)).ToList());
        Assert.Equal(pairs.Length, plan.Groups.Count);
        Assert.Equal(pairs.Length, plan.Groups.Select(g => ClashGroupNameHelper.BuildMatchKey(g.GroupName)).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(plan.Groups, g => Assert.Single(g.ResultHandles));
        Assert.Equal("missing", ClashPropertyPairPlanner.Resolve(Array.Empty<string>()));
        Assert.Equal("empty", ClashPropertyPairPlanner.Resolve(new string[] { null! }));
        Assert.Equal("value:missing", ClashPropertyPairPlanner.Resolve(new[] { "missing" }));
        Assert.Equal("ambiguous", ClashPropertyPairPlanner.Resolve(new[] { "same", "same" }));
        Assert.Equal("ambiguous", ClashPropertyPairPlanner.Resolve(Array.Empty<string>(), true));
    }

    [Fact]
    public void ClashGroupPropertyPairHashBindsLiveIdentitySelectorsValuesAndOverwrite()
    {
        var request = Request();
        var rows = new List<ClashPropertyPairRow> { Row(1, "value:a", "empty") };
        string Hash() => ClashPropertyPairPlanner.Build("test-guid", request, rows).PlanSha256;
        var original = Hash();
        Assert.NotEqual(original, ClashPropertyPairPlanner.Build("different-test", request, rows).PlanSha256);
        Assert.NotEqual(original, ClashPropertyPairPlanner.Build("test-guid", request, rows, new[] { "changed existing group membership" }).PlanSha256);
        foreach (var change in new Action[] { () => rows[0].ResultGuid = "different-result", () => rows[0].ResultHandle += "0",
            () => rows[0].A += "x", () => rows[0].B = "missing", () => request.PropertyPair.CategoryA += "x",
            () => request.PropertyPair.PropertyB += "x", () => request.OverwriteExisting = true })
        {
            var before = Hash(); change(); Assert.NotEqual(before, Hash());
        }
        rows[0].ResultGuid = null!;
        Assert.Throws<ArgumentException>(() => Hash());
        Assert.Throws<ArgumentException>(() => ClashPropertyPairPlanner.Build(null!, Request(), new List<ClashPropertyPairRow>()));
        Assert.Throws<ArgumentException>(() => ClashPropertyPairPlanner.Build("test-guid", Request(), new[] { Row(1, "empty", "empty"), Row(1, "empty", "empty") }));
    }

    [Fact]
    public void ClashGroupPropertyPairApplyRequiresCurrentApprovedHashAndDryRunDoesNot()
    {
        var request = Request();
        var rows = new[] { Row(1, "value:a", "empty") };
        var preview = ClashPropertyPairPlanner.Build("test-guid", request, rows);
        request.Apply = true;
        Assert.Throws<ArgumentException>(() => ClashPropertyPairPlanner.Build("test-guid", request, rows));
        request.ExpectedPlanSha256 = preview.PlanSha256;
        Assert.Equal(preview.PlanSha256, ClashPropertyPairPlanner.Build("test-guid", request, rows).PlanSha256);
        rows[0].B = "missing";
        Assert.Throws<ArgumentException>(() => ClashPropertyPairPlanner.Build("test-guid", request, rows));
        request.Apply = false;
        Assert.NotEqual(preview.PlanSha256, ClashPropertyPairPlanner.Build("test-guid", request, rows).PlanSha256);
        Assert.Empty(request.Groups);
    }

    [Fact]
    public void ClashGroupPropertyPairKnownSideSurvivesAnAbsentPartnerAndLiteralStates()
    {
        var rows = new[] { Row(1, "missing", "value:one"), Row(2, "missing", "value:two"),
            Row(3, "empty", "value:one"), Row(4, "value:missing", "value:one"), Row(5, "value:one", "ambiguous") };
        var plan = ClashPropertyPairPlanner.Build("test-guid", Request(), rows);
        Assert.Equal(4, plan.Groups.Count);
        Assert.Equal(1, plan.Counts["excludedAmbiguous"]);
        Assert.DoesNotContain(rows[4].ResultHandle, plan.Groups.SelectMany(g => g.ResultHandles));
        Assert.All(plan.Groups, g => Assert.Single(g.ResultHandles));
        Assert.Equal("empty", ClashPropertyPairPlanner.Resolve(new[] { "" }));
        Assert.Equal("value: ", ClashPropertyPairPlanner.Resolve(new[] { " " }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClashGroupPropertyPairSelectorsAndApprovedHashRoundTripBothTransports(bool mcp)
    {
        var options = mcp ? McpJsonUtilities.DefaultOptions : HostBridgeClient.RequestJsonOptions;
        var request = Request();
        request.ExpectedPlanSha256 = "approved-plan";
        var decoded = JsonSerializer.Deserialize<ClashGroupCustomRequest>(JsonSerializer.Serialize(request, options), options)!;
        Assert.Equal("AR", decoded.PropertyPair.CategoryA);
        Assert.Equal("Model group", decoded.PropertyPair.PropertyA);
        Assert.Equal("KR", decoded.PropertyPair.CategoryB);
        Assert.Equal("Description", decoded.PropertyPair.PropertyB);
        Assert.Equal(request.ExpectedPlanSha256, decoded.ExpectedPlanSha256);
        Assert.NotEqual(true, decoded.Apply);
        Assert.Empty(decoded.Groups);
    }

    [Fact]
    public void ClashGroupPropertyPairRejectsMixedModesAndIncompleteSelectors()
    {
        foreach (var change in new Action<ClashGroupCustomRequest>[] { r => r.Groups.Add(new()), r => r.GroupName = "group",
            r => r.ResultHandles.Add("clash-result:1:1"), r => r.ResultNames.Add("result"), r => r.PropertyPair.CategoryB = "" })
        {
            var request = Request(); change(request);
            Assert.Throws<ArgumentException>(() => ClashPropertyPairPlanner.Build("test-guid", request, new List<ClashPropertyPairRow>()));
        }
        var excluded = ClashPropertyPairPlanner.Build("test-guid", Request(), new[] { Row(1, "ambiguous", "empty") });
        Assert.Empty(excluded.Groups);
        Assert.Equal(1, excluded.Counts["excludedAmbiguous"]);
    }
}
