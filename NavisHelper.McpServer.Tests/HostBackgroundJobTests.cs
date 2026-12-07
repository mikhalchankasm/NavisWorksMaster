using System.Reflection;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #508 slice a (Port clash run, 2026-11-17): clash_tests_export on 1 334 tests took 570 s on the host and
// the MCP call timed out before the reply, so the result was lost although the host finished. With
// background=true the MCP server owns the host call, returns an operationId at once, and
// background_job_status reports the state and, when done, the tool's own response. The store is
// server code, so it is tested directly.
public sealed class HostBackgroundJobTests
{
    [Fact]
    public async Task AJobRunsAfterTheCallReturnsAndKeepsItsResult()
    {
        var store = new HostBackgroundJobStore();
        var gate = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);

        var started = store.Start("clash_tests_export", _ => gate.Task);
        Assert.StartsWith("job-", started.OperationId, StringComparison.Ordinal);
        Assert.Equal(HostBackgroundJobStates.Running, started.State);

        var running = store.Get(started.OperationId);
        Assert.True(running.Found);
        Assert.Equal("clash_tests_export", running.Command);
        Assert.Equal(HostBackgroundJobStates.Running, running.State);
        Assert.Null(running.Result);
        Assert.Null(running.CompletedAtUtc);

        var stillRunning = await store.WaitAsync(started.OperationId, TimeSpan.FromMilliseconds(50));
        Assert.Equal(HostBackgroundJobStates.Running, stillRunning.State);

        var result = new ClashTestsExportResponse { OutputWritten = true };
        gate.SetResult(result);
        var done = await store.WaitAsync(started.OperationId, TimeSpan.FromSeconds(10));
        Assert.Equal(HostBackgroundJobStates.Succeeded, done.State);
        Assert.Same(result, done.Result);
        Assert.NotNull(done.CompletedAtUtc);
        Assert.Null(done.ErrorCode);
    }

    [Fact]
    public async Task AFailedJobKeepsTheHostErrorCode()
    {
        var store = new HostBackgroundJobStore();
        var timedOut = store.Start("clash_tests_export", _ => Task.FromException<object>(new HostCallException(ErrorCodes.RequestTimeout, "late")));
        var crashed = store.Start("clash_tests_export", _ => Task.FromException<object>(new InvalidOperationException("boom")));

        var first = await store.WaitAsync(timedOut.OperationId, TimeSpan.FromSeconds(10));
        Assert.Equal(HostBackgroundJobStates.Failed, first.State);
        Assert.Equal(ErrorCodes.RequestTimeout, first.ErrorCode);
        Assert.Contains("late", first.ErrorMessage, StringComparison.Ordinal);
        Assert.Null(first.Result);

        var second = await store.WaitAsync(crashed.OperationId, TimeSpan.FromSeconds(10));
        Assert.Equal(HostBackgroundJobStates.Failed, second.State);
        Assert.Equal(ErrorCodes.CommandFailed, second.ErrorCode);
    }

    [Fact]
    public async Task UnknownAndEvictedJobsAreNotFound()
    {
        var store = new HostBackgroundJobStore();
        Assert.False(store.Get("job-missing").Found);

        // Only a finished job gives up its slot, so each job finishes before the next starts.
        var ids = new List<string>();
        for (var i = 0; i <= HostBackgroundJobStore.Capacity; i++)
        {
            var id = store.Start("clash_tests_export", _ => Task.FromResult<object>(new object())).OperationId;
            await store.WaitAsync(id, TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            ids.Add(id);
        }

        Assert.Equal(32, HostBackgroundJobStore.Capacity);
        Assert.False(store.Get(ids[0]).Found);
        Assert.True(store.Get(ids[^1]).Found);
    }

    [Fact]
    public async Task ARunningJobIsNeverEvictedAndAFullStoreRefusesWithHostBusy()
    {
        var store = new HostBackgroundJobStore();
        var gates = new List<TaskCompletionSource<object>>();
        var ids = new List<string>();
        for (var i = 0; i < HostBackgroundJobStore.Capacity; i++)
        {
            var gate = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            gates.Add(gate);
            ids.Add(store.Start("clash_tests_export", _ => gate.Task).OperationId);
        }

        var refused = Assert.Throws<HostCallException>(() => store.Start("clash_tests_export", _ => Task.FromResult<object>(null)));
        Assert.Equal(ErrorCodes.HostBusy, refused.ErrorCode);
        Assert.All(ids, id => Assert.Equal(HostBackgroundJobStates.Running, store.Get(id).State));

        gates[5].SetResult(new object());
        await store.WaitAsync(ids[5], TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var next = store.Start("clash_tests_export", _ => Task.FromResult<object>(null));

        Assert.True(store.Get(next.OperationId).Found);
        Assert.False(store.Get(ids[5]).Found);
        Assert.True(store.Get(ids[0]).Found);
        foreach (var gate in gates)
            gate.TrySetResult(null);
    }

    // Codex review: with every slot running, a waiter's job finishes and the next start evicts
    // it, the only finished job. The waiter must still get the result it waited for. The test
    // holds the store's lock so the eviction lands before the waiter can look the job up again:
    // the last job's gate completes inline, so its RunAsync re-enters the lock on this thread.
    [Fact]
    public async Task AWaiterKeepsTheResultOfAJobEvictedRightAfterItFinished()
    {
        var store = new HostBackgroundJobStore();
        var gates = new List<TaskCompletionSource<object>>();
        var ids = new List<string>();
        for (var i = 0; i < HostBackgroundJobStore.Capacity - 1; i++)
        {
            var gate = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            gates.Add(gate);
            ids.Add(store.Start("clash_tests_export", _ => gate.Task).OperationId);
        }

        var inlineGate = new TaskCompletionSource<object>();
        var last = store.Start("clash_tests_export", _ => inlineGate.Task).OperationId;
        // A signal from the delegate precedes RunAsync's await registration and races SetResult.
        // Wait for that registration so completing the gate runs RunAsync inline under the lock.
        var continuationField = typeof(Task).GetField("m_continuationObject", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.NotNull(continuationField);
        Assert.True(SpinWait.SpinUntil(() => continuationField.GetValue(inlineGate.Task) != null, TimeSpan.FromSeconds(10)),
            "RunAsync did not register its continuation on the gate.");
        var waiter = store.WaitAsync(last, TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        var storeLock = typeof(HostBackgroundJobStore).GetField("_gate", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(store)!;
        var result = new ClashTestsExportResponse { OutputWritten = true };
        Monitor.Enter(storeLock);
        try
        {
            inlineGate.SetResult(result);
            Assert.Equal(HostBackgroundJobStates.Succeeded, store.Get(last).State);
            store.Start("clash_tests_export", _ => Task.FromResult<object>(null));
            Assert.False(store.Get(last).Found);
        }
        finally
        {
            Monitor.Exit(storeLock);
        }

        var done = await waiter;
        Assert.True(done.Found);
        Assert.Equal(HostBackgroundJobStates.Succeeded, done.State);
        Assert.Same(result, done.Result);
        foreach (var gate in gates)
            gate.TrySetResult(null);
    }

    [Fact]
    public async Task WaitingForAJobStopsWhenTheCallerCancels()
    {
        var store = new HostBackgroundJobStore();
        var gate = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = store.Start("clash_tests_export", _ => gate.Task);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var tool = new NavisworksBackgroundJobTools(store);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => tool.BackgroundJobStatus(started.OperationId, 55, cancellation.Token));
        gate.SetResult(null);
    }

    [Fact]
    public void TheExportToolAndTheStatusToolAreWired()
    {
        var export = typeof(NavisworksClashTransferTools).GetMethod(nameof(NavisworksClashTransferTools.ClashTestsExport))!;
        var background = export.GetParameters().Single(parameter => parameter.Name == "background");
        Assert.Equal(typeof(bool), background.ParameterType);
        Assert.Equal(false, background.DefaultValue);
        Assert.NotNull(typeof(ClashTestsExportResponse).GetProperty("BackgroundOperationId"));

        var status = typeof(NavisworksClashTransferTools).Assembly.GetTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            .Single(method => method.Name == "BackgroundJobStatus");
        Assert.NotNull(status.GetCustomAttribute<McpServerToolAttribute>());
        Assert.Equal(new[] { "operationId", "waitSeconds" },
            status.GetParameters().Select(parameter => parameter.Name).Where(name => name is "operationId" or "waitSeconds"));
    }
}
