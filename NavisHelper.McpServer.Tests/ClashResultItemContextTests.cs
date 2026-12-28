using System.Reflection;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashResultItemContextTests
{
    [Fact]
    public void FormatPathJoinsNonEmptySegmentsWithSlashSeparator()
    {
        var path = ClashResultItemContextHelper.FormatPath(new[] { "6501.5.nwd", "100000-TK-01.rvm", " ", "PIPE-101" });
        Assert.Equal("6501.5.nwd / 100000-TK-01.rvm / PIPE-101", path);
        Assert.Equal(string.Empty, ClashResultItemContextHelper.FormatPath(Array.Empty<string>()));
    }

    [Fact]
    public void ResolveRootNamePrefersChildModelUnderNwdContainer()
    {
        var nwdSegments = new[] { "6501.5.nwd", "100000-TK-01.rvm", "ZONE", "PIPE-101" };
        Assert.Equal("100000-TK-01.rvm",
            ClashResultItemContextHelper.ResolveRootName(nwdSegments, "6501.5.nwd", @"D:\models\100000-TK-01.rvm"));

        // Even without SourceFile property, an NWD container root promotes segment[1].
        Assert.Equal("100000-AS-02.rvm",
            ClashResultItemContextHelper.ResolveRootName(
                new[] { "Project.NWD", "100000-AS-02.rvm", "BEAM-1" },
                "Project.NWD",
                ""));
    }

    [Fact]
    public void ResolveRootNameKeepsDirectModelRootInNwf()
    {
        var nwfSegments = new[] { "100000-TK-01.rvm", "ZONE", "PIPE-101" };
        Assert.Equal("100000-TK-01.rvm",
            ClashResultItemContextHelper.ResolveRootName(nwfSegments, "100000-TK-01.rvm", "100000-TK-01.rvm"));
    }

    [Fact]
    public void ResolveSourceFilePrefersAncestorOverModelFallback()
    {
        Assert.Equal("100000-TK-01.rvm",
            ClashResultItemContextHelper.ResolveSourceFile("100000-TK-01.rvm", "6501.5.nwd", "6501.5.nwd"));
        Assert.Equal(@"C:\proj\a.nwc",
            ClashResultItemContextHelper.ResolveSourceFile("", @"C:\proj\a.nwc", "fallback.nwd"));
        Assert.Equal("fallback.nwd",
            ClashResultItemContextHelper.ResolveSourceFile("", "", "fallback.nwd"));
    }

    [Fact]
    public void ClashListResultsExposesIncludeItemPathsAndContextFields()
    {
        var method = typeof(NavisworksClashListingTools).GetMethod("ClashListResults", BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(method);
        var param = method!.GetParameters().SingleOrDefault(p => p.Name == "includeItemPaths");
        Assert.NotNull(param);
        Assert.Equal(typeof(bool), param!.ParameterType);
        Assert.Equal(false, param.DefaultValue);

        Assert.NotNull(typeof(ClashListResultsRequest).GetProperty("IncludeItemPaths"));
        foreach (var name in new[] { "Item1Path", "Item2Path", "Item1Root", "Item2Root", "Item1SourceFile", "Item2SourceFile" })
            Assert.NotNull(typeof(ClashResultSummary).GetProperty(name));

        var listing = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "DocumentCommandService.Clash.Listing.cs"));
        var skipIdx = listing.IndexOf("sortedRows.Skip(page.Offset).Take(page.ReturnedCount)", StringComparison.Ordinal);
        var populateIdx = listing.IndexOf("PopulateClashResultItemContext(", StringComparison.Ordinal);
        Assert.True(skipIdx >= 0 && populateIdx > skipIdx, "Item context must be populated only on the paged slice.");
    }

    // Reading names costs native calls per item: a six-row page of a 280,800-result test took 30 seconds (#1232).
    [Fact]
    public void ItemNamesAreReadForThePageUnlessDedupeNeedsThemAll()
    {
        var listing = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "DocumentCommandService.Clash.Listing.cs"));
        Assert.Contains("var namesForEveryRow = includeItemNames && request.Dedupe == true;", listing, StringComparison.Ordinal);
        Assert.Contains("EnumerateClashResultSummaries(test, namesForEveryRow, includeAssignedTo,", listing, StringComparison.Ordinal);

        var page = listing.IndexOf("sortedRows.Skip(page.Offset).Take(page.ReturnedCount)", StringComparison.Ordinal);
        var guard = listing.IndexOf("if (includeItemNames && !namesForEveryRow)", StringComparison.Ordinal);
        var names = listing.IndexOf("PopulateClashResultItemNames(row, sourceResult);", StringComparison.Ordinal);
        Assert.True(page >= 0 && guard > page && names > guard, "Names must be read only for the returned rows.");

        // The enumeration itself reads names only when it is asked to.
        var support = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "ClashReportService.DataSupport.cs"));
        var enumeration = support.Substring(0, support.IndexOf("void PopulateClashResultItemNames(", StringComparison.Ordinal));
        Assert.Matches(@"if \(includeItemNames\)\s+PopulateClashResultItemNames\(summary, result\);", enumeration);
        Assert.DoesNotContain("GetClashItemNames(", enumeration, StringComparison.Ordinal);
        Assert.DoesNotContain("GetClashItemCount(", enumeration, StringComparison.Ordinal);
    }

    [Fact]
    public void NamesNeverDecideTheOrderOfRows()
    {
        var support = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "ClashReportService.DataSupport.cs"));
        var start = support.IndexOf("SortClashResultSummaries(", StringComparison.Ordinal);
        var body = support.Substring(start, support.IndexOf("SortClashReportRows(", start, StringComparison.Ordinal) - start);
        Assert.DoesNotContain("Item1", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Item2", body, StringComparison.Ordinal);
    }
}
