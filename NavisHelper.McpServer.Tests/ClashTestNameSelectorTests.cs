using System;
using System.IO;
using System.Linq;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #1192: "Steel" used to write into the first test that merely contained it.
public sealed class ClashTestNameSelectorTests
{
    private static readonly string[] Tests = { "Pipes vs Steel 2", "Pipes vs Steel", "HVAC vs Walls", "Twin", "twin" };

    [Theory]
    [InlineData("Pipes vs Steel", 1)]
    [InlineData(" pipes VS steel ", 1)]
    [InlineData("HVAC", 2)]
    public void AnExactNameOrTheOnlyPartialOneIsPicked(string requested, int expected)
    {
        Assert.Equal(expected, ClashTestNameSelector.Resolve(Tests, requested, out var error));
        Assert.Null(error);
    }

    [Theory]
    [InlineData("Steel", "'Pipes vs Steel 2', 'Pipes vs Steel'")]
    [InlineData("Twin", "testHandle")]
    [InlineData("Ducts", "not found")]
    [InlineData(" ", "empty")]
    public void AnythingElseIsRefusedWithAReason(string requested, string reason)
    {
        Assert.Equal(-1, ClashTestNameSelector.Resolve(Tests, requested, out var error));
        Assert.Contains(reason, error, StringComparison.Ordinal);
    }

    [Fact]
    public void ALongCandidateListIsCut()
    {
        ClashTestNameSelector.Resolve(Enumerable.Range(1, 50).Select(i => "Test " + i).ToArray(), "Test", out var error);
        Assert.Contains("50 clash tests", error, StringComparison.Ordinal);
        Assert.DoesNotContain("'Test 11'", error, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBatchGroupingUsesTheSelector()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        var source = File.ReadAllText(Path.Combine(root!.FullName, "NavisHelper", "Agent", "Services", "DocumentCommandService.Clash.Workflow.cs"));
        Assert.Contains("ClashTestNameSelector.Resolve(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("IndexOf(targetName", source, StringComparison.Ordinal);
    }
}
