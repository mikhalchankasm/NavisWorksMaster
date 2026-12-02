using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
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

    [Theory]
    [InlineData(null, null, 1)]
    [InlineData(false, null, 1)]
    [InlineData(true, null, 0)]
    [InlineData(true, 0, 0)]
    [InlineData(false, 0, 0)]
    [InlineData(false, 1, 1)]
    public void RootSearchFilterRulesResolveValidDepths(bool? rootsOnly, int? maxDepth, int expected)
    {
        Assert.Null(RootSearchFilterRules.DescribeError(rootsOnly, maxDepth));
        Assert.Equal(expected, RootSearchFilterRules.ResolveMaxDepth(rootsOnly, maxDepth));
    }

    [Theory]
    [InlineData(false, -1)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    public void RootSearchFilterRulesRejectInvalidCombinations(bool? rootsOnly, int? maxDepth)
    {
        Assert.NotNull(RootSearchFilterRules.DescribeError(rootsOnly, maxDepth));
        Assert.Throws<ArgumentException>(() => RootSearchFilterRules.ResolveMaxDepth(rootsOnly, maxDepth));
    }

    [Fact]
    public void RootSearchFilterRulesDistinguishModelFilesFromLayers()
    {
        Assert.True(RootSearchFilterRules.IsModelFileCandidate(0, "240000-ГТМ3.rvm", "C:\\models\\240000-ГТМ3.rvm", hasModel: true));
        Assert.True(RootSearchFilterRules.IsModelFileCandidate(1, "240000-ГТМ3.rvm", "C:\\models\\240000-ГТМ3.rvm", hasModel: true));
        Assert.True(RootSearchFilterRules.IsModelFileCandidate(1, "ГП4.dwg", "C:\\models\\ГП4.dwg", hasModel: false));
        Assert.False(RootSearchFilterRules.IsModelFileCandidate(1, "/240000-ГТМ3", "C:\\models\\240000-ГТМ3.rvm", hasModel: false));
        Assert.False(RootSearchFilterRules.IsModelFileCandidate(1, "Layer_0", "C:\\models\\ГП4.dwg", hasModel: false));
    }

    [Fact]
    public void FindRootItemsByNameToolExposesRootsOnlyAndMaxDepth()
    {
        var method = McpReadOnlyMode.RegisteredToolMethods().Single(m => m.Name == "FindRootItemsByName");
        var tool = McpServerTool.Create(method, _ => throw new InvalidOperationException("not invoked"));
        var schema = JsonNode.Parse(tool.ProtocolTool.InputSchema.GetRawText())!;
        Assert.Equal("boolean", schema["properties"]!["rootsOnly"]!["type"]!.GetValue<string>());
        Assert.False(schema["properties"]!["rootsOnly"]!["default"]!.GetValue<bool>());
        Assert.NotNull(schema["properties"]!["maxDepth"]);
        Assert.Equal("boolean", schema["properties"]!["modelFilesOnly"]!["type"]!.GetValue<string>());
        Assert.False(schema["properties"]!["modelFilesOnly"]!["default"]!.GetValue<bool>());
    }

    [Fact]
    public void ViewpointHighlightRules_ValidatesAndDefaultsRgb()
    {
        Assert.Equal(new[] { 1.0, 0.0, 0.0 }, ViewpointHighlightRules.ResolveRgb(null));
        Assert.Equal(new[] { 0.2, 0.8, 0.4 }, ViewpointHighlightRules.ResolveRgb(new[] { 0.2, 0.8, 0.4 }));
        Assert.Throws<ArgumentException>(() => ViewpointHighlightRules.ResolveRgb(new[] { 1.0, 0.0 }));
        Assert.Throws<ArgumentException>(() => ViewpointHighlightRules.ResolveRgb(new[] { 1.5, 0.0, 0.0 }));
        Assert.Throws<ArgumentException>(() => ViewpointHighlightRules.ResolveRgb(new[] { double.NaN, 0.0, 0.0 }));
    }

    [Theory]
    [InlineData("contains", "of SBFRAMEWORK", true)]
    [InlineData("contains", " of ", true)]
    [InlineData("contains", "FRMWORK", true)]
    [InlineData("contains", "GENSEC", true)]
    [InlineData("contains", "PANEL", true)]
    [InlineData("wildcard", "*SBFRAMEWORK*", true)]
    [InlineData("wildcard", "*", true)]
    [InlineData("contains", "a", true)]
    [InlineData("contains", "240000-ГТМ3", false)]
    [InlineData("equals", "GENSEC", false)]
    public void BroadQueryPolicy_ClassifiesGenericStructuralSubstrings(string comparison, string value, bool expectedBroad)
    {
        Assert.Equal(expectedBroad, FindItemsBroadQueryPolicy.IsBroadStructuralSubstring(comparison, value));
    }

    [Fact]
    public void BroadQueryPolicy_AllowsCountOnlyAllowBroadAndNarrowedAndQueries()
    {
        var broadSearch = new FindItemsSearch
        {
            CombineOperator = FindItemsCombineOperators.All,
            Conditions = new List<FindItemsCondition>
            {
                new FindItemsCondition { Category = "Item", Property = "Name", Operator = "contains", Value = "of SBFRAMEWORK" },
            },
        };
        Assert.NotNull(FindItemsBroadQueryPolicy.DescribeBroadQueryError(broadSearch, countOnly: false, allowBroadQuery: false));
        Assert.Null(FindItemsBroadQueryPolicy.DescribeBroadQueryError(broadSearch, countOnly: true, allowBroadQuery: false));
        Assert.Null(FindItemsBroadQueryPolicy.DescribeBroadQueryError(broadSearch, countOnly: false, allowBroadQuery: true));

        var narrowedSearch = new FindItemsSearch
        {
            CombineOperator = FindItemsCombineOperators.All,
            Conditions = new List<FindItemsCondition>
            {
                new FindItemsCondition { Category = "Item", Property = "Name", Operator = "contains", Value = "of SBFRAMEWORK" },
                new FindItemsCondition { Category = "Item", Property = "Name", Operator = "contains", Value = "100-ST-01" },
            },
        };
        Assert.Null(FindItemsBroadQueryPolicy.DescribeBroadQueryError(narrowedSearch, countOnly: false, allowBroadQuery: false));

        Assert.NotNull(FindItemsBroadQueryPolicy.ValidateMaxSeconds(0));
        Assert.NotNull(FindItemsBroadQueryPolicy.ValidateMaxSeconds(181));
        Assert.Null(FindItemsBroadQueryPolicy.ValidateMaxSeconds(30));
    }

    [Fact]
    public void FindItemsTool_ExposesMaxSecondsAndAllowBroadQuery()
    {
        var method = McpReadOnlyMode.RegisteredToolMethods().Single(m => m.Name == "FindItems");
        var tool = McpServerTool.Create(method, _ => throw new InvalidOperationException("not invoked"));
        var schema = JsonNode.Parse(tool.ProtocolTool.InputSchema.GetRawText())!;
        Assert.NotNull(schema["properties"]!["maxSeconds"]);
        Assert.Equal("boolean", schema["properties"]!["allowBroadQuery"]!["type"]!.GetValue<string>());
        Assert.False(schema["properties"]!["allowBroadQuery"]!["default"]!.GetValue<bool>());
    }
}
