using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class CompareItemsBehaviorTests
{
    private static CompareItemsRequest Request() => new() { LeftHandle = "a", RightHandle = "b", MatchBy = "name", Select = "none" };
    private static string[][] Groups() => [["m0"], ["m1", "m2"], ["d0", "d1", "d2"], ["d3"], [], ["u0", "u1"]];
    private static CompareItemsResponse Inspect(CompareItemsRequest r, string[][] groups, Action? onRow = null, string stamp = "document", bool swap = false)
    {
        var response = new CompareItemsResponse
        {
            Left = new() { Identifier = "0:/", Name = "same" }, Right = new() { Identifier = "1:/", Name = "same" },
            Matched = [groups[0].Length, groups[1].Length], Different = [groups[2].Length, groups[3].Length],
            Unmatched = [groups[4].Length, groups[5].Length],
        };
        if (swap) (response.Left, response.Right) = (response.Right, response.Left);
        CompareItemsCommand.Inspect(r, response, [stamp], (g, i) => groups[g][i], (g, i) =>
        {
            onRow?.Invoke();
            return new() { Identifier = groups[g][i], Handle = "handle_" + groups[g][i] };
        });
        return response;
    }

    [Fact]
    public void ConflictingModesAndInvalidOptionsCannotResolveInputsOrEnumerateCountOnlyResults()
    {
        var r = Request(); r.UseSelection = true;
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Inputs<string>(r, ["a", "b"], 2, _ => throw new Exception(), _ => throw new Exception()));
        r.UseSelection = false; r.RightHandle = "A";
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(r));
        r.RightHandle = "b"; r.MatchBy = "unknown";
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(r));
        r.MatchBy = "name"; r.Side = "both";
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(r));
        r.Side = "left"; r.ResultKind = "matched";
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(r));
        r.ResultKind = "none";
        var counts = Inspect(r, Groups(), () => throw new Exception());
        Assert.Null(counts.Rows); Assert.Null(counts.Fingerprint);
        Assert.Equal(new[] { 3, 1 }, counts.Different);
        r.Offset = -1; Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(r));
    }

    [Fact]
    public void DuplicateRootNamesResolveByIndexInRequestedOrderAndLegacyHandlesRemainValid()
    {
        var roots = new[] { new CompareItemRow { Name = "same" }, new CompareItemRow { Name = "same" } };
        var r = Request();
        Assert.Equal(new[] { "a", "b" }, CompareItemsCommand.Inputs<string>(r, null!, 2, _ => throw new Exception(), h => h));
        r.LeftHandle = r.RightHandle = ""; r.LeftRootIndex = 1; r.RightRootIndex = 0;
        var pair = CompareItemsCommand.Inputs<CompareItemRow>(r, null!, 2, i => roots[i], _ => throw new Exception());
        Assert.Same(roots[1], pair[0]); Assert.Same(roots[0], pair[1]);
    }

    [Theory]
    [InlineData(-1, 1)] [InlineData(0, 0)] [InlineData(0, 2)] [InlineData(null, 1)] [InlineData(0, null)]
    public void InvalidRootsFailBeforeResolution(int? left, int? right)
    {
        var r = Request(); r.LeftHandle = r.RightHandle = ""; r.LeftRootIndex = left; r.RightRootIndex = right;
        int calls = 0;
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Inputs<string>(r, null!, 2,
            _ => { calls++; return "root"; }, _ => { calls++; return "handle"; }));
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(3)]
    public void SelectionMustContainExactlyTwoItems(int count)
    {
        var r = Request(); r.LeftHandle = r.RightHandle = ""; r.UseSelection = true;
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Inputs(r, Enumerable.Range(0, count).Select(i => i.ToString()).ToArray(),
            0, _ => throw new Exception(), _ => throw new Exception()));
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Inputs<string>(r, ["same", "same"], 0, _ => "", _ => ""));
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Inputs<string>(r, [null!, "b"], 0, _ => "", _ => ""));
        Assert.Equal(new[] { "right", "left" }, CompareItemsCommand.Inputs<string>(r, ["right", "left"], 0, _ => "", _ => ""));
    }

    [Theory]
    [InlineData("name")] [InlineData("unique_id")] [InlineData("geometry")]
    public void MatchingRulesAndAllCriteriaPreserveDefaults(string rule)
    {
        var r = Request(); r.MatchBy = rule;
        Assert.Equal(new[] { "geometry", "properties" }, CompareItemsCommand.Validate(r));
        r.Compare = ["geometry", "properties", "name", "type", "transform", "material"];
        Assert.Equal(r.Compare, CompareItemsCommand.Validate(r));
        r.Compare = []; Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(r));
        r.Compare = ["unknown"]; Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(r));
    }

    [Theory]
    [InlineData("different", "left", 2)] [InlineData("different", "right", 3)]
    [InlineData("unmatched", "left", 4)] [InlineData("unmatched", "right", 5)]
    public void PagesUseActualSideMembershipAndIndependentCounts(string kind, string side, int group)
    {
        var r = Request(); r.ResultKind = kind; r.Side = side; r.PageSize = 2;
        var groups = Groups(); var page = Inspect(r, groups);
        Assert.Equal(groups[group].Take(2), page.Rows.Select(x => x.Identifier));
        Assert.All(page.Rows, x => Assert.Equal("handle_" + x.Identifier, x.Handle));
        Assert.Equal(groups[group].Length, page.Total); Assert.Equal(groups[group].Length > 2, page.Truncated);
        Assert.Equal(page.Truncated ? (int?)2 : null, page.NextOffset);
        Assert.Equal(kind, page.ResultKind); Assert.Equal(side, page.Side); Assert.Null(page.Selected);
    }

    [Fact]
    public void ContinuationsAreBoundedAndRequireFingerprintBeforeCreatingHandles()
    {
        var r = Request(); r.ResultKind = "different"; r.PageSize = 2;
        var first = Inspect(r, Groups()); r.Offset = 2;
        Assert.Throws<ArgumentException>(() => Inspect(r, Groups(), () => throw new Exception()));
        r.Fingerprint = first.Fingerprint;
        r.Side = "right";
        Assert.Throws<InvalidOperationException>(() => Inspect(r, Groups()));
        r.Side = "left"; r.ResultKind = "unmatched";
        Assert.Throws<InvalidOperationException>(() => Inspect(r, Groups()));
        r.ResultKind = "different"; r.Apply = true; r.Select = "different";
        Assert.Throws<ArgumentException>(() => Inspect(r, Groups()));
        r.Apply = false; r.Select = "none";
        Assert.Equal("d2", Assert.Single(Inspect(r, Groups()).Rows).Identifier);
        r.Offset = 3; Assert.Empty(Inspect(r, Groups()).Rows);
        r.Offset = 4; Assert.Throws<ArgumentException>(() => Inspect(r, Groups(), () => throw new Exception()));
        r.Offset = 0;
        foreach (var size in new[] { 0, 201 }) { r.PageSize = size; Assert.Throws<ArgumentException>(() => Inspect(r, Groups())); }
        r.PageSize = 200; Assert.Equal(3, Inspect(r, Groups()).Rows.Length);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)]
    public void StaleInputsCriteriaMembershipOrderOrCountsFailBeforeHandles(int change)
    {
        var r = Request(); r.ResultKind = "different";
        var groups = Groups(); r.Fingerprint = Inspect(r, groups).Fingerprint; r.Offset = 1;
        if (change == 0) Array.Reverse(groups[2]);
        if (change == 1) groups[2][0] = "replacement";
        if (change == 2) groups[5][0] = "other-side";
        if (change == 3) groups[0] = [];
        if (change == 4) r.MatchBy = "geometry";
        if (change == 5) r.Compare = ["name"];
        Assert.Throws<InvalidOperationException>(() => Inspect(r, groups, () => throw new Exception(), change == 6 ? "reopened" : "document", change == 7));
    }
}
