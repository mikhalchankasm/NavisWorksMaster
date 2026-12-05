using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #654: clash_group_results groupBy=ancestor merged results under different walls into one group,
// because their anonymous leaf nodes share the name "Facet Group" and the group key was that name.
// Groups are now keyed by the owner item; these tests cover how the distinct owners are named.
public sealed class ClashGroupDistinctNameTests
{
    private const string OwnerName = ClashGroupNameHelper.GroupNameModeOwnerName;
    private const string OwnerPath = ClashGroupNameHelper.GroupNameModeOwnerPath;

    [Fact]
    public void Unique_owner_names_keep_the_plain_name()
    {
        var names = ClashGroupNameHelper.BuildDistinctCleanNames(
            OwnerName,
            string.Empty,
            new[] { "Wall A", "Wall B" },
            new[] { "Model / Level 1 / Wall A", "Model / Level 1 / Wall B" });

        Assert.Equal(new[] { "Wall A", "Wall B" }, names);
    }

    [Fact]
    public void Same_name_owners_under_different_parents_get_the_parent_name()
    {
        var names = ClashGroupNameHelper.BuildDistinctCleanNames(
            OwnerName,
            string.Empty,
            new[] { "Facet Group", "Facet Group", "Pipe" },
            new[]
            {
                "APS / CWALL 1 / STWALL 1 of CWALL 1 / Facet Group",
                "APS / CWALL 1 / STWALL 2 of CWALL 1 / Facet Group",
                "APS / PIPES / Pipe",
            });

        Assert.Equal(
            new[] { "Facet Group (STWALL 1 of CWALL 1)", "Facet Group (STWALL 2 of CWALL 1)", "Pipe" },
            names);
    }

    [Fact]
    public void The_parent_tail_grows_only_until_the_owners_differ()
    {
        var names = ClashGroupNameHelper.BuildDistinctCleanNames(
            OwnerName,
            "NH",
            new[] { "Facet Group", "Facet Group", "Facet Group" },
            new[]
            {
                "APS / Zone 1 / Wall / Facet Group",
                "APS / Zone 2 / Wall / Facet Group",
                "APS / Zone 2 / Door / Facet Group",
            });

        Assert.Equal(
            new[] { "NH Facet Group (Zone 1 - Wall)", "NH Facet Group (Zone 2 - Wall)", "NH Facet Group (Door)" },
            names);
    }

    [Fact]
    public void Owners_with_identical_paths_get_an_ordinal()
    {
        var names = ClashGroupNameHelper.BuildDistinctCleanNames(
            OwnerName,
            string.Empty,
            new[] { "Facet Group", "facet  group" },
            new[] { "APS / Wall / Facet Group", "APS / Wall / facet  group" });

        Assert.Equal(new[] { "Facet Group (Wall)", "facet group (Wall) (2)" }, names);
    }

    [Fact]
    public void Owner_path_mode_uses_ordinals_only()
    {
        var names = ClashGroupNameHelper.BuildDistinctCleanNames(
            OwnerPath,
            string.Empty,
            new[] { "Facet Group", "Facet Group", "Facet Group" },
            new[] { "APS _ Wall 1 _ Facet Group", "APS _ Wall 2 _ Facet Group", "APS _ Wall 1 _ Facet Group" });

        Assert.Equal(
            new[] { "APS _ Wall 1 _ Facet Group", "APS _ Wall 2 _ Facet Group", "APS _ Wall 1 _ Facet Group (2)" },
            names);
    }

    [Fact]
    public void Every_name_stays_distinct_after_matching_normalisation()
    {
        var names = ClashGroupNameHelper.BuildDistinctCleanNames(
            OwnerName,
            string.Empty,
            new[] { "Facet Group", "Facet Group", "Facet Group (Wall)" },
            new[] { "Wall / Facet Group", "Wall / Facet Group", "Other / Facet Group (Wall)" });

        Assert.Equal(3, names.Select(ClashGroupNameHelper.NormalizeKey).Distinct().Count());
        Assert.Equal("Facet Group (Wall)", names[2]);
        Assert.Equal(new[] { "Facet Group (Wall) (2)", "Facet Group (Wall) (3)" }, names.Take(2));
    }

    [Fact]
    public void A_large_bucket_of_identical_paths_gets_consecutive_ordinals()
    {
        var owners = Enumerable.Repeat("Facet Group", 2000).ToArray();
        var paths = Enumerable.Repeat("APS / Wall / Facet Group", 2000).ToArray();

        var names = ClashGroupNameHelper.BuildDistinctCleanNames(OwnerName, string.Empty, owners, paths);

        Assert.Equal("Facet Group (Wall)", names[0]);
        Assert.Equal("Facet Group (Wall) (2000)", names[1999]);
        Assert.Equal(2000, names.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void The_plugin_groups_ancestor_owners_by_item_and_names_them_distinctly()
    {
        var support = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services",
            "DocumentCommandService.Clash.GroupSupport.cs"));
        int start = support.IndexOf("private static ClashGroupTestPlan BuildClashGroupTestPlan(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        int end = support.IndexOf("private static string BuildClashGroupKey(", start, StringComparison.Ordinal);
        var plan = support.Substring(start, end - start);

        Assert.Contains("sourceRows.GroupBy(row => row.Owner)", plan, StringComparison.Ordinal);
        Assert.Contains("ClashGroupNameHelper.BuildDistinctCleanNames(", plan, StringComparison.Ordinal);
        Assert.Contains("var cleanName = cleanNames[groupIndex];", plan, StringComparison.Ordinal);
        // Ordinals are handed out in result order, so a changed group size cannot swap two names.
        Assert.Contains(".OrderBy(index => groupedRows[index][0].WorkItem == null ? int.MaxValue : groupedRows[index][0].WorkItem.ResultIndex)",
            plan, StringComparison.Ordinal);
    }
}
