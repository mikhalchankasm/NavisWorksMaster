using System;
using System.IO;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// The service is plugin code that L0 cannot run, so these pin its source. Found by the 2.18.0.0 L3 run
// (#381): each stacked copy's geometry leaf has its own parent node, so keying parents by identity never
// reported sameParentAndName, while the contract promises a comparison of the printed parent path.
public sealed class DuplicateGeometryParentKeyTests
{
    [Fact]
    public void ParentsAreKeyedByPrintedPathAndRootsByIdentity()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "DuplicateGeometryService.cs"));
        Assert.Contains("var rootKey = NodeKey(root, nodeKeys);", service, StringComparison.Ordinal);
        Assert.Contains("RootKey = rootKey,", service, StringComparison.Ordinal);
        Assert.DoesNotContain("ParentKey = NodeKey(", service, StringComparison.Ordinal);
        Assert.Contains("SearchService.PrintItemPath(parent)", service, StringComparison.Ordinal);
    }

    // Two roots appended from the same file print identical parent paths; without the root
    // identity in the key, excludeSameParentAndName dropped their real cross-root duplicates.
    [Fact]
    public void ParentKeysAreQualifiedByTheirRootIdentity()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "DuplicateGeometryService.cs"));
        Assert.Contains("rootKey + \"|\" + (parent == null ? string.Empty : SearchService.PrintItemPath(parent))", service, StringComparison.Ordinal);
        var contracts = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "docs", "MCP_TOOL_CONTRACTS.md"));
        Assert.Contains("printed parent paths within the same root", contracts, StringComparison.Ordinal);
    }

    [Fact]
    public void TheContractNoLongerSaysParentsAreComparedByIdentity()
    {
        var contracts = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "docs", "MCP_TOOL_CONTRACTS.md"));
        Assert.DoesNotContain("Roots and parents are compared by node identity", contracts, StringComparison.Ordinal);
        Assert.Contains("ordinal parent path equality", contracts, StringComparison.Ordinal);
    }
}
