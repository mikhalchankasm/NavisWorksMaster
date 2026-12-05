using System.Reflection;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class PathSelectionSetTests
{
    private sealed class FakeNode
    {
        public string Name { get; set; } = string.Empty;
        public List<FakeNode> Children { get; } = new List<FakeNode>();
        public bool Disposed { get; set; }
    }

    [Fact]
    public void ValidateRejectsEmptyOverLimitConflictingScopesAndApplyWithoutName()
    {
        Assert.NotNull(PathSelectionSetRules.Validate(new CreateSelectionSetFromPathsRequest()));
        Assert.NotNull(PathSelectionSetRules.Validate(new CreateSelectionSetFromPathsRequest
        {
            Paths = new List<string> { "   " },
        }));
        Assert.NotNull(PathSelectionSetRules.Validate(new CreateSelectionSetFromPathsRequest
        {
            Paths = Enumerable.Range(0, PathSelectionSetRules.MaxPaths + 1).Select(i => "A / B" + i).ToList(),
        }));
        Assert.NotNull(PathSelectionSetRules.Validate(new CreateSelectionSetFromPathsRequest
        {
            Paths = new List<string> { "A / B" },
            ScopeHandle = "mh_000001",
            ScopeNodePath = "Root / A",
        }));
        Assert.NotNull(PathSelectionSetRules.Validate(new CreateSelectionSetFromPathsRequest
        {
            Paths = new List<string> { "A / B" },
            Apply = true,
            Name = "",
        }));

        // Dry-run without name is valid (resolves paths into matchHandle).
        Assert.Null(PathSelectionSetRules.Validate(new CreateSelectionSetFromPathsRequest
        {
            Paths = new List<string> { "A / B" },
            Apply = false,
            Name = "",
        }));
        Assert.Null(PathSelectionSetRules.Validate(new CreateSelectionSetFromPathsRequest
        {
            Paths = new List<string> { "A / B" },
            Apply = true,
            Name = "Batch 1",
        }));
    }

    [Fact]
    public void SplitSegmentsHandlesBothPrintedAndSlashPaths()
    {
        Assert.Equal(
            new[] { "6501.5.nwd", "100000-TK-01.rvm", "DN50/PN16" },
            PathSelectionSetRules.SplitSegments("6501.5.nwd / 100000-TK-01.rvm / DN50/PN16"));
        Assert.Equal(
            new[] { "Root", "Zone", "Pipe-1" },
            PathSelectionSetRules.SplitSegments("/Root/Zone/Pipe-1"));
    }

    [Fact]
    public void PrefixTrieMatchesUniqueAmbiguousMissingAndDisposesNonMatchingSubtrees()
    {
        var unvisitedDeep = new FakeNode { Name = "DeepLeaf" };
        var skippedBranch = new FakeNode { Name = "Unrelated" };
        skippedBranch.Children.Add(unvisitedDeep);

        var pipe1 = new FakeNode { Name = "PIPE-1" };
        var dupA = new FakeNode { Name = "DUP" };
        var dupB = new FakeNode { Name = "DUP" };
        var zone = new FakeNode { Name = "ZONE" };
        zone.Children.AddRange(new[] { pipe1, dupA, dupB, skippedBranch });

        var root = new FakeNode { Name = "MODEL.rvm" };
        root.Children.Add(zone);

        var trie = new PathSelectionTrie(ignoreCase: true);
        trie.AddPath("MODEL.rvm / ZONE / pipe-1", PathSelectionSetRules.SplitSegments("MODEL.rvm / ZONE / pipe-1"));
        trie.AddPath("MODEL.rvm / ZONE / DUP", PathSelectionSetRules.SplitSegments("MODEL.rvm / ZONE / DUP"));
        trie.AddPath("MODEL.rvm / ZONE / MISSING", PathSelectionSetRules.SplitSegments("MODEL.rvm / ZONE / MISSING"));

        var resolution = trie.Resolve(
            new[] { root },
            n => n.Name,
            n => n.Children,
            n => n.Disposed = true);

        Assert.False(resolution.StoppedByBudget);
        Assert.Equal(2, resolution.MatchedPathCount);
        Assert.Equal(3, resolution.UniqueMatches.Count);
        Assert.Contains(pipe1, resolution.UniqueMatches);
        Assert.Contains(dupA, resolution.UniqueMatches);
        Assert.Contains(dupB, resolution.UniqueMatches);
        Assert.Equal(new[] { "MODEL.rvm / ZONE / MISSING" }, resolution.MissingPaths);
        Assert.Equal(new[] { "MODEL.rvm / ZONE / DUP" }, resolution.AmbiguousPaths);

        // Unrelated branch was discarded immediately without ever scanning DeepLeaf.
        Assert.True(skippedBranch.Disposed);
        Assert.False(unvisitedDeep.Disposed);
        Assert.False(pipe1.Disposed);
        Assert.False(root.Disposed);
    }

    [Fact]
    public void AbandonedMatchesAreReleasedExceptStartNodes()
    {
        var pipe = new FakeNode { Name = "PIPE-1" };
        var root = new FakeNode { Name = "MODEL.rvm" };
        root.Children.Add(pipe);

        var trie = new PathSelectionTrie(ignoreCase: true);
        trie.AddPath("MODEL.rvm", PathSelectionSetRules.SplitSegments("MODEL.rvm"));
        trie.AddPath("MODEL.rvm / PIPE-1", PathSelectionSetRules.SplitSegments("MODEL.rvm / PIPE-1"));
        var startNodes = new[] { root };
        var resolution = trie.Resolve(startNodes, n => n.Name, n => n.Children, n => n.Disposed = true);
        Assert.Contains(root, resolution.UniqueMatches);
        Assert.Contains(pipe, resolution.UniqueMatches);

        PathSelectionSetRules.ReleaseAbandonedMatches(resolution.UniqueMatches, startNodes, n => n.Disposed = true);

        // The start node stands for model.RootItem, which the walk must never dispose (TECH-W13).
        Assert.False(root.Disposed);
        Assert.True(pipe.Disposed);
    }

    [Fact]
    public void TimeoutPathKeepsStartNodesAndHonoursCancellation()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "PathSelectionSetService.cs"));
        Assert.Contains("ReleaseAbandonedMatches(resolution.UniqueMatches, startNodes,", service, StringComparison.Ordinal);
        Assert.Contains("deadline != null && deadline.ShouldStop", service, StringComparison.Ordinal);
        Assert.DoesNotContain("deadline != null && deadline.Expired", service, StringComparison.Ordinal);
        Assert.Contains("ErrorCodes.OperationCancelled", service, StringComparison.Ordinal);
    }

    // #653: InsertCopy leaves the parent wrapper stale, so the call that created a missing folder
    // searched the old parent, found nothing and failed. The new folder is re-resolved from the root.
    [Fact]
    public void ACreatedFolderIsReResolvedFromTheLiveRoot()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "PathSelectionSetService.cs"));
        int start = service.IndexOf("private static bool TryResolveSelectionSetFolder(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        int end = service.IndexOf("private static SavedItem FindChildSavedItemByName(", start, StringComparison.Ordinal);
        var walk = service.Substring(start, end - start);

        int insert = walk.IndexOf("selectionSets.InsertCopy(folder,", StringComparison.Ordinal);
        Assert.True(insert >= 0);
        var afterInsert = walk.Substring(insert);
        Assert.DoesNotContain("FindChildSavedItemByName(folder, segment)", afterInsert, StringComparison.Ordinal);
        Assert.Contains("folder = ResolveLiveFolder(selectionSets, segments, segmentIndex);", afterInsert, StringComparison.Ordinal);
        Assert.Contains("GroupItem folder = selectionSets.RootItem;", afterInsert, StringComparison.Ordinal);
        // The re-resolve walks every segment up to and including the one just created.
        Assert.Contains("for (var index = 0; index <= lastIndex && folder != null; index++)", afterInsert, StringComparison.Ordinal);
        Assert.Contains("folder = FindChildSavedItemByName(folder, segments[index]) as GroupItem;", afterInsert, StringComparison.Ordinal);
    }

    [Fact]
    public void ToolAndContractAreWiredWithDryRunDefault()
    {
        var method = typeof(NavisworksPathSelectionTools).GetMethod("CreateSelectionSetFromPaths", BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(method);
        var applyParam = method!.GetParameters().SingleOrDefault(p => p.Name == "apply");
        Assert.NotNull(applyParam);
        Assert.Equal(false, applyParam!.DefaultValue);
        Assert.Equal("create_selection_set_from_paths", HostCommandNames.CreateSelectionSetFromPaths);
        Assert.True(HostCommandEffects.RequiresApproval(HostCommandNames.CreateSelectionSetFromPaths));
    }
}
