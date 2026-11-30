using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashBatchRunRulesTests
{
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
}
