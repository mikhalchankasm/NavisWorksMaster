using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashOneVsRestWildcardTests
{
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task MatchesMask_BacktrackingMask_AnswersQuicklyAndExcludes()
    {
        // A regex translation of this mask backtracks exponentially on long names.
        var mask = string.Concat(Enumerable.Repeat("*a", 12)) + "*b*";
        var noMatch = new string('a', 3000);
        var match = new string('a', 12) + "b" + new string('a', 3000);

        var cancellationToken = TestContext.Current.CancellationToken;
        var task = Task.Run(
            () => (ClashOneVsRestPlanner.MatchesMask(noMatch, mask), ClashOneVsRestPlanner.MatchesMask(match, mask)),
            cancellationToken);
        var completed = await Task.WhenAny(task, Task.Delay(HangGuard, cancellationToken));
        Assert.True(ReferenceEquals(task, completed), "the wildcard mask must not backtrack exponentially");
        var results = await task;

        Assert.False(results.Item1);
        Assert.True(results.Item2);
        // An exclude mask always gets a definite answer, so an adversarial name cannot slip through.
        Assert.False(ClashOneVsRestPlanner.IsIncluded(match, null, new List<string> { mask }));
        Assert.True(ClashOneVsRestPlanner.MatchesMask("/12470-00-1400/PI", "*-00-*"));
        // Like the former "^...$" regex, a single final newline may follow the match.
        Assert.True(ClashOneVsRestPlanner.MatchesMask("/12470-00-1400/PI\n", "/12470*"));
        Assert.False(ClashOneVsRestPlanner.MatchesMask("/12470-00-1400/PI\n\n", "/12470*"));
    }

    [Theory]
    [InlineData("ABC", "a?c", true)]
    [InlineData("abc", "*", true)]
    [InlineData("", "*", true)]
    [InlineData("", "?", false)]
    [InlineData("abcd", "a*d", true)]
    [InlineData("abcd", "a*c", false)]
    [InlineData("a.b", "a.b", true)]
    [InlineData("axb", "a.b", false)]
    [InlineData("a[1]+", "a[1]+", true)]
    [InlineData("*Xabc", "*abc", true)]
    [InlineData("*X", "**", true)]
    [InlineData("Kelvin", "kelvin", true)]
    [InlineData("ς", "σ", false)]
    [InlineData("A\nB", "A?B", false)]
    [InlineData("A\nB", "A*B", false)]
    [InlineData("AB\n", "AB*", false)]
    public void WildcardMatch_TreatsOnlyStarAndQuestionAsSpecial(string text, string mask, bool expected)
    {
        Assert.Equal(expected, ClashOneVsRestPlanner.WildcardMatch(text, mask));
    }
}
