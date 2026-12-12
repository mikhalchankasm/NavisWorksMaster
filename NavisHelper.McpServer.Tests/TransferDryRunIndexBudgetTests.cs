using System.IO;
using System.Text.RegularExpressions;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #656: a transfer dry-run into a large target spent about nine minutes building the target
// item index on the UI thread. The dry-run index is now capped, and an index that ran out
// answers not_evaluated instead of guessing from the part it saw.
public sealed class TransferDryRunIndexBudgetTests
{
    [Fact]
    public void NotEvaluatedIndex_AnswersNotEvaluatedEvenForAnExactGuid()
    {
        var index = TransferItemIndex<string>.CreateNotEvaluated();
        index.Add(new TransferItemCandidate<string>
        {
            InstanceGuid = "11111111-1111-1111-1111-111111111111",
            Path = "Model/PipeA",
            Name = "PipeA",
            Item = "pipe",
        });

        var res = index.Resolve(new TransferModelItemRef
        {
            InstanceGuid = "11111111-1111-1111-1111-111111111111",
            Path = "Model/PipeA",
            Name = "PipeA",
        });

        Assert.False(index.IsEvaluated);
        Assert.False(res.Matched);
        Assert.Null(res.MatchedItem);
        Assert.Equal(TransferItemMatchKinds.NotEvaluated, res.MatchKind);
        Assert.True(new TransferItemIndex<string>().IsEvaluated);
    }

    [Fact]
    public void MatchStats_CountNotEvaluatedApartFromNotFound()
    {
        var stats = new TransferItemMatchStats();
        stats.Record(TransferItemMatchKinds.NotEvaluated);
        stats.Record(TransferItemMatchKinds.NotEvaluated);
        stats.Record(TransferItemMatchKinds.NotFound);

        Assert.Equal(2, stats.NotEvaluatedCount);
        Assert.Equal(1, stats.NotFoundCount);
    }

    [Fact]
    public void Budget_FitsTheSixtySecondAcceptanceWithRoomForTheExport()
    {
        Assert.InRange(TransferItemIndexBudget.DryRunBudgetMs, 1000, 20000);
        Assert.InRange(TransferItemIndexBudget.DeadlineCheckInterval, 1, 256);
        Assert.True(TransferItemIndexBudget.SkipMemoMs >= 60000);
    }

    [Fact]
    public void SkipMemo_SkipsAMatchingDocumentUntilItExpires()
    {
        var memo = new TransferItemIndexSkipMemo<string>();
        Assert.False(memo.ShouldSkip(_ => true, 0));

        memo.Remember("big.nwf|models-a", 1000);
        Assert.True(memo.ShouldSkip(id => id == "big.nwf|models-a", 2000));
        Assert.False(memo.ShouldSkip(id => id == "big.nwf|models-b", 2000));
        Assert.True(memo.ShouldSkip(_ => true, 1000 + TransferItemIndexBudget.SkipMemoMs - 1));
        Assert.False(memo.ShouldSkip(_ => true, 1000 + TransferItemIndexBudget.SkipMemoMs));
        // Expiry forgets the document, so an earlier clock reading no longer skips either.
        Assert.False(memo.ShouldSkip(_ => true, 1000));
    }

    [Fact]
    public void SkippedWarning_StatesTheBudgetWhatWasSkippedAndTheWayOut()
    {
        var ranOut = TransferItemIndexBudget.DryRunSkippedWarning(4096);
        Assert.Contains("15 s", ranOut);
        Assert.Contains("4096 item(s)", ranOut);
        Assert.Contains("not_evaluated", ranOut);
        Assert.Contains("apply=true", ranOut);

        var remembered = TransferItemIndexBudget.DryRunSkippedWarning(-1);
        Assert.Contains("earlier dry-run", remembered);
        Assert.Contains("not_evaluated", remembered);
    }

    // The builder tells its own cap from the request deadline by asking the outer deadline:
    // only an expired cap degrades to not_evaluated, an expired request still times out.
    [Fact]
    public void DryRunCap_ExpiresWhileTheOuterRequestStillHasTime()
    {
        long now = 0;
        using (HostRequestDeadline.Begin(600000, () => now))
        {
            var outer = HostRequestDeadline.Current;
            using (HostRequestDeadline.BeginWithCap(TransferItemIndexBudget.DryRunBudgetMs))
            {
                now = TransferItemIndexBudget.DryRunBudgetMs;
                Assert.True(HostRequestDeadline.Current.ShouldStop);
                Assert.False(outer.ShouldStop);
            }
            Assert.Same(outer, HostRequestDeadline.Current);
        }
    }

    // The walk itself runs inside Navisworks, so L0 can only check its wiring.
    [Fact]
    public void ImportServices_BuildTheTargetIndexThroughTheDryRunBudget()
    {
        var servicesRoot = Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services");
        var viewpoints = File.ReadAllText(Path.Combine(servicesRoot, "SavedViewpointTransferService.cs"));
        var sets = File.ReadAllText(Path.Combine(servicesRoot, "SelectionSetTransferService.cs"));
        var clash = File.ReadAllText(Path.Combine(servicesRoot, "ClashTestTransferSnapshotService.cs"));

        const string budgeted = "BuildTargetItemIndex(document, apply, response.Warnings";
        Assert.Contains(budgeted + ", OverrideReferences(nodes))", viewpoints);
        Assert.Contains(budgeted + ")", sets);
        Assert.Contains(budgeted + ",", clash);
        Assert.DoesNotContain("BuildTargetItemIndex(document)", sets);
        Assert.DoesNotContain("BuildTargetItemIndex(document)", clash);
        // Inside the viewpoint service the unbudgeted overload serves only the apply branch.
        Assert.Single(Regex.Matches(viewpoints, @"BuildTargetItemIndex\(document\);"));
        Assert.Matches(@"if \(apply\)\s*return ExactIndex\(document, references\) \?\? BuildTargetItemIndex\(document\);", viewpoints);
        Assert.Matches(@"BeginWithCap\(TransferItemIndexBudget.DryRunBudgetMs\)\)\s*\{\s*var exact = ExactIndex\(document, references\);", viewpoints);

        Assert.Contains("HostRequestDeadline.BeginWithCap(TransferItemIndexBudget.DryRunBudgetMs)", viewpoints);
        Assert.Matches(
            @"catch \(AgentCommandException ex\) when \(\s*ex\.ErrorCode == ErrorCodes\.RequestTimeout && " +
            @"\(outer == null \|\| !outer\.ShouldStop\)\)",
            viewpoints);
        // The memo matches by the existing document identity (Document object, file, model GUIDs).
        Assert.Contains("DryRunIndexSkipMemo.ShouldSkip(id => id.Matches(document)", viewpoints);
        Assert.Contains("ClashIsolationDocumentIdentity.Capture(document)", viewpoints);
        // The deadline is checked per popped item and per queued child, so a wide parent is bounded too.
        Assert.Equal(
            2,
            Regex.Matches(viewpoints, @"if \(\+\+steps % TransferItemIndexBudget\.DeadlineCheckInterval == 0\)").Count);
        Assert.DoesNotContain("(visited & 1023)", viewpoints);
    }
}
