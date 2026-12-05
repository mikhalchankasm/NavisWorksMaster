using System;
using System.Threading;

namespace NavisHelper.Agent.Contracts
{
    /// <summary>
    /// The remaining time budget and cooperative cancellation signal of the current host
    /// request, so a handler that can stop early knows when to stop instead of overrunning
    /// the client's timeout or running after cancellation.
    /// </summary>
    public sealed class HostRequestDeadline
    {
        private readonly long _budgetMs;
        private readonly Func<long> _elapsedMs;
        private readonly CancellationToken _cancellationToken;
        private readonly Action<int, int> _onProgress;

        [ThreadStatic]
        private static HostRequestDeadline _current;

        public static HostRequestDeadline Current
        {
            get { return _current; }
        }

        private HostRequestDeadline(
            long budgetMs,
            Func<long> elapsedMs,
            CancellationToken cancellationToken,
            Action<int, int> onProgress)
        {
            _budgetMs = budgetMs;
            _elapsedMs = elapsedMs ?? (delegate { return 0L; });
            _cancellationToken = cancellationToken;
            _onProgress = onProgress;
        }

        public long Remaining
        {
            get { return Math.Max(0, _budgetMs - _elapsedMs()); }
        }

        public bool Expired
        {
            get { return Remaining <= 0; }
        }

        public bool IsCancelled
        {
            get { return _cancellationToken.IsCancellationRequested; }
        }

        public bool ShouldStop
        {
            get { return Expired || IsCancelled; }
        }

        public void ReportProgress(int processed, int total = 0)
        {
            var callback = _onProgress;
            if (callback != null)
                callback(processed, total);
        }

        /// <param name="budgetMs">The deadline on the <paramref name="elapsedMs"/> clock:
        /// the handler has run out when that clock reaches it.</param>
        /// <param name="elapsedMs">The clock, in milliseconds since its own origin.</param>
        public static IDisposable Begin(
            long budgetMs,
            Func<long> elapsedMs,
            CancellationToken cancellationToken = default(CancellationToken),
            Action<int, int> onProgress = null)
        {
            var previous = _current;
            _current = new HostRequestDeadline(budgetMs, elapsedMs, cancellationToken, onProgress);
            return new Scope(previous);
        }

        /// <summary>
        /// Tightens the current deadline (or creates a standalone one if none is active)
        /// to at most <paramref name="maxDurationMs"/> from now while preserving any
        /// active cancellation token and progress reporter.
        /// </summary>
        public static IDisposable BeginWithCap(long maxDurationMs)
        {
            if (maxDurationMs <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxDurationMs));

            var previous = _current;
            if (previous != null)
            {
                var elapsedNow = previous._elapsedMs();
                var cappedBudget = Math.Min(previous._budgetMs, elapsedNow + maxDurationMs);
                _current = new HostRequestDeadline(cappedBudget, previous._elapsedMs, previous._cancellationToken, previous._onProgress);
            }
            else
            {
                var started = System.Diagnostics.Stopwatch.StartNew();
                _current = new HostRequestDeadline(maxDurationMs, () => started.ElapsedMilliseconds, CancellationToken.None, null);
            }

            return new Scope(previous);
        }

        private sealed class Scope : IDisposable
        {
            private HostRequestDeadline _previous;
            private bool _disposed;

            public Scope(HostRequestDeadline previous)
            {
                _previous = previous;
            }

            public void Dispose()
            {
                // Restore only once: a repeated Dispose must not reset _current and clobber an outer scope.
                if (_disposed)
                    return;
                _disposed = true;
                _current = _previous;
                _previous = null;
            }
        }
    }
}
