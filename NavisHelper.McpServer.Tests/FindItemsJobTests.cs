using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class FindItemsJobTests
{
    [Fact]
    public void RulesClampChunkAndScanBounds()
    {
        Assert.Equal(FindItemsJobRules.DefaultChunkMaxItems, FindItemsJobRules.ClampChunkMaxItems(null));
        Assert.Equal(FindItemsJobRules.MinChunkMaxItems, FindItemsJobRules.ClampChunkMaxItems(10));
        Assert.Equal(FindItemsJobRules.MaxChunkMaxItems, FindItemsJobRules.ClampChunkMaxItems(999999));

        Assert.Equal(FindItemsJobRules.DefaultChunkMaxMs, FindItemsJobRules.ClampChunkMaxMs(null));
        Assert.Equal(FindItemsJobRules.MinChunkMaxMs, FindItemsJobRules.ClampChunkMaxMs(1));
        Assert.Equal(FindItemsJobRules.MaxChunkMaxMs, FindItemsJobRules.ClampChunkMaxMs(5000));

        Assert.Equal(FindItemsJobRules.DefaultMaxScannedItems, FindItemsJobRules.ClampMaxScannedItems(null));
        Assert.Equal(1, FindItemsJobRules.ClampMaxScannedItems(-5));
        Assert.Equal(FindItemsJobRules.MaxMaxScannedItems, FindItemsJobRules.ClampMaxScannedItems(99999999));
    }

    [Fact]
    public void StateMachineTracksChunksCompletionAndCancellation()
    {
        var t0 = new DateTime(2026, 11, 29, 20, 0, 0, DateTimeKind.Utc);
        var state = new FindItemsJobState("find-job-1", t0);
        Assert.True(state.IsRunning);
        Assert.Equal(FindItemsJobStates.Running, state.State);

        state.RecordChunk(5000, 12);
        state.RecordChunk(5000, 8);
        var mid = state.BuildStatus(t0.AddMilliseconds(350));
        Assert.True(mid.IsRunning);
        Assert.Equal(10000, mid.ScannedItemCount);
        Assert.Equal(20, mid.MatchedItemCount);
        Assert.Equal(2, mid.ChunksCompleted);
        Assert.Equal(350, mid.ElapsedMs);

        var finalResponse = new FindItemsResponse { MatchedItemCount = 20, ScannedItemCount = 10000 };
        state.MarkCompleted(finalResponse, t0.AddMilliseconds(500));
        Assert.False(state.IsRunning);
        Assert.False(state.RequestCancel(t0.AddMilliseconds(600)));

        var done = state.BuildStatus(t0.AddMilliseconds(900));
        Assert.Equal(FindItemsJobStates.Completed, done.State);
        Assert.Equal(500, done.ElapsedMs);
        Assert.Same(finalResponse, done.Result);
    }

    [Fact]
    public void StateMachineHandlesCancelAndFailure()
    {
        var t0 = new DateTime(2026, 11, 29, 20, 0, 0, DateTimeKind.Utc);
        var state = new FindItemsJobState("find-job-2", t0);
        Assert.True(state.RequestCancel(t0.AddMilliseconds(50)));
        Assert.True(state.CancelRequested);
        Assert.True(state.IsRunning);

        state.MarkCanceled(t0.AddMilliseconds(100));
        Assert.False(state.IsRunning);
        Assert.Equal(FindItemsJobStates.Canceled, state.State);

        var failed = new FindItemsJobState("find-job-3", t0);
        failed.MarkFailed("Document changed", t0.AddMilliseconds(200));
        var snap = failed.BuildStatus(t0.AddMilliseconds(300));
        Assert.Equal(FindItemsJobStates.Failed, snap.State);
        Assert.Equal("Document changed", snap.ErrorMessage);
    }

    [Fact]
    public void StatusAndCancelBypassRequestGateAndStatusDoesNotCountAsLastOperation()
    {
        Assert.Equal(HostRequestGateBypassKind.FindItemsJobStatus,
            HostRequestPolicy.GetRequestGateBypassKind(HostCommandNames.FindItemsStatus));
        Assert.Equal(HostRequestGateBypassKind.CancelFindItemsJob,
            HostRequestPolicy.GetRequestGateBypassKind(HostCommandNames.CancelFindItems));
        Assert.True(HostRequestPolicy.IsOperationStatusPollCommand(HostCommandNames.FindItemsStatus));
        Assert.False(OperationHistoryPolicy.CountsAsLastOperation(HostCommandNames.FindItemsStatus));
        Assert.True(OperationHistoryPolicy.CountsAsLastOperation(HostCommandNames.CancelFindItems));
        Assert.False(HostCommandEffects.RequiresApproval(HostCommandNames.StartFindItems));
        Assert.False(HostCommandEffects.RequiresApproval(HostCommandNames.FindItemsStatus));
        Assert.False(HostCommandEffects.RequiresApproval(HostCommandNames.CancelFindItems));
    }
}
