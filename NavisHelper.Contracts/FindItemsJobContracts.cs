using System;
using System.Collections.Generic;
using System.Globalization;

namespace NavisHelper.Agent.Contracts
{
    public static class FindItemsJobStates
    {
        public const string Running = "running";
        public const string Completed = "completed";
        public const string Failed = "failed";
        public const string Canceled = "canceled";
    }

    public sealed class StartFindItemsJobRequest
    {
        public FindItemsRequest Search { get; set; } = new FindItemsRequest();
        public int? ChunkMaxItems { get; set; }
        public int? ChunkMaxMs { get; set; }
        public int? MaxScannedItems { get; set; }
    }

    public sealed class FindItemsJobStatusRequest
    {
        public string OperationId { get; set; }
    }

    public sealed class CancelFindItemsJobRequest
    {
        public string OperationId { get; set; }
    }

    public sealed class FindItemsJobStatusResponse
    {
        public string OperationId { get; set; }
        public string InstanceId { get; set; }
        public string State { get; set; }
        public bool IsRunning { get; set; }
        public bool CancelRequested { get; set; }
        public int ScannedItemCount { get; set; }
        public int MatchedItemCount { get; set; }
        public int ChunksCompleted { get; set; }
        public long ElapsedMs { get; set; }
        public string ErrorMessage { get; set; }
        public string Message { get; set; }
        public FindItemsResponse Result { get; set; }
    }

    public static class FindItemsJobRules
    {
        public const int DefaultChunkMaxItems = 5000;
        public const int MinChunkMaxItems = 100;
        public const int MaxChunkMaxItems = 50000;

        public const int DefaultChunkMaxMs = 150;
        public const int MinChunkMaxMs = 20;
        public const int MaxChunkMaxMs = 1000;

        public const int DefaultMaxScannedItems = 5000000;
        public const int MaxMaxScannedItems = 20000000;

        public static int ClampChunkMaxItems(int? value)
        {
            var v = value.GetValueOrDefault(DefaultChunkMaxItems);
            if (v < MinChunkMaxItems) return MinChunkMaxItems;
            return v > MaxChunkMaxItems ? MaxChunkMaxItems : v;
        }

        public static int ClampChunkMaxMs(int? value)
        {
            var v = value.GetValueOrDefault(DefaultChunkMaxMs);
            if (v < MinChunkMaxMs) return MinChunkMaxMs;
            return v > MaxChunkMaxMs ? MaxChunkMaxMs : v;
        }

        public static int ClampMaxScannedItems(int? value)
        {
            var v = value.GetValueOrDefault(DefaultMaxScannedItems);
            if (v < 1) return 1;
            return v > MaxMaxScannedItems ? MaxMaxScannedItems : v;
        }
    }

    /// <summary>
    /// Pure-C# state tracker for a background chunked <c>find_items</c> job (#555).
    /// </summary>
    public sealed class FindItemsJobState
    {
        private readonly DateTime _startedUtc;
        private DateTime? _finishedUtc;

        public FindItemsJobState(string operationId, DateTime startedUtc)
        {
            if (string.IsNullOrWhiteSpace(operationId))
                throw new ArgumentException("operationId is required.", nameof(operationId));
            OperationId = operationId.Trim();
            _startedUtc = startedUtc;
            State = FindItemsJobStates.Running;
        }

        public string OperationId { get; private set; }
        public string State { get; private set; }
        public bool CancelRequested { get; private set; }
        public int ScannedItemCount { get; private set; }
        public int MatchedItemCount { get; private set; }
        public int ChunksCompleted { get; private set; }
        public string ErrorMessage { get; private set; }
        public FindItemsResponse Result { get; private set; }

        public bool IsRunning
        {
            get { return string.Equals(State, FindItemsJobStates.Running, StringComparison.Ordinal); }
        }

        public void RecordChunk(int scannedDelta, int matchedDelta)
        {
            if (!IsRunning)
                return;
            ScannedItemCount += Math.Max(0, scannedDelta);
            MatchedItemCount += Math.Max(0, matchedDelta);
            ChunksCompleted++;
        }

        public bool RequestCancel(DateTime nowUtc)
        {
            if (!IsRunning)
                return false;
            CancelRequested = true;
            return true;
        }

        public void MarkCanceled(DateTime nowUtc)
        {
            if (!IsRunning)
                return;
            CancelRequested = true;
            State = FindItemsJobStates.Canceled;
            _finishedUtc = nowUtc;
        }

        public void MarkCompleted(FindItemsResponse result, DateTime nowUtc)
        {
            if (!IsRunning)
                return;
            Result = result;
            State = FindItemsJobStates.Completed;
            _finishedUtc = nowUtc;
        }

        public void MarkFailed(string errorMessage, DateTime nowUtc)
        {
            if (!IsRunning)
                return;
            ErrorMessage = errorMessage ?? "Background find_items job failed.";
            State = FindItemsJobStates.Failed;
            _finishedUtc = nowUtc;
        }

        public FindItemsJobStatusResponse BuildStatus(DateTime nowUtc)
        {
            var end = _finishedUtc ?? nowUtc;
            var elapsed = Math.Max(0L, (long)(end - _startedUtc).TotalMilliseconds);
            return new FindItemsJobStatusResponse
            {
                OperationId = OperationId,
                State = State,
                IsRunning = IsRunning,
                CancelRequested = CancelRequested,
                ScannedItemCount = ScannedItemCount,
                MatchedItemCount = MatchedItemCount,
                ChunksCompleted = ChunksCompleted,
                ElapsedMs = elapsed,
                ErrorMessage = ErrorMessage,
                Result = Result,
            };
        }
    }
}
