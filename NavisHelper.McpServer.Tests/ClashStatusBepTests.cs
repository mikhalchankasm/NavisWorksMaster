using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashStatusBepTests
{
    private static ClashBepRule Rule(string id = "BEP-4", string name = "Finish") => new()
        { Id = id, Reason = "BEP section 4: accepted finish intersection", Item1Name = name, Item2Name = "Wall", Status = "Approved" };
    private static ClashSetStatusRequest Request() => new()
    {
        Scope = "group", TestHandle = "clash-test:1", GroupHandles = ["clash-group:1:1"], Status = "Approved",
        Bep = new() { ToleranceMm = 10, Rules = [Rule()], AuthorizedRuleIds = ["BEP-4"] }
    };
    private static ClashBepEvidence Row(string name = "Finish", string handle = "clash-result:1:1", string group = "clash-group:1:1") => new()
        { ResultHandle = handle, GroupHandle = group, Item1Name = name, Item2Name = "Wall", CurrentStatus = "New", Fingerprint = "native-result-1" };
    private static ClashSetStatusResponse Preview(ClashSetStatusRequest request, params ClashBepEvidence[] rows) =>
        ClashBepPlanner.Preview(request, 10, "fixture-test", rows.Length == 0 ? [Row()] : rows);

    [Fact]
    public void FinishAndWaterproofingHaveTraceableEvidenceWithoutImplicitAuthorization()
    {
        var request = Request();
        request.Bep.Rules.Add(Rule("BEP-5", "Waterproofing"));
        request.Bep.AuthorizedRuleIds.Clear();
        Assert.Empty(new ClashBepReview().AuthorizedRuleIds);
        Assert.NotEqual(true, request.Apply);
        var result = Preview(request, Row(), Row("Waterproofing", "clash-result:1:2", "clash-group:1:2"));
        Assert.False(result.Applied);
        Assert.Equal(0, result.AffectedResultCount);
        Assert.Equal(2, result.BepCounts["matched"]);
        Assert.Equal(new[] { "BEP-4", "BEP-5" }, result.BepEvidence.SelectMany(r => r.RuleIds));
        Assert.All(result.BepEvidence, r => Assert.Contains("BEP section", r.Reason));
        request.Apply = true;
        request.Bep.PreviewToken = result.BepPreviewToken;
        Assert.Throws<ArgumentException>(() => Preview(request));
    }

    [Theory]
    [InlineData("Meters", 0.01)]
    [InlineData("Millimeters", 10)]
    [InlineData("Feet", 0.03280839895013123)]
    public void TenMillimetersAreComparedAfterSdkUnitConversion(string units, double tolerance)
    {
        Assert.Equal(1, ClashBepPlanner.Preview(Request(),
            ClashToleranceUnitConverter.ToMillimeters(tolerance, units), "fixture-test", [Row()]).AffectedResultCount);
    }

    [Theory]
    [InlineData(null)] [InlineData(-1d)] [InlineData(double.NaN)] [InlineData(double.PositiveInfinity)] [InlineData(0.01)]
    public void MissingInvalidOrWrongToleranceIsRejected(double? tolerance)
    {
        var request = Request();
        request.Bep.ToleranceMm = tolerance;
        Assert.Throws<ArgumentException>(() => Preview(request));
    }

    [Theory]
    [InlineData("Finish layer")] [InlineData("finish")] [InlineData("Waterproofing")] [InlineData(null)]
    public void PartialLabelsAndUnknownPairsNeverApprove(string? name)
    {
        var result = Preview(Request(), Row(name!));
        Assert.Equal("unmatched", Assert.Single(result.BepEvidence).Resolution);
        Assert.Equal(0, result.AffectedResultCount);
    }

    [Theory]
    [InlineData("missing")] [InlineData("overlap")] [InlineData("status")]
    [InlineData("mixed")] [InlineData("unmatched_member")]
    public void MissingConflictingAndMixedGroupsRemainUnresolved(string scenario)
    {
        var request = Request();
        var rows = new List<ClashBepEvidence> { Row() };
        if (scenario == "missing") { request.Bep.Rules.Clear(); request.Bep.AuthorizedRuleIds.Clear(); }
        if (scenario == "overlap") request.Bep.Rules.Add(Rule("BEP-6"));
        if (scenario == "status") request.Bep.Rules[0].Status = "Reviewed";
        if (scenario == "mixed") request.Bep.Rules.Add(Rule("BEP-5", "Waterproofing"));
        if (scenario is "mixed" or "unmatched_member") rows.Add(Row("Waterproofing", "clash-result:1:2"));
        var result = Preview(request, rows.ToArray());
        Assert.Equal(0, result.AffectedResultCount);
        Assert.All(result.BepEvidence, r => Assert.NotEqual("matched", r.Resolution));
        if (scenario == "overlap") Assert.Equal(2, Assert.Single(result.BepEvidence).RuleIds.Count);
    }

    [Theory]
    [InlineData("reason")] [InlineData("id")] [InlineData("duplicate")] [InlineData("unknown_authorization")]
    [InlineData("status")] [InlineData("side")] [InlineData("scope")] [InlineData("exclusion")] [InlineData("test")]
    public void InvalidRulesAndIncompleteScopesAreRejected(string field)
    {
        var request = Request();
        if (field == "reason") request.Bep.Rules[0].Reason = " ";
        if (field == "id") request.Bep.Rules[0].Id = "";
        if (field == "duplicate") request.Bep.Rules.Add(Rule());
        if (field == "unknown_authorization") request.Bep.AuthorizedRuleIds.Add("unknown");
        if (field == "status") request.Bep.Rules[0].Status = "999";
        if (field == "side") request.Bep.Rules[0].Item1Name = "";
        if (field == "scope") request.Scope = "results";
        if (field == "exclusion") request.ExcludeResultNames.Add("protected");
        if (field == "test") request.TestHandles.Add("clash-test:2");
        Assert.Throws<ArgumentException>(() => Preview(request));
    }

    [Fact]
    public void UnchangedPreviewAuthorizesOnlyChosenRulesWithTraceableComments()
    {
        var request = Request();
        request.Bep.Rules.Add(Rule("BEP-5", "Waterproofing"));
        var rows = new[] { Row(), Row("Waterproofing", "clash-result:1:2", "clash-group:1:2") };
        request.Bep.PreviewToken = Preview(request, rows).BepPreviewToken;
        request.Apply = true;
        var result = Preview(request, rows);
        Assert.Equal(1, result.AffectedResultCount);
        Assert.Equal("[BEP BEP-4] BEP section 4: accepted finish intersection", ClashBepPlanner.Comment(result.BepEvidence[0]));
        Assert.False(ClashBepPlanner.IsAuthorized(request.Bep, result.BepEvidence[1]));
        Assert.Equal("New", rows[0].CurrentStatus);
    }

    [Theory]
    [InlineData("fingerprint")] [InlineData("current_status")] [InlineData("pair")] [InlineData("membership")]
    [InlineData("reason")] [InlineData("id")] [InlineData("criterion")] [InlineData("rule_status")]
    [InlineData("status")] [InlineData("assignee")] [InlineData("comment")] [InlineData("authorization")]
    [InlineData("context")] [InlineData("tolerance")] [InlineData("groups")] [InlineData("token")]
    public void ApplyRejectsEveryStaleInput(string changed)
    {
        var request = Request();
        var row = Row();
        request.Bep.PreviewToken = Preview(request, row).BepPreviewToken;
        request.Apply = true;
        if (changed == "fingerprint") row.Fingerprint = "different-native-result";
        if (changed == "current_status") row.CurrentStatus = "Active";
        if (changed == "pair") row.Item2Name = "Slab";
        if (changed == "membership") row.GroupHandle = "clash-group:1:2";
        if (changed == "reason") request.Bep.Rules[0].Reason += " revised";
        if (changed == "id") { request.Bep.Rules[0].Id = "BEP-7"; request.Bep.AuthorizedRuleIds = ["BEP-7"]; }
        if (changed == "criterion") request.Bep.Rules[0].Item1Name = "Waterproofing";
        if (changed == "rule_status") request.Bep.Rules[0].Status = "Reviewed";
        if (changed == "status") request.Status = "Reviewed";
        if (changed == "assignee") request.AssignedTo = "reviewer";
        if (changed == "comment") request.Comment = "new comment";
        if (changed == "authorization") request.Bep.AuthorizedRuleIds.Clear();
        if (changed == "tolerance") request.Bep.ToleranceMm = 11;
        if (changed == "groups") request.GroupHandles.Add("clash-group:1:2");
        if (changed == "token") request.Bep.PreviewToken = null;
        Assert.Throws<ArgumentException>(() => ClashBepPlanner.Preview(request, changed == "tolerance" ? 11 : 10,
            changed == "context" ? "other-test" : "fixture-test", [row]));
    }

    [Fact]
    public void OverlappingGroupsAreRejectedAndEvidenceOrderingIsStable()
    {
        var request = Request();
        Assert.Throws<ArgumentException>(() => Preview(request, Row(), Row(group: "clash-group:1:2")));
        request.Bep.Rules.Add(Rule("BEP-5", "Waterproofing"));
        request.Bep.AuthorizedRuleIds.Add("BEP-5");
        var first = Preview(request, Row(handle: "clash-result:1:2"), Row());
        request.Bep.Rules.Reverse();
        request.Bep.AuthorizedRuleIds.Reverse();
        var second = Preview(request, Row(), Row(handle: "clash-result:1:2"));
        Assert.Equal(first.BepPreviewToken, second.BepPreviewToken);
        Assert.Equal(first.BepEvidence.Select(r => r.ResultHandle), second.BepEvidence.Select(r => r.ResultHandle));
    }
}
