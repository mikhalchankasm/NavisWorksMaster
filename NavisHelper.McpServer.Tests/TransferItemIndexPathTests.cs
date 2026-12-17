using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class TransferItemIndexPathTests
{
    private static TransferItemCandidate<string> Describe(string item, string path) =>
        new() { Name = item, Item = item, Path = path, InstanceGuid = "id-" + item, ElementId = "e-" + item };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RootsOnlyBinds265PairsAcross432RootsWithChangedOrRecycledIdentifiers(bool recycled)
    {
        var roots = Enumerable.Range(0, 432).Select(i => $"plant-{i}.rvm").ToArray();
        var visits = 0;
        var index = TransferItemIndex<string>.CreateRootsOnly(roots, root => { visits++; return Describe(root, root); }, () => { });
        Assert.Equal(432, visits);
        Assert.Equal(432, index.Count);
        // The builder accepts only roots and their names: no child accessor can be invoked.
        for (var pair = 0; pair < 265; pair++)
        foreach (var ordinal in new[] { pair, (pair + 167) % roots.Length })
        {
            var reference = new TransferModelItemRef
            {
                Path = roots[ordinal].ToUpperInvariant(), Name = roots[(ordinal + 1) % roots.Length],
                InstanceGuid = recycled ? "id-" + roots[(ordinal + 1) % roots.Length] : "old-guid",
                ElementId = "old-element",
            };
            var match = index.Resolve(reference);
            Assert.True(match.Matched);
            Assert.Equal(roots[ordinal], match.MatchedItem);
            Assert.Equal(TransferItemMatchKinds.Path, match.MatchKind);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("missing")]
    [InlineData("Root/child")]
    [InlineData("Root\\child")]
    [InlineData("/Root")]
    [InlineData("Root/")]
    [InlineData(" Root")]
    [InlineData("Root ")]
    public void RootsOnlyNeverFallsBackToIdentifiersOrName(string? path)
    {
        var index = TransferItemIndex<string>.CreateRootsOnly(new[] { "Root" }, n => Describe(n, n), () => { });
        Assert.False(index.Resolve(new TransferModelItemRef
        {
            Path = path, Name = "Root", InstanceGuid = "id-Root", ElementId = "e-Root",
        }).Matched);
        Assert.False(index.Resolve(null).Matched);
    }

    [Fact]
    public void RootsOnlyPreservesExactWhitespace()
    {
        var index = TransferItemIndex<string>.CreateRootsOnly(new[] { " Plant.rvm", "Plant.rvm" }, n => Describe(n, n), () => { });
        Assert.Equal(" Plant.rvm", index.Resolve(new TransferModelItemRef { Path = " Plant.rvm" }).MatchedItem);
        Assert.Equal("Plant.rvm", index.Resolve(new TransferModelItemRef { Path = "Plant.rvm" }).MatchedItem);
    }

    [Fact]
    public void RootsOnlyDuplicatesCannotBeDisambiguatedByGuidOrClass()
    {
        var index = TransferItemIndex<string>.CreateRootsOnly(new[] { "Root", "ROOT", "Other" }, n => new()
        {
            Item = n, Name = n, Path = n, InstanceGuid = n == "Root" ? "unique-guid" : "other-guid",
            ClassName = n == "Root" ? "Model" : "Other",
        }, () => { });
        var match = index.Resolve(new TransferModelItemRef { Path = "root", Name = "Root", InstanceGuid = "unique-guid", ClassName = "Model" });
        Assert.False(match.Matched);
        Assert.Equal(2, match.CandidateCount);
        Assert.Equal(TransferItemMatchKinds.AmbiguousName, match.MatchKind);
        Assert.Equal("Other", index.Resolve(new TransferModelItemRef { Path = "other" }).MatchedItem);
    }

    [Fact]
    public void RootsOnlyPollsDeadlineDuringAndAfterEnumeration()
    {
        var visits = 0;
        Assert.Throws<OperationCanceledException>(() => TransferItemIndex<string>.CreateRootsOnly(
            Enumerable.Range(0, 10000).Select(i => i.ToString()), n => { visits++; return Describe(n, n); },
            () => { if (visits > 0) throw new OperationCanceledException(); }));
        Assert.InRange(visits, 1, TransferItemIndexBudget.DeadlineCheckInterval);
        visits = 0;
        Assert.Throws<OperationCanceledException>(() => TransferItemIndex<string>.CreateRootsOnly(
            new[] { "Root" }, n => { visits++; return Describe(n, n); },
            () => { if (visits > 0) throw new OperationCanceledException(); }));
        Assert.Equal(1, visits);
    }

    [Fact]
    public void LegacyIndexStillPrefersGuidOverPath()
    {
        var index = new TransferItemIndex<string>();
        index.Add(Describe("Root", "Root"));
        index.Add(Describe("Other", "Other"));
        Assert.Equal("Other", index.Resolve(new TransferModelItemRef { Path = "Root", InstanceGuid = "id-Other" }).MatchedItem);
    }

    [Fact]
    public void ClashTestTransferRootsOnlyBlocksWritesBeforeCreatingOrReplacingTests()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "ClashTestTransferSnapshotService.cs"));
        var guard = source.IndexOf("if (rootsOnly && (needsRemapInTest > 0 || hadTruncatedSide))", StringComparison.Ordinal);
        Assert.True(guard >= 0 && guard < source.IndexOf("var test = BuildClashTest", StringComparison.Ordinal));
        Assert.Contains("return;", source[guard..source.IndexOf("}", guard, StringComparison.Ordinal)]);
        Assert.Contains("rootsOnly: request.RootsOnly", source);
        Assert.Contains("\"blocked\"", source.Substring(guard, 400));
        var targetSource = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "SavedViewpointTransferService.cs"));
        var rootStart = targetSource.IndexOf("private static TransferItemIndex<ModelItem> RootIndex", StringComparison.Ordinal);
        var rootCode = targetSource.Substring(rootStart, targetSource.IndexOf("/// <summary>", rootStart, StringComparison.Ordinal) - rootStart);
        Assert.Contains("CreateRootsOnly", rootCode);
        Assert.Contains("if (!rootsOnly && DryRunIndexSkipMemo.ShouldSkip", targetSource);
        Assert.Matches(@"if \(!rootsOnly\)\s*DryRunIndexSkipMemo.Remember", targetSource);
        Assert.DoesNotContain("Children", rootCode);
        Assert.DoesNotContain("ExactIndex", rootCode);
        Assert.Matches(@"if \(rootsOnly\)\s*\{\s*using \(HostRequestDeadline.BeginWithCap\(TransferItemIndexBudget.DryRunBudgetMs\)\)\s*return RootIndex", targetSource);
    }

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
