using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class FindItemsNamedScopeTests
{
    private sealed class Node(string name, params Node[] children)
    {
        public string Name => name;
        public Node[] Children => children;
    }

    [Theory]
    [InlineData("Area.RVM")]
    [InlineData("Участок.dwg")]
    [InlineData("Area.nwc")]
    public void AppendedFileSkipsDescendantsAndFullScan(string name)
    {
        var file = new Node(name, new Node(name));
        var root = new Node("all.nwd", new Node("Other.rvm"), file);
        var matches = FindItemsNamedScope.Resolve(
            name.ToLowerInvariant(), new[] { root },
            node => node == root ? node.Children : throw new InvalidOperationException("Entered a subtree"),
            node => node.Name, NoScan, () => { });

        Assert.Same(file, Assert.Single(matches));
    }

    [Fact]
    public void TopLevelFileIsFoundOnceEvenWhenRepeated()
    {
        var file = new Node("Area.rvm");
        Assert.Same(file, Assert.Single(Resolve(file.Name, [file, file], NoScan)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DistinctFilesAreAmbiguousAcrossBothLevels(bool topLevel)
    {
        var first = new Node("Area.rvm");
        var second = new Node("AREA.RVM");
        Node[] roots = topLevel ? [first, new Node("all.nwd", second)] : [new Node("all.nwd", first, second)];
        Assert.Equal(new[] { first, second }, Resolve(first.Name, roots, NoScan));
    }

    [Theory]
    [InlineData("SITE")]
    [InlineData("/Area.rvm")]
    [InlineData("Folder\\Area.rvm")]
    [InlineData("Area.txt")]
    public void OrdinaryNamesKeepGlobalAmbiguityChecks(string name)
    {
        var top = new Node(name);
        var deep = new Node(name);
        Assert.Equal(new[] { top, deep }, Resolve(name, [top], () => [top, deep]));
    }

    [Fact]
    public void ShallowMissFallsBackToExactDisplayName()
    {
        var nested = new Node("Area.rvm");
        var other = new Node("OtherArea.rvm");
        Assert.Same(nested, Assert.Single(Resolve(nested.Name, [other], () => [other, nested])));
        Assert.Empty(Resolve("Missing.rvm", [other], () => [other, nested]));
    }

    [Fact]
    public void BudgetExhaustionCannotAcceptPartialMatches()
    {
        var file = new Node("Area.rvm");
        var visited = 0;
        Assert.Throws<TimeoutException>(() => FindItemsNamedScope.Resolve(
            file.Name, new[] { file, new Node(file.Name) }, n => n.Children,
            n => { visited++; return n.Name; }, NoScan,
            () => { if (visited > 0) throw new TimeoutException(); }));
    }

    private static List<Node> Resolve(string name, Node[] roots, Func<IEnumerable<Node>> scan) =>
        FindItemsNamedScope.Resolve(name, roots, n => n.Children, n => n.Name, scan, () => { });

    private static IEnumerable<Node> NoScan() => throw new InvalidOperationException("Full tree scan");
}
