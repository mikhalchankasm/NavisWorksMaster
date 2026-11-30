using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class Part2ErgonomicsTests
{
    [Fact]
    public void RootItemInfo_ExposesChildCountAndIsEmpty()
    {
        var emptyRoot = new RootItemInfo { DisplayName = "EMPTY.rvm", ChildCount = 0, IsEmpty = true };
        var populatedRoot = new RootItemInfo { DisplayName = "PIPE.rvm", ChildCount = 42, IsEmpty = false };

        Assert.Equal(0, emptyRoot.ChildCount);
        Assert.True(emptyRoot.IsEmpty);
        Assert.Equal(42, populatedRoot.ChildCount);
        Assert.False(populatedRoot.IsEmpty);
    }

    [Fact]
    public void ClashOneVsRestRequest_DefaultsCreateSelectionSetsToNullAndServiceDefaultsTrue()
    {
        var request = new ClashOneVsRestRequest();
        Assert.Null(request.CreateSelectionSets);

        var root = RepositoryPaths.Root;
        var service = File.ReadAllText(Path.Combine(root, "NavisHelper", "Agent", "Services", "ClashOneVsRestService.cs"));
        var grouping = File.ReadAllText(Path.Combine(root, "NavisHelper", "Agent", "Services", "DocumentCommandService.Clash.Grouping.cs"));
        var resolver = File.ReadAllText(Path.Combine(root, "NavisHelper", "Agent", "Services", "SelectionSetReferenceResolver.cs"));
        var searchIndex = File.ReadAllText(Path.Combine(root, "NavisHelper", "Agent", "Services", "SearchService.Index.cs"));

        Assert.Contains("request.CreateSelectionSets.GetValueOrDefault(true)", service, StringComparison.Ordinal);
        Assert.Contains("BuildDirectModelPaths", service, StringComparison.Ordinal);
        Assert.Contains("isExplicitRenameBatch", grouping, StringComparison.Ordinal);
        Assert.Contains("ModelRootChildMatchKind.Child", resolver, StringComparison.Ordinal);
        Assert.Contains("IsEmpty = childCount == 0 && !hasGeometry", searchIndex, StringComparison.Ordinal);
    }
}
