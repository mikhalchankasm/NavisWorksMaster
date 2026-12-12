using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class TransferItemIndexPathTests
{
    private static TransferItemCandidate<string> Describe(string item, string path) =>
        new() { Name = item, Item = item, Path = path, InstanceGuid = "id-" + item, ElementId = "e-" + item };

    [Fact]
    public void ThirtySidesAcrossTenAppendedModelsNeverReadChildren()
    {
        var roots = Enumerable.Range(0, 10).Select(i => $"plant-{i}.rvm").ToArray();
        var sides = Enumerable.Range(0, 15).SelectMany(i => new[] { roots[i % 10], roots[(i + 1) % 10] })
            .Select(n => new TransferModelItemRef { Path = n, Name = n, InstanceGuid = "id-" + n }).ToArray();
        var index = TransferPathIndex.TryBuild(sides, roots, _ => throw new InvalidOperationException("Unexpected descent"),
            n => n, Describe, () => { });
        Assert.Equal(10, index.Count);
        Assert.All(sides, side => Assert.Equal(side.Name, index.Resolve(side).MatchedItem));
    }

    [Fact]
    public void VisibilityAndMaterialsReuseEachParentOnce()
    {
        var requests = new[] { "root/Pipe/A", "Root/pipe/B", "Root/pipe/A" }
            .Select(path => new TransferModelItemRef { Path = path }).ToArray();
        var reads = new List<string>();
        IEnumerable<string> Children(string item)
        {
            reads.Add(item);
            return item == "Root" ? new[] { "Pipe" } : new[] { "A", "B" };
        }
        var index = TransferPathIndex.TryBuild(requests, new[] { "Root" }, Children, n => n, Describe, () => { });
        Assert.Equal(new[] { "Root", "Pipe" }, reads);
        Assert.Equal(2, index.Count);
        Assert.Equal("B", index.Resolve(requests[1]).MatchedItem);
    }

    [Theory]
    [InlineData("Root", "moved", null)]
    [InlineData("Root", null, "different")]
    [InlineData("missing", null, null)]
    [InlineData(null, null, null)]
    [InlineData("Root/X", null, null)]
    [InlineData("Root//A", null, null)]
    public void AnyUncertainReferenceFallsBackForTheEntireBatch(string? path, string? guid, string? id)
    {
        var requests = new[] { new TransferModelItemRef { Path = "Root" },
            new TransferModelItemRef { Path = path, InstanceGuid = guid, ElementId = id } };
        Assert.Null(TransferPathIndex.TryBuild(requests, new[] { "Root" }, _ => new[] { "X", "x" }, n => n, Describe, () => { }));
    }

    [Fact]
    public void DuplicateRootsAndUnescapedSeparatorsAreNeverGuessed()
    {
        var refs = new[] { new TransferModelItemRef { Path = "A" } };
        foreach (var roots in new[] { new[] { "A", "a" }, new[] { "A", "A/B" } })
            Assert.Null(TransferPathIndex.TryBuild(refs, roots, _ => Array.Empty<string>(), n => n, Describe, () => { }));
    }

    [Fact]
    public void LateLegacyReferenceAvoidsSpeculativeTraversal()
    {
        var refs = new[] { new TransferModelItemRef { Path = "A/B" }, new TransferModelItemRef { InstanceGuid = "legacy" } };
        Assert.Null(TransferPathIndex.TryBuild(refs, new[] { "A" }, _ => throw new InvalidOperationException("Unexpected traversal"),
            n => n, Describe, () => { }));
    }

    [Fact]
    public void ALongSiblingListPollsTheDeadline()
    {
        var roots = Enumerable.Range(0, 10000).Select(i => i.ToString());
        var refs = new[] { new TransferModelItemRef { Path = "missing" } };
        Assert.Throws<OperationCanceledException>(() => TransferPathIndex.TryBuild(refs, roots,
            _ => Array.Empty<string>(), n => n, Describe, () => throw new OperationCanceledException()));
    }
}
