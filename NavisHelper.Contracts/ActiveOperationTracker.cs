using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace NavisHelper.Agent.Contracts
{
    /// <summary>
    /// Thread-safe tracker for the currently executing foreground (request-gate) operation
    /// on the Navisworks UI thread. Read and cancelled from background pipe threads without
    /// waiting on the request gate so <c>host_status</c>, <c>host_busy</c>, and
    /// <c>cancel_current_operation</c> always report live progress and can signal cancellation.
    /// </summary>
    public sealed class ActiveOperationTracker
    {
        private readonly object _sync = new object();
        private ActiveOperationLease _current;

        public ActiveOperationLease Begin(string requestId, string command, string summary)
        {
            var lease = new ActiveOperationLease(this, requestId, command, summary);
            lock (_sync)
            {
                _current = lease;
            }
            return lease;
        }

        internal void End(ActiveOperationLease lease)
        {
            lock (_sync)
            {
                if (ReferenceEquals(_current, lease))
                    _current = null;
            }
        }

        public ActiveForegroundOperationInfo GetSnapshot()
        {
            lock (_sync)
            {
                return _current == null ? null : _current.ToSnapshot();
            }
        }

        public CancelCurrentOperationResponse RequestCancel(string expectedRequestId = null, string reason = null)
        {
            ActiveOperationLease current;
            lock (_sync)
            {
                current = _current;
            }

            if (current == null)
            {
                return new CancelCurrentOperationResponse
                {
                    HadActiveOperation = false,
                    CancellationRequested = false,
                    Message = "No foreground operation is currently running.",
                };
            }

            if (!string.IsNullOrWhiteSpace(expectedRequestId) &&
                !string.Equals(current.RequestId, expectedRequestId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                var mismatched = current.ToSnapshot();
                return new CancelCurrentOperationResponse
                {
                    HadActiveOperation = true,
                    CancellationRequested = false,
                    Command = mismatched.Command,
                    RequestId = mismatched.RequestId,
                    ElapsedMs = mismatched.ElapsedMs,
                    ProcessedCount = mismatched.ProcessedCount,
                    TotalCount = mismatched.TotalCount,
                    Message = "Active operation is '" + mismatched.Command + "' (" + mismatched.RequestId + "), which does not match requested requestId '" + expectedRequestId.Trim() + "'; nothing cancelled.",
                };
            }

            current.RequestCancel(string.IsNullOrWhiteSpace(reason) ? "cancel_current_operation" : reason.Trim());
            var snapshot = current.ToSnapshot();
            return new CancelCurrentOperationResponse
            {
                HadActiveOperation = true,
                CancellationRequested = true,
                Command = snapshot.Command,
                RequestId = snapshot.RequestId,
                ElapsedMs = snapshot.ElapsedMs,
                ProcessedCount = snapshot.ProcessedCount,
                TotalCount = snapshot.TotalCount,
                Message = "Cancellation requested for '" + snapshot.Command + "' (" + snapshot.RequestId + ", elapsed " +
                          snapshot.ElapsedMs.ToString(CultureInfo.InvariantCulture) + " ms). Cooperative loops will stop at the next checkpoint.",
            };
        }

        public string FormatBusyMessage()
        {
            var snapshot = GetSnapshot();
            if (snapshot == null)
                return "AgentHost is already processing another request.";

            var elapsedSec = (snapshot.ElapsedMs / 1000.0).ToString("0.0", CultureInfo.InvariantCulture);
            var message = "AgentHost is busy executing '" + snapshot.Command + "'" +
                          " (request_id=" + snapshot.RequestId +
                          ", elapsed=" + elapsedSec + "s" +
                          ", started_utc=" + snapshot.StartedAtUtc.ToString("O", CultureInfo.InvariantCulture);
            if (snapshot.ProcessedCount > 0 || snapshot.TotalCount > 0)
            {
                message += ", progress=" + snapshot.ProcessedCount.ToString(CultureInfo.InvariantCulture) +
                           (snapshot.TotalCount > 0 ? "/" + snapshot.TotalCount.ToString(CultureInfo.InvariantCulture) : string.Empty);
            }
            if (snapshot.CancellationRequested)
                message += ", cancellation_requested=true";
            if (!string.IsNullOrWhiteSpace(snapshot.Summary))
                message += ", " + snapshot.Summary;
            message += "). Call host_status to inspect progress or cancel_current_operation to request cancellation.";
            return message;
        }
    }

    public sealed class ActiveOperationLease : IDisposable
    {
        private readonly ActiveOperationTracker _tracker;
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private int _processedCount;
        private int _totalCount;
        private volatile int _cancelRequested;
        private volatile string _cancelReason = string.Empty;
        private int _disposed;

        internal ActiveOperationLease(ActiveOperationTracker tracker, string requestId, string command, string summary)
        {
            _tracker = tracker;
            RequestId = requestId ?? string.Empty;
            Command = command ?? string.Empty;
            Summary = TruncateSummary(summary);
            StartedAtUtc = DateTime.UtcNow;
        }

        public string RequestId { get; }
        public string Command { get; }
        public string Summary { get; }
        public DateTime StartedAtUtc { get; }

        public CancellationToken Token
        {
            get { return _cts.Token; }
        }

        public bool IsCancellationRequested
        {
            get { return _cancelRequested != 0 || _cts.IsCancellationRequested; }
        }

        public void UpdateProgress(int processed, int total)
        {
            Volatile.Write(ref _processedCount, processed < 0 ? 0 : processed);
            if (total >= 0)
                Volatile.Write(ref _totalCount, total);
        }

        public void RequestCancel(string reason = null)
        {
            if (Interlocked.Exchange(ref _cancelRequested, 1) == 0)
            {
                _cancelReason = reason ?? string.Empty;
                try
                {
                    if (Volatile.Read(ref _disposed) == 0)
                        _cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        public ActiveForegroundOperationInfo ToSnapshot()
        {
            return new ActiveForegroundOperationInfo
            {
                Command = Command,
                RequestId = RequestId,
                Summary = Summary,
                StartedAtUtc = StartedAtUtc,
                ElapsedMs = _stopwatch.ElapsedMilliseconds,
                ProcessedCount = Volatile.Read(ref _processedCount),
                TotalCount = Volatile.Read(ref _totalCount),
                CancellationRequested = IsCancellationRequested,
                CancellationReason = _cancelReason,
            };
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            _stopwatch.Stop();
            _tracker.End(this);
            _cts.Dispose();
        }

        private static string TruncateSummary(string summary)
        {
            if (string.IsNullOrWhiteSpace(summary))
                return string.Empty;
            var trimmed = summary.Trim();
            return trimmed.Length <= 180 ? trimmed : trimmed.Substring(0, 177) + "...";
        }
    }
}
