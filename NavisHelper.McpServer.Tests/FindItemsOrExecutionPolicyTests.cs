using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class FindItemsOrExecutionPolicyTests
{
    private const string Whole = FindItemsScopes.WholeModel;

    [Fact]
    public void LargeUniformItemNameEqualsOrUsesSinglePassWholeModelTraversal()
    {
        Assert.False(FindItemsOrExecutionPolicy.ShouldUseSinglePassWholeModelTraversal(
            Whole, FindItemsCombineOperators.Any, 15, 1, hasUniformDefaultItemNameEquals: true));
        Assert.True(FindItemsOrExecutionPolicy.ShouldUseSinglePassWholeModelTraversal(
            Whole, FindItemsCombineOperators.Any, 16, 1, hasUniformDefaultItemNameEquals: true));
        Assert.True(FindItemsOrExecutionPolicy.ShouldUseSinglePassWholeModelTraversal(
            "", FindItemsCombineOperators.Any, 900, 1, hasUniformDefaultItemNameEquals: true));
        Assert.True(FindItemsOrExecutionPolicy.ShouldUseSinglePassWholeModelTraversal(
            Whole, FindItemsCombineOperators.All, 20, 20, hasUniformDefaultItemNameEquals: true));
    }

    [Fact]
    public void NonUniformOrNonWholeModelOrAndDoesNotTriggerSinglePassOverride()
    {
        Assert.False(FindItemsOrExecutionPolicy.ShouldUseSinglePassWholeModelTraversal(
            Whole, FindItemsCombineOperators.Any, 50, 1, hasUniformDefaultItemNameEquals: false));
        Assert.False(FindItemsOrExecutionPolicy.ShouldUseSinglePassWholeModelTraversal(
            FindItemsScopes.UnderNamedNode, FindItemsCombineOperators.Any, 50, 1, hasUniformDefaultItemNameEquals: true));
        Assert.False(FindItemsOrExecutionPolicy.ShouldUseSinglePassWholeModelTraversal(
            Whole, FindItemsCombineOperators.All, 50, 1, hasUniformDefaultItemNameEquals: true));
    }

    [Fact]
    public void WholeModelNonEqualsOrOverCapIsRefusedWhileUniformEqualsIsAllowed()
    {
        Assert.Null(FindItemsOrExecutionPolicy.DescribeWholeModelOrLimitError(
            Whole, FindItemsCombineOperators.Any, 50, 1, hasUniformDefaultItemNameEquals: false));
        var error = FindItemsOrExecutionPolicy.DescribeWholeModelOrLimitError(
            Whole, FindItemsCombineOperators.Any, 51, 1, hasUniformDefaultItemNameEquals: false);
        Assert.NotNull(error);
        Assert.Contains("at most 50 OR conditions", error, StringComparison.Ordinal);

        Assert.Null(FindItemsOrExecutionPolicy.DescribeWholeModelOrLimitError(
            Whole, FindItemsCombineOperators.Any, 900, 1, hasUniformDefaultItemNameEquals: true));
        Assert.Null(FindItemsOrExecutionPolicy.DescribeWholeModelOrLimitError(
            FindItemsScopes.UnderHandle, FindItemsCombineOperators.Any, 900, 1, hasUniformDefaultItemNameEquals: false));
    }

    [Fact]
    public void WholeModelOrEmitsWarningAtOrAboveThreshold()
    {
        Assert.Null(FindItemsOrExecutionPolicy.BuildWholeModelOrWarning(
            Whole, FindItemsCombineOperators.Any, 24, 1, usesSinglePassTraversal: true));
        var singlePassWarning = FindItemsOrExecutionPolicy.BuildWholeModelOrWarning(
            Whole, FindItemsCombineOperators.Any, 25, 1, usesSinglePassTraversal: true);
        Assert.NotNull(singlePassWarning);
        Assert.Contains("single-pass", singlePassWarning, StringComparison.Ordinal);

        var nativeWarning = FindItemsOrExecutionPolicy.BuildWholeModelOrWarning(
            Whole, FindItemsCombineOperators.Any, 30, 1, usesSinglePassTraversal: false);
        Assert.NotNull(nativeWarning);
        Assert.Contains("scope=whole_model", nativeWarning, StringComparison.Ordinal);

        Assert.Null(FindItemsOrExecutionPolicy.BuildWholeModelOrWarning(
            FindItemsScopes.UnderNamedNode, FindItemsCombineOperators.Any, 200, 1, usesSinglePassTraversal: false));
    }

    [Fact]
    public void DeadlineBudgetStopsBeforeMarginExpires()
    {
        Assert.True(FindItemsOrExecutionPolicy.HasBudgetForNextCondition(null));
        Assert.True(FindItemsOrExecutionPolicy.HasBudgetForNextCondition(2001));
        Assert.False(FindItemsOrExecutionPolicy.HasBudgetForNextCondition(2000));
        Assert.False(FindItemsOrExecutionPolicy.HasBudgetForNextCondition(0));
    }

    [Fact]
    public void PluginSearchServiceWiresPolicyAndDeadlineGuards()
    {
        var servicesDir = Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services");
        var commands = File.ReadAllText(Path.Combine(servicesDir, "SearchService.Commands.cs"));
        var execution = File.ReadAllText(Path.Combine(servicesDir, "SearchService.Execution.cs"));
        var scoped = File.ReadAllText(Path.Combine(servicesDir, "SearchService.Scoped.cs"));

        Assert.Contains("FindItemsOrExecutionPolicy.DescribeWholeModelOrLimitError(", commands, StringComparison.Ordinal);
        Assert.Contains("FindItemsOrExecutionPolicy.ShouldUseSinglePassWholeModelTraversal(", commands, StringComparison.Ordinal);
        Assert.Contains("FindItemsOrExecutionPolicy.BuildWholeModelOrWarning(", commands, StringComparison.Ordinal);
        Assert.Contains("EnsureConditionDeadlineBudget(", execution, StringComparison.Ordinal);
        Assert.Contains("HostRequestDeadline.Current", execution, StringComparison.Ordinal);
        Assert.Contains("HostRequestDeadline.Current", scoped, StringComparison.Ordinal);
    }
}
