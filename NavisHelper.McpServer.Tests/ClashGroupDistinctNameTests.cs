using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #654: clash_group_results groupBy=ancestor merged results under different walls into one group,
// because their anonymous leaf nodes share the name "Facet Group" and the group key was that name.
// Groups are now keyed by the owner item; these tests cover how the distinct owners are named.
public sealed class ClashGroupDistinctNameTests
{
    private const string FacetsInWall = "APS / Wall / Facet Group";

    private static IList<string> Names(string[] owners, string[] paths, string[]? keys = null, int[]? positions = null,
        string mode = ClashGroupNameHelper.GroupNameModeOwnerName, string prefix = "") =>
        ClashGroupNameHelper.BuildDistinctCleanNames(mode, prefix, owners, paths, keys, positions);

    [Fact]
    public void Unique_owner_names_keep_the_plain_name() =>
        Assert.Equal(new[] { "Wall A", "Wall B" },
            Names(new[] { "Wall A", "Wall B" }, new[] { "Model / L1 / Wall A", "Model / L1 / Wall B" }));

    [Fact]
    public void Same_name_owners_under_different_parents_get_the_parent_name() =>
        Assert.Equal(new[] { "Facet Group (STWALL 1 of CWALL 1)", "Facet Group (STWALL 2 of CWALL 1)", "Pipe" },
            Names(new[] { "Facet Group", "Facet Group", "Pipe" }, new[]
            {
                "APS / CWALL 1 / STWALL 1 of CWALL 1 / Facet Group",
                "APS / CWALL 1 / STWALL 2 of CWALL 1 / Facet Group",
                "APS / PIPES / Pipe",
            }));

    [Fact]
    public void The_parent_tail_grows_only_until_the_owners_differ() =>
        Assert.Equal(new[] { "NH Facet Group (Zone 1 - Wall)", "NH Facet Group (Zone 2 - Wall)", "NH Facet Group (Door)" },
            Names(new[] { "Facet Group", "Facet Group", "Facet Group" },
                new[] { "APS / Zone 1 / Wall / Facet Group", "APS / Zone 2 / Wall / Facet Group", "APS / Zone 2 / Door / Facet Group" },
                prefix: "NH"));

    [Fact]
    public void Owners_with_identical_paths_get_an_ordinal() =>
        Assert.Equal(new[] { "Facet Group (Wall)", "facet group (Wall) (2)" },
            Names(new[] { "Facet Group", "facet  group" }, new[] { FacetsInWall, "APS / Wall / facet  group" }));

    [Fact]
    public void Owner_path_mode_uses_ordinals_only() =>
        Assert.Equal(new[] { "APS _ Wall 1 _ F", "APS _ Wall 2 _ F", "APS _ Wall 1 _ F (2)" },
            Names(new[] { "F", "F", "F" }, new[] { "APS _ Wall 1 _ F", "APS _ Wall 2 _ F", "APS _ Wall 1 _ F" },
                mode: ClashGroupNameHelper.GroupNameModeOwnerPath));

    [Fact]
    public void A_generated_name_never_takes_the_name_of_an_unshared_owner() =>
        Assert.Equal(new[] { "Facet Group (Wall) (2)", "Facet Group (Wall) (3)", "Facet Group (Wall)" },
            Names(new[] { "Facet Group", "Facet Group", "Facet Group (Wall)" },
                new[] { "Wall / Facet Group", "Wall / Facet Group", "Other / Facet Group (Wall)" }));

    [Fact]
    public void A_large_bucket_of_identical_paths_gets_consecutive_ordinals()
    {
        var names = Names(Enumerable.Repeat("Facet Group", 2000).ToArray(), Enumerable.Repeat(FacetsInWall, 2000).ToArray());

        Assert.Equal("Facet Group (Wall) (2000)", names[1999]);
        Assert.Equal(2000, names.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void An_owner_name_with_the_path_separator_is_not_taken_for_a_parent() =>
        Assert.Equal(new[] { "Valve _ Body (West)", "Valve _ Body (East)" },
            Names(new[] { "Valve / Body", "Valve / Body" }, new[] { "Model / West / Valve / Body", "Model / East / Valve / Body" }));

    // PR #735 review: result and group order change once the grouping is applied (FindOrCreateGroup
    // inserts at index 0), and owners drop out under minGroupSize; neither may move a name to another owner.
    [Fact]
    public void Ordinals_follow_owner_keys_not_input_order()
    {
        var owners = new[] { "Facet Group", "Facet Group", "Facet Group" };
        var paths = new[] { FacetsInWall, FacetsInWall, FacetsInWall };
        var keys = new[] { "m|2", "m|0", "m|1" };

        var forward = Names(owners, paths, keys);
        var reversed = Names(owners, paths, keys.Reverse().ToArray());

        Assert.Equal(new[] { "Facet Group (Wall) (3)", "Facet Group (Wall)", "Facet Group (Wall) (2)" }, forward);
        Assert.Equal(forward.Reverse(), reversed);
    }

    [Fact]
    public void Sibling_positions_keep_each_owner_name_when_another_owner_drops_out()
    {
        var all = Names(new[] { "Facet Group", "Facet Group", "Facet Group" }, new[] { FacetsInWall, FacetsInWall, FacetsInWall },
            new[] { "m|4", "m|7", "m|9" }, new[] { 5, 8, 10 });
        var withoutFirst = Names(new[] { "Facet Group", "Facet Group" }, new[] { FacetsInWall, FacetsInWall },
            new[] { "m|9", "m|7" }, new[] { 10, 8 });

        Assert.Equal(new[] { "Facet Group (Wall) (5)", "Facet Group (Wall) (8)", "Facet Group (Wall) (10)" }, all);
        Assert.Equal(new[] { "Facet Group (Wall) (10)", "Facet Group (Wall) (8)" }, withoutFirst);
    }

    [Fact]
    public void The_plugin_groups_ancestor_owners_by_item_and_orders_ordinals_by_tree_position()
    {
        var support = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services",
            "DocumentCommandService.Clash.GroupSupport.cs"));
        int start = support.IndexOf("private static ClashGroupTestPlan BuildClashGroupTestPlan(", StringComparison.Ordinal);
        var plan = support.Substring(start, support.IndexOf("private static string BuildClashGroupKey(", start, StringComparison.Ordinal) - start);

        Assert.Contains("sourceRows.GroupBy(row => row.Owner)", plan, StringComparison.Ordinal);
        Assert.Contains("ClashGroupNameHelper.BuildDistinctCleanNames(", plan, StringComparison.Ordinal);
        Assert.Contains("var cleanName = cleanNames[groupIndex];", plan, StringComparison.Ordinal);
        Assert.Contains("BuildOwnerTreePosition(group[0].Owner, childIndexCache)", plan, StringComparison.Ordinal);
        Assert.DoesNotContain("ResultIndex", plan, StringComparison.Ordinal);
    }
}
