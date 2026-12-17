using System.Text.Json;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class SavedViewpointRenameManyTests
{
    private static List<SavedViewpointItemInfo> Tree(int count) => Enumerable.Range(0, count).Select(i =>
        new SavedViewpointItemInfo
        {
            ItemId = $"sv:0000.{i:D4}", Name = $"View {i}", Path = $"Folder/View {i}",
            ParentPath = "Folder", Type = "SavedViewpoint", Index = i,
        }).ToList();

    private static SavedViewpointsManageTarget Target(int i, string name) => new() { ItemId = $"sv:0000.{i:D4}", NewName = name };

    [Theory]
    [InlineData(709)]
    [InlineData(5000)]
    public void RenameMany_PreviewAndApplyAgreeAtScale(int count)
    {
        var tree = Tree(count);
        var targets = tree.Select((s, i) => i % 2 == 0 ? Target(i, $"New/{i}") :
            new SavedViewpointsManageTarget { PathOrName = s.Path, NewName = $"New/{i}" }).ToList();
        var preview = SavedViewpointRenameManyPlanner.Build(tree, targets).CreateResponse(false);
        var plan = SavedViewpointRenameManyPlanner.Build(tree, targets);
        var response = plan.CreateResponse(true);
        Assert.Equal(count, preview.MatchedItemCount);
        Assert.Equal(count, preview.PlannedRenameCount);
        Assert.Equal(0, preview.RenamedItemCount);
        Assert.Null(preview.Changed);
        Assert.Equal(preview.Items.Select(i => (i.ItemId, i.Path, i.NewPath)), response.Items.Select(i => (i.ItemId, i.Path, i.NewPath)));
        var liveNames = tree.Select(s => s.Name).ToArray();
        var writes = 0;
        var events = new List<string>();
        plan.Apply((i, name) => { liveNames[i] = name; writes++; }, original =>
        {
            Assert.False(original);
            Assert.Equal(Enumerable.Range(0, count).Select(i => $"New/{i}"), liveNames);
            events.Add("verify");
        }, () => events.Add("commit"), () => { });
        Assert.Equal(count, writes);
        Assert.Equal(new[] { "verify", "commit" }, events);
        Assert.All(preview.Items, i => Assert.False(i.Renamed));
        Assert.Equal("Folder/New/708", preview.Items[708].NewPath);
    }

    [Theory]
    [InlineData("missing", ErrorCodes.SavedViewpointNotFound)]
    [InlineData("unknown-id", ErrorCodes.SavedViewpointNotFound)]
    [InlineData("blank-id", ErrorCodes.SavedViewpointNotFound)]
    [InlineData("mismatch", ErrorCodes.SchemaViolation)]
    [InlineData("duplicate", ErrorCodes.SchemaViolation)]
    [InlineData("ambiguous-name", ErrorCodes.SavedItemAmbiguous)]
    [InlineData("ambiguous-path", ErrorCodes.SavedItemAmbiguous)]
    [InlineData("folder", ErrorCodes.SchemaViolation)]
    [InlineData("animation", ErrorCodes.SchemaViolation)]
    [InlineData("non-leaf", ErrorCodes.SchemaViolation)]
    [InlineData("null", ErrorCodes.SchemaViolation)]
    [InlineData("empty-source", ErrorCodes.SchemaViolation)]
    [InlineData("occurrence", ErrorCodes.SchemaViolation)]
    [InlineData("existing-conflict", ErrorCodes.ViewpointNameConflict)]
    [InlineData("folder-conflict", ErrorCodes.ViewpointNameConflict)]
    [InlineData("batch-conflict", ErrorCodes.ViewpointNameConflict)]
    public void RenameMany_InvalidLastRowFailsBeforeAnyWrite(string scenario, string code)
    {
        var tree = Tree(3);
        var targets = new List<SavedViewpointsManageTarget> { Target(0, "valid"), Target(1, "other") };
        switch (scenario)
        {
            case "missing": targets[1] = new() { PathOrName = "missing", NewName = "other" }; break;
            case "blank-id": targets[1].ItemId = "  "; targets[1].PathOrName = tree[1].Path; break;
            case "unknown-id": targets[1].ItemId = "unknown"; targets[1].PathOrName = tree[1].Path; break;
            case "mismatch": targets[1].PathOrName = tree[2].Path; break;
            case "duplicate": targets[1] = new() { PathOrName = tree[0].Name, NewName = "other" }; break;
            case "ambiguous-name": tree[2].Name = tree[1].Name; targets[1].ItemId = null; targets[1].PathOrName = tree[1].Name; break;
            case "ambiguous-path": tree[2].Path = tree[1].Path; targets[1].ItemId = null; targets[1].PathOrName = tree[1].Path; break;
            case "folder": tree[1].Type = "FolderItem"; break;
            case "animation": tree[1].Type = "SavedViewpointAnimation"; break;
            case "non-leaf": tree[1].ChildCount = 1; break;
            case "null": targets[1] = null; break;
            case "empty-source": targets[1].ItemId = null; break;
            case "occurrence": targets[1].Occurrence = 1; break;
            case "existing-conflict": targets[1].NewName = tree[2].Name.ToUpperInvariant(); break;
            case "folder-conflict": tree[2].Type = "FolderItem"; targets[1].NewName = tree[2].Name; break;
            case "batch-conflict": targets[1].NewName = "VALID"; break;
        }
        var writes = 0;
        var error = Assert.Throws<SavedViewpointRenameManyException>(() =>
            SavedViewpointRenameManyPlanner.Build(tree, targets).Apply((_, _) => writes++, _ => { }, () => { }, () => { }));
        Assert.Equal(code, error.Code);
        Assert.Equal(0, writes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t")]
    [InlineData("line\nname")]
    [InlineData("nul\0name")]
    [InlineData("del\u007fname")]
    public void RenameMany_InvalidNamesAreRejected(string name)
    {
        var error = Assert.Throws<SavedViewpointRenameManyException>(() => SavedViewpointRenameManyPlanner.Build(Tree(1), new[] { Target(0, name) }));
        Assert.Equal(ErrorCodes.SchemaViolation, error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5001)]
    public void RenameMany_RejectsOutOfRangeBatches(int count)
    {
        Assert.Throws<SavedViewpointRenameManyException>(() => SavedViewpointRenameManyPlanner.Build(Tree(count),
            Enumerable.Range(0, count).Select(i => Target(i, $"New {i}")).ToList()));
        Assert.Throws<SavedViewpointRenameManyException>(() => SavedViewpointRenameManyPlanner.Build(Tree(1), null));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void RenameMany_SwapsCyclesUnchangedAndCaseOnlyRowsAreSafe(int cycle)
    {
        var tree = Tree(cycle + 2);
        var targets = Enumerable.Range(0, cycle).Select(i => Target(i, $"View {(i + 1) % cycle}")).ToList();
        targets.Add(Target(cycle, tree[cycle].Name));
        targets.Add(Target(cycle + 1, tree[cycle + 1].Name.ToUpperInvariant()));
        var plan = SavedViewpointRenameManyPlanner.Build(tree, targets);
        var response = plan.CreateResponse(false);
        Assert.Equal(cycle + 1, response.PlannedRenameCount);
        Assert.Equal(1, response.UnchangedItemCount);
        var live = tree.Select(t => t.Name).ToArray();
        var writes = new List<int>();
        plan.Apply((i, n) => { live[i] = n; writes.Add(i); }, original =>
            Assert.Equal(original ? tree.Select(t => t.Name) : targets.Select(t => t.NewName), live), () => { }, () => { });
        Assert.DoesNotContain(cycle, writes);
    }

    [Fact]
    public void RenameMany_AllUnchangedPerformsNoEdits()
    {
        var plan = SavedViewpointRenameManyPlanner.Build(Tree(1), new[] { Target(0, "View 0") });
        Assert.Equal(0, plan.CreateResponse(true).PlannedRenameCount);
        plan.Apply((_, _) => Assert.Fail("Unchanged names must not be edited"), _ => { }, () => { }, () => { });
    }

    [Fact]
    public void RenameMany_LiteralSlashNamesAndDuplicateFolderPathsKeepIdentity()
    {
        var tree = Tree(2);
        tree[0].Name = "A/B\\C";
        tree[0].Path = "Folder/A/B\\C";
        tree[1].ItemId = "sv:0001.0000"; // Distinct parent with the same printed path.
        var targets = new[]
        {
            new SavedViewpointsManageTarget { ItemId = tree[0].ItemId, PathOrName = tree[0].Path, NewName = "  New/A\\B  " },
            new SavedViewpointsManageTarget { PathOrName = tree[1].Name, NewName = "  New/A\\B  " },
        };
        var plan = SavedViewpointRenameManyPlanner.Build(tree, targets);
        Assert.Equal("Folder/  New/A\\B  ", plan.Entries[0].Result.NewPath);
        Assert.Equal(tree[0].Path, plan.Entries[0].Result.Path);
        targets[0].ItemId = null;
        targets[0].PathOrName = tree[0].Name;
        Assert.Equal(0, SavedViewpointRenameManyPlanner.Build(tree, targets).Entries[0].SourceIndex);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RenameMany_WriteFailureRestoresAllAttemptsInReverseEvenIfThrowingWriteMutated(bool mutateBeforeThrow)
    {
        var tree = Tree(3);
        var plan = SavedViewpointRenameManyPlanner.Build(tree, new[] { Target(0, "A"), Target(1, "B"), Target(2, "C") });
        var live = tree.Select(t => t.Name).ToArray();
        var calls = new List<(int, string)>();
        var commits = 0;
        var error = Assert.Throws<SavedViewpointRenameManyException>(() => plan.Apply((i, n) =>
        {
            calls.Add((i, n));
            if (calls.Count == 2)
            {
                if (mutateBeforeThrow) live[i] = n;
                throw new InvalidOperationException("injected write failure");
            }
            live[i] = n;
        }, original => { Assert.True(original); Assert.Equal(tree.Select(t => t.Name), live); }, () => commits++, () => { }));
        Assert.Equal(new[] { (0, "A"), (1, "B"), (1, "View 1"), (0, "View 0") }, calls);
        Assert.Equal(1, commits);
        Assert.Equal(ErrorCodes.CommandFailed, error.Code);
        Assert.Contains("Original names restored and verified", error.Message);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RenameMany_CancellationRecoversAndCommits(int cancelAtCheck)
    {
        var plan = SavedViewpointRenameManyPlanner.Build(Tree(2), new[] { Target(0, "A"), Target(1, "B") });
        var live = new[] { "View 0", "View 1" };
        var checks = 0;
        var commits = 0;
        var error = Assert.Throws<SavedViewpointRenameManyException>(() => plan.Apply((i, n) => live[i] = n,
            original => Assert.Equal(original ? new[] { "View 0", "View 1" } : new[] { "A", "B" }, live),
            () => commits++, () => { if (++checks == cancelAtCheck) throw new OperationCanceledException(); }));
        Assert.Equal(new[] { "View 0", "View 1" }, live);
        Assert.Equal(ErrorCodes.OperationCancelled, error.Code);
        Assert.Equal(1, commits);
    }

    [Fact]
    public void RenameMany_VerificationFailureTriggersRecovery()
    {
        var live = "View 0";
        var commits = 0;
        var plan = SavedViewpointRenameManyPlanner.Build(Tree(1), new[] { Target(0, "A") });
        var error = Assert.Throws<SavedViewpointRenameManyException>(() => plan.Apply((_, n) => live = n, original =>
        {
            if (!original) throw new InvalidOperationException("verification failed");
            Assert.Equal("View 0", live);
        }, () => commits++, () => { }));
        Assert.Contains("verification failed", error.Message);
        Assert.Equal(1, commits);
    }

    [Fact]
    public void RenameMany_IncompleteRecoveryContinuesAndSurfacesVerificationAndCommitErrors()
    {
        var plan = SavedViewpointRenameManyPlanner.Build(Tree(2), new[] { Target(0, "A"), Target(1, "B") });
        var writes = new List<int>();
        var commits = 0;
        var error = Assert.Throws<SavedViewpointRenameManyException>(() => plan.Apply((i, _) =>
        {
            writes.Add(i);
            if (writes.Count == 2) throw new InvalidOperationException("write failure");
            if (writes.Count == 3) throw new InvalidOperationException("restore failure");
        }, _ => throw new InvalidOperationException("recovery verification failure"),
            () => { commits++; throw new InvalidOperationException("recovery commit failure"); }, () => { }));
        Assert.Equal(new[] { 0, 1, 1, 0 }, writes);
        Assert.Equal(1, commits);
        Assert.Contains("Recovery incomplete", error.Message);
        Assert.Contains("restore failure", error.Message);
        Assert.Contains("recovery verification failure", error.Message);
        Assert.Contains("recovery commit failure", error.Message);
        Assert.Contains("No automatic rollback guarantee", error.Message);
    }

    [Fact]
    public void RenameMany_PrimaryCommitErrorIsSurfacedEvenAfterSuccessfulRecovery()
    {
        var live = "View 0";
        var commits = 0;
        var plan = SavedViewpointRenameManyPlanner.Build(Tree(1), new[] { Target(0, "A") });
        var error = Assert.Throws<SavedViewpointRenameManyException>(() => plan.Apply((_, n) => live = n,
            original => Assert.Equal(original ? "View 0" : "A", live),
            () => { if (++commits == 1) throw new InvalidOperationException("primary commit failure"); }, () => { }));
        Assert.Equal(2, commits);
        Assert.Equal("View 0", live);
        Assert.Contains("Commit failed: primary commit failure", error.Message);
    }

    [Fact]
    public void RenameMany_ContractsRoundTripNewFields()
    {
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var request = new SavedViewpointsManageRequest { Operation = "rename_many", Items = new() { Target(0, "New/A") } };
        var parsed = JsonSerializer.Deserialize<SavedViewpointsManageRequest>(JsonSerializer.Serialize(request, options), options);
        Assert.Equal("New/A", parsed.Items[0].NewName);
        Assert.Null(parsed.Apply);
        var response = SavedViewpointRenameManyPlanner.Build(Tree(1), parsed.Items).CreateResponse(false);
        var result = JsonSerializer.Deserialize<SavedViewpointsManageResponse>(JsonSerializer.Serialize(response, options), options);
        Assert.Equal(1, result.PlannedRenameCount);
        Assert.Equal(0, result.UnchangedItemCount);
        Assert.Equal("Folder/View 0", result.Items[0].Path);
        Assert.Equal("Folder/New/A", result.Items[0].NewPath);
    }

    [Fact]
    public void RenameMany_NativeIntegrationUsesOneTransactionAndNoCopiesMovesOrActivation()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services",
            "DocumentCommandService.Viewpoints.Management.cs"));
        var start = source.IndexOf("private static SavedViewpointsManageResponse ManageRenameMany(", StringComparison.Ordinal);
        var end = source.IndexOf("private static SavedViewpointsManageResponse ManageMove(", start, StringComparison.Ordinal);
        var body = source[start..end];
        Assert.Equal(1, body.Split("BeginTransaction(").Length - 1);
        Assert.Contains("saved.EditDisplayName(nodes[index].Item, name)", body);
        Assert.Contains("HostRequestDeadline.Current?.ShouldStop", body);
        Assert.Contains("!item.Equals(expected[i].Item)", body);
        Assert.DoesNotContain("CreateCopy", body);
        Assert.DoesNotContain("ReplaceWithCopy", body);
        Assert.DoesNotContain(".Move(", body);
        Assert.DoesNotContain("CurrentViewpoint", body);
        Assert.DoesNotContain("IndexOf(child)", body);
    }
}
