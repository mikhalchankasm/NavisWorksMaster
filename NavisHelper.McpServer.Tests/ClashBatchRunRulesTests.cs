using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashBatchRunRulesTests
{
    [Fact]
    public void BatchScopeRequiresAnExplicitChoice()
    {
        const string missing = "Choose a scope with testNames, testHandles, namePrefix or runAll=true.";
        const string conflicting = "Use runAll=true without testNames, testHandles, namePrefix or firstN.";
        Assert.Equal(missing, ClashBatchRunRules.GetScopeError(new ClashRunBatchRequest { Apply = true, AutoContinue = true }));
        Assert.Equal(missing, ClashBatchRunRules.GetScopeError(new ClashRunBatchRequest { FirstN = 4, NamePrefix = " " }));
        Assert.Null(ClashBatchRunRules.GetScopeError(new ClashRunBatchRequest { RunAll = true }));
        Assert.Null(ClashBatchRunRules.GetScopeError(new ClashRunBatchRequest { TestNames = new() { "A" }, FirstN = 1 }));
        Assert.Null(ClashBatchRunRules.GetScopeError(new ClashRunBatchRequest { TestHandles = new() { "clash-test:1" } }));
        Assert.Null(ClashBatchRunRules.GetScopeError(new ClashRunBatchRequest { NamePrefix = "Area" }));
        Assert.Equal(conflicting, ClashBatchRunRules.GetScopeError(new ClashRunBatchRequest { RunAll = true, FirstN = 1 }));
        Assert.Equal(conflicting, ClashBatchRunRules.GetScopeError(new ClashRunBatchRequest { RunAll = true, FirstN = 0 }));
        Assert.Equal(conflicting, ClashBatchRunRules.GetScopeError(new ClashRunBatchRequest { RunAll = true, TestNames = new() { "A" } }));
        Assert.Equal(conflicting, ClashBatchRunRules.GetScopeError(new ClashRunBatchRequest { RunAll = true, TestHandles = new() { "clash-test:1" } }));
        Assert.Equal(conflicting, ClashBatchRunRules.GetScopeError(new ClashRunBatchRequest { RunAll = true, NamePrefix = "Area" }));
    }

    [Fact]
    public void ClampBatchSize_AllowsLargeBatchesUpToFiftyThousand()
    {
        Assert.Equal(10, ClashBatchRunRules.ClampBatchSize(null));
        Assert.Equal(10, ClashBatchRunRules.ClampBatchSize(0));
        Assert.Equal(10, ClashBatchRunRules.ClampBatchSize(-5));
        Assert.Equal(500, ClashBatchRunRules.ClampBatchSize(500));
        Assert.Equal(5000, ClashBatchRunRules.ClampBatchSize(5000));
        Assert.Equal(50000, ClashBatchRunRules.ClampBatchSize(50000));
        Assert.Equal(50000, ClashBatchRunRules.ClampBatchSize(250000));
    }

    [Fact]
    public void ShouldPauseAfterBatch_NeverPausesWhenAutoContinueIsEnabled()
    {
        Assert.False(ClashBatchRunRules.ShouldPauseAfterBatch(autoContinue: false, batchProcessed: 9, batchSize: 10));
        Assert.True(ClashBatchRunRules.ShouldPauseAfterBatch(autoContinue: false, batchProcessed: 10, batchSize: 10));
        Assert.False(ClashBatchRunRules.ShouldPauseAfterBatch(autoContinue: true, batchProcessed: 10, batchSize: 10));
        Assert.False(ClashBatchRunRules.ShouldPauseAfterBatch(autoContinue: true, batchProcessed: 5000, batchSize: 10));
    }

    [Fact]
    public void BuildActiveJobsSaveWarning_SummarizesRunningJobsOrReturnsNullWhenIdle()
    {
        Assert.Null(ClashBatchRunRules.BuildActiveJobsSaveWarning(null));
        Assert.Null(ClashBatchRunRules.BuildActiveJobsSaveWarning(Array.Empty<ActiveHostJobInfo>()));

        var warning = ClashBatchRunRules.BuildActiveJobsSaveWarning(new[]
        {
            new ActiveHostJobInfo
            {
                Kind = "clash_run_batch",
                OperationId = "clash-run-abc",
                State = "running",
                CompletedCount = 420,
                TotalCount = 1639,
                RemainingCount = 1219,
            },
        });

        Assert.NotNull(warning);
        Assert.Contains("clash_run_batch", warning, StringComparison.Ordinal);
        Assert.Contains("clash-run-abc", warning, StringComparison.Ordinal);
        Assert.Contains("420/1639", warning, StringComparison.Ordinal);
        Assert.Contains("remaining 1219", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void HostAndToolsWireAutoContinueResumeApplyAndActiveJobs()
    {
        var root = RepositoryPaths.Root;
        var batchService = File.ReadAllText(Path.Combine(root, "NavisHelper", "Agent", "Services", "ClashBatchRunService.cs"));
        var hostDoc = File.ReadAllText(Path.Combine(root, "NavisHelper", "Agent", "Host", "AgentHostService.Document.cs"));
        var router = File.ReadAllText(Path.Combine(root, "NavisHelper", "Agent", "Host", "AgentHostService.CommandRouter.cs"));

        Assert.Contains("ClashBatchRunRules.ClampBatchSize", batchService, StringComparison.Ordinal);
        Assert.Contains("ClashBatchRunRules.ShouldPauseAfterBatch", batchService, StringComparison.Ordinal);
        Assert.Contains("request.Apply == false", batchService, StringComparison.Ordinal);
        Assert.Contains("ActiveJobs = CollectActiveJobs()", hostDoc, StringComparison.Ordinal);
        Assert.Contains("BuildActiveJobsSaveWarning", router, StringComparison.Ordinal);
    }

    [Fact]
    public void MatchRunTargets_ClaimsEachDuplicateNameOnce()
    {
        var available = new[] { "A", "B", "a", "C" };

        var positions = ClashBatchRunRules.MatchRunTargets(available, new[] { "A", "a", "c", "missing", "A" });

        Assert.Equal(new[] { 0, 2, 3, -1, ClashBatchRunRules.RedundantRunTarget }, positions);
        Assert.Equal(
            new[] { 0, ClashBatchRunRules.RedundantRunTarget },
            ClashBatchRunRules.MatchRunTargets(new[] { "Dup" }, new[] { "Dup", "Dup" }));
        Assert.Empty(ClashBatchRunRules.MatchRunTargets(available, null));
        Assert.Equal(new[] { -1 }, ClashBatchRunRules.MatchRunTargets(null, new[] { "A" }));
    }

    [Fact]
    public void ResolveRunTarget_PrefersUniqueGuidThenStartPositionThenFirstName()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var names = new[] { "Dup", "Other", "Dup" };
        var guids = new[] { first, Guid.NewGuid(), second };

        // The second "Dup" row must run the second test, not the first one again.
        Assert.Equal(2, ClashBatchRunRules.ResolveRunTarget(guids, names, second, 2, "Dup"));
        // A rename does not lose the test while its Guid is known.
        Assert.Equal(2, ClashBatchRunRules.ResolveRunTarget(guids, new[] { "Dup", "Other", "Renamed" }, second, 2, "Dup"));

        var noGuids = new[] { Guid.Empty, Guid.Empty, Guid.Empty };
        Assert.Equal(2, ClashBatchRunRules.ResolveRunTarget(noGuids, names, Guid.Empty, 2, "Dup"));
        Assert.Equal(2, ClashBatchRunRules.ResolveRunTarget(new[] { first, first, first }, names, first, 2, "Dup"));
        Assert.Equal(0, ClashBatchRunRules.ResolveRunTarget(noGuids, names, Guid.Empty, 1, "dup"));
        Assert.Equal(0, ClashBatchRunRules.ResolveRunTarget(noGuids, names, Guid.Empty, -1, "Dup"));
        Assert.Equal(-1, ClashBatchRunRules.ResolveRunTarget(noGuids, names, Guid.NewGuid(), 1, "Gone"));
        // The queued second "Dup" was deleted: its row fails instead of running the surviving namesake.
        Assert.Equal(-1, ClashBatchRunRules.ResolveRunTarget(new[] { first }, new[] { "Dup" }, second, 2, "Dup"));
    }

    [Fact]
    public void SelectOperationsToPrune_DropsFinishedFirstThenPausedButNeverRunning()
    {
        var start = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var operations = new List<ClashRunRetentionCandidate>
        {
            new ClashRunRetentionCandidate { Id = "paused-old", State = "paused", UpdatedAtUtc = start },
            new ClashRunRetentionCandidate { Id = "running-old", State = "running", UpdatedAtUtc = start },
            new ClashRunRetentionCandidate { Id = "done-new", State = "completed", UpdatedAtUtc = start.AddHours(2) },
            new ClashRunRetentionCandidate { Id = "paused-new", State = "paused", UpdatedAtUtc = start.AddHours(3) },
        };

        Assert.Empty(ClashBatchRunRules.SelectOperationsToPrune(operations, 5));
        Assert.Equal(new[] { "done-new" }, ClashBatchRunRules.SelectOperationsToPrune(operations, 4));
        Assert.Equal(new[] { "done-new", "paused-old" }, ClashBatchRunRules.SelectOperationsToPrune(operations, 3));
        Assert.Equal(
            new[] { "done-new", "paused-old", "paused-new" },
            ClashBatchRunRules.SelectOperationsToPrune(operations, 1));
    }

    [Fact]
    public void BatchService_RunsRowsByStoredIdentityAndCatchesTheDocumentChangeType()
    {
        var batchService = File.ReadAllText(Path.Combine(
            RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "ClashBatchRunService.cs"));

        Assert.Contains("catch (DocumentChangedException", batchService, StringComparison.Ordinal);
        Assert.DoesNotContain("IndexOf(\"active Navisworks document changed\"", batchService, StringComparison.Ordinal);
        Assert.Contains("ClashBatchRunRules.ResolveRunTarget(", batchService, StringComparison.Ordinal);
        Assert.Contains("ClashBatchRunRules.MatchRunTargets(", batchService, StringComparison.Ordinal);
        Assert.Contains("position == ClashBatchRunRules.RedundantRunTarget", batchService, StringComparison.Ordinal);
        Assert.Contains("ClashBatchRunRules.SelectOperationsToPrune(", batchService, StringComparison.Ordinal);
        Assert.Contains("TestHandle = target.Position < 0 ? null : ClashHandleHelper.BuildTestHandle(", batchService, StringComparison.Ordinal);
    }
}
