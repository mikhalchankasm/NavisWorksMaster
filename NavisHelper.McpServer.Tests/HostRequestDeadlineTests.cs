using System;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class HostRequestDeadlineTests
{
    private sealed class FakeClock
    {
        public long ElapsedMs;

        public long Read()
        {
            return ElapsedMs;
        }
    }

    [Fact]
    public void Remaining_TracksTheInjectedClock()
    {
        var clock = new FakeClock();
        using (HostRequestDeadline.Begin(1000, clock.Read))
        {
            Assert.Equal(1000, HostRequestDeadline.Current.Remaining);
            clock.ElapsedMs = 400;
            Assert.Equal(600, HostRequestDeadline.Current.Remaining);
        }
    }

    [Fact]
    public void Remaining_CountsTimeSpentBeforeBeginOnlyOnce()
    {
        // A 60 s request with a 6 s reserve whose UI callback started 20 s late.
        var clock = new FakeClock { ElapsedMs = 20000 };
        using (HostRequestDeadline.Begin(60000 - 6000, clock.Read))
        {
            Assert.Equal(34000, HostRequestDeadline.Current.Remaining);
        }
    }

    [Fact]
    public void Expired_WhenTheBudgetIsSpent()
    {
        var clock = new FakeClock { ElapsedMs = 1500 };
        using (HostRequestDeadline.Begin(1000, clock.Read))
        {
            Assert.True(HostRequestDeadline.Current.Expired);
            Assert.Equal(0, HostRequestDeadline.Current.Remaining);
        }
    }

    [Fact]
    public void Expired_AtExactlyZeroRemaining()
    {
        var clock = new FakeClock { ElapsedMs = 1000 };
        using (HostRequestDeadline.Begin(1000, clock.Read))
        {
            Assert.True(HostRequestDeadline.Current.Expired);
        }
    }

    [Fact]
    public void NegativeBudget_IsExpiredImmediately()
    {
        using (HostRequestDeadline.Begin(-5000, () => 0))
        {
            Assert.True(HostRequestDeadline.Current.Expired);
            Assert.Equal(0, HostRequestDeadline.Current.Remaining);
        }
    }

    [Fact]
    public void NestedBegin_RestoresThePreviousDeadlineOnDispose()
    {
        var clock = new FakeClock();
        using (HostRequestDeadline.Begin(5000, clock.Read))
        {
            using (HostRequestDeadline.Begin(100, clock.Read))
            {
                Assert.Equal(100, HostRequestDeadline.Current.Remaining);
            }

            Assert.Equal(5000, HostRequestDeadline.Current.Remaining);
        }
    }

    [Fact]
    public void Current_IsNullOutsideAnyScope()
    {
        Assert.Null(HostRequestDeadline.Current);
        using (HostRequestDeadline.Begin(1000, () => 0))
        {
            Assert.NotNull(HostRequestDeadline.Current);
        }
        Assert.Null(HostRequestDeadline.Current);
    }

    [Fact]
    public void Begin_WithoutAClockNeverExpires()
    {
        using (HostRequestDeadline.Begin(1, null))
        {
            Assert.False(HostRequestDeadline.Current.Expired);
            Assert.Equal(1, HostRequestDeadline.Current.Remaining);
        }
    }

    [Fact]
    public void BeginWithCap_TightensBudgetAndPreservesCancellationAndProgress()
    {
        var clock = new FakeClock { ElapsedMs = 500 };
        var tracker = new ActiveOperationTracker();
        using var lease = tracker.Begin("req-1", "find_items", "query=Pump");
        using (HostRequestDeadline.Begin(60000, clock.Read, lease.Token, lease.UpdateProgress))
        using (HostRequestDeadline.BeginWithCap(3000))
        {
            Assert.Equal(3000, HostRequestDeadline.Current.Remaining);
            HostRequestDeadline.Current.ReportProgress(120, 500);
            Assert.Equal(120, tracker.GetSnapshot().ProcessedCount);
            Assert.Equal(500, tracker.GetSnapshot().TotalCount);

            Assert.False(HostRequestDeadline.Current.ShouldStop);
            var cancel = tracker.RequestCancel("req-1", "user_cancelled");
            Assert.True(cancel.HadActiveOperation);
            Assert.True(cancel.CancellationRequested);
            Assert.True(HostRequestDeadline.Current.IsCancelled);
            Assert.True(HostRequestDeadline.Current.ShouldStop);
        }
    }

    [Fact]
    public void ActiveOperationTracker_FormatsBusyMessageAndGuardsMismatchedRequestId()
    {
        var tracker = new ActiveOperationTracker();
        Assert.Null(tracker.GetSnapshot());
        Assert.False(tracker.RequestCancel().HadActiveOperation);

        using (var lease = tracker.Begin("req-42", "measure_min_distance", "sideA=1, sideB=16189"))
        {
            lease.UpdateProgress(400, 16189);
            var busy = tracker.FormatBusyMessage();
            Assert.Contains("measure_min_distance", busy, StringComparison.Ordinal);
            Assert.Contains("req-42", busy, StringComparison.Ordinal);
            Assert.Contains("400/16189", busy, StringComparison.Ordinal);
            Assert.Contains("cancel_current_operation", busy, StringComparison.Ordinal);

            var wrong = tracker.RequestCancel("req-999");
            Assert.True(wrong.HadActiveOperation);
            Assert.False(wrong.CancellationRequested);
            Assert.False(lease.IsCancellationRequested);

            var right = tracker.RequestCancel();
            Assert.True(right.HadActiveOperation);
            Assert.True(right.CancellationRequested);
            Assert.True(lease.IsCancellationRequested);
        }

        Assert.Null(tracker.GetSnapshot());
    }

    [Fact]
    public void CancelCurrentOperation_IsBypassNonPollCommand()
    {
        Assert.Equal(HostRequestGateBypassKind.CancelCurrentOperation, HostRequestPolicy.GetRequestGateBypassKind(HostCommandNames.CancelCurrentOperation));
        Assert.True(HostRequestPolicy.IsRequestGateBypassCommand(HostCommandNames.CancelCurrentOperation));
        Assert.False(HostRequestPolicy.IsOperationStatusPollCommand(HostCommandNames.CancelCurrentOperation));
        Assert.True(OperationHistoryPolicy.CountsAsLastOperation(HostCommandNames.CancelCurrentOperation));
    }
}
