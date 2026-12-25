using System;
using System.Collections.Generic;
using System.IO;

namespace NavisHelper.Agent.Contracts
{
    public sealed class TimelinerListRequest
    {
        public int Offset { get; set; }
        public int Limit { get; set; } = 100;
        public string NameContains { get; set; }
        public string TaskType { get; set; }
        public string Status { get; set; }
        public string IndexPath { get; set; }
        public string ExpectedSha256 { get; set; }
        public bool? Enabled { get; set; }
    }

    public sealed class TimelinerListResponse
    {
        public bool Available { get; set; }
        public string Reason { get; set; }
        public string ScheduleSha256 { get; set; }
        public int TotalTaskCount { get; set; }
        public int MatchedTaskCount { get; set; }
        public int ReturnedTaskCount { get; set; }
        public int Offset { get; set; }
        public int? NextOffset { get; set; }
        public bool HasMore { get; set; }
        public List<TimelinerTaskInfo> Tasks { get; set; } = new List<TimelinerTaskInfo>();
    }

    /// <summary>
    /// Queries in snapshot order. The supplied digest identifies the complete schedule,
    /// independently of filters and paging; this API neither computes nor verifies it.
    /// Invalid requests, stale tokens, oversized rows and cancellation throw, never return partial results.
    /// </summary>
    public static class TimelinerQuery
    {
        // Compact JSON: reserve six bytes for each potentially escaped UTF-16 code unit.
        // Fixed reserves cover property names, punctuation, nulls, booleans and numeric values.
        private const long PageBytes = 1024 * 1024 - 1;
        private const long EnvelopeBytes = 2048;

        public static void ValidateRequest(TimelinerListRequest request)
        {
            CheckDeadline();
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (request.Offset < 0) throw new ArgumentOutOfRangeException(nameof(request.Offset));
            if (request.Limit < 1 || request.Limit > 200)
                throw new ArgumentOutOfRangeException(nameof(request.Limit));
            if (!string.IsNullOrEmpty(request.IndexPath) && !CanonicalPath(request.IndexPath))
                throw new ArgumentException("IndexPath must be a canonical zero-based slash index path.", nameof(request));
            if (!string.IsNullOrEmpty(request.ExpectedSha256)) ValidateDigest(request.ExpectedSha256);
        }

        public static TimelinerListResponse List(TimelinerSnapshot snapshot, TimelinerListRequest request,
            string scheduleSha256)
        {
            CheckDeadline();
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            ValidateRequest(request);

            var response = new TimelinerListResponse { Offset = request.Offset };
            if (!snapshot.Available)
            {
                if (EnvelopeBytes + TextBytes(snapshot.Reason) > PageBytes)
                    throw new InvalidDataException("Timeliner unavailability reason exceeds the page byte limit.");
                response.Reason = snapshot.Reason;
                CheckDeadline();
                return response;
            }
            ValidateDigest(scheduleSha256);
            if (!string.IsNullOrEmpty(request.ExpectedSha256)
                && !string.Equals(request.ExpectedSha256, scheduleSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Timeliner schedule fingerprint is stale.");
            if (snapshot.Tasks == null) throw new ArgumentException("Snapshot task list is null.", nameof(snapshot));

            response.Available = true;
            response.ScheduleSha256 = scheduleSha256;
            response.TotalTaskCount = snapshot.Tasks.Count;
            var bytes = EnvelopeBytes + TextBytes(scheduleSha256);
            var emptyPageBytes = bytes;
            var pageClosed = false;
            foreach (var task in snapshot.Tasks)
            {
                CheckDeadline();
                if (task == null) throw new ArgumentException("Snapshot contains a null task.", nameof(snapshot));
                if (!Matches(task, request)) continue;
                var matchIndex = response.MatchedTaskCount++;
                var onPage = matchIndex >= request.Offset && !pageClosed;
                var rowBytes = RowBytes(task, false);
                if ((onPage ? bytes : emptyPageBytes) + rowBytes > PageBytes)
                    rowBytes = RowBytes(task, true);
                if (emptyPageBytes + rowBytes > PageBytes)
                    throw new InvalidDataException("Timeliner task exceeds the page byte limit.");
                if (!onPage) continue;
                if (bytes + rowBytes > PageBytes)
                {
                    pageClosed = true;
                    continue;
                }
                response.Tasks.Add(Copy(task));
                bytes += rowBytes;
                pageClosed = response.Tasks.Count == request.Limit;
            }
            response.ReturnedTaskCount = response.Tasks.Count;
            response.HasMore = request.Offset < response.MatchedTaskCount
                && response.ReturnedTaskCount < response.MatchedTaskCount - request.Offset;
            if (response.HasMore) response.NextOffset = request.Offset + response.ReturnedTaskCount;
            CheckDeadline();
            return response;
        }

        private static TimelinerTaskInfo Copy(TimelinerTaskInfo task)
        {
            return new TimelinerTaskInfo
            {
                IndexPath = task.IndexPath, ParentIndexPath = task.ParentIndexPath, Depth = task.Depth,
                Name = task.Name, DisplayId = task.DisplayId, SynchronizationId = task.SynchronizationId,
                TaskType = task.TaskType, Status = task.Status, Enabled = task.Enabled,
                PlannedStart = task.PlannedStart, PlannedEnd = task.PlannedEnd,
                ActualStart = task.ActualStart, ActualEnd = task.ActualEnd,
                ProgressPercent = task.ProgressPercent, TotalCost = task.TotalCost
            };
        }

        private static bool Matches(TimelinerTaskInfo task, TimelinerListRequest request)
        {
            return (string.IsNullOrEmpty(request.NameContains)
                    || (task.Name != null && task.Name.IndexOf(request.NameContains, StringComparison.OrdinalIgnoreCase) >= 0))
                && (string.IsNullOrEmpty(request.TaskType) || string.Equals(task.TaskType, request.TaskType, StringComparison.Ordinal))
                && (string.IsNullOrEmpty(request.Status) || string.Equals(task.Status, request.Status, StringComparison.Ordinal))
                && (string.IsNullOrEmpty(request.IndexPath) || string.Equals(task.IndexPath, request.IndexPath, StringComparison.Ordinal))
                && (!request.Enabled.HasValue || task.Enabled == request.Enabled.Value);
        }

        private static bool CanonicalPath(string path)
        {
            var segmentStart = 0;
            var value = 0;
            for (var i = 0; i < path.Length; i++)
            {
                CheckDeadline();
                var c = path[i];
                if (c == '/')
                {
                    if (i == segmentStart) return false;
                    segmentStart = i + 1;
                    value = 0;
                    continue;
                }
                if (c < '0' || c > '9' || (i > segmentStart && path[segmentStart] == '0')) return false;
                var digit = c - '0';
                if (value > (int.MaxValue - digit) / 10) return false;
                value = value * 10 + digit;
            }
            return segmentStart < path.Length;
        }

        private static void ValidateDigest(string digest)
        {
            if (digest == null || digest.Length != 64)
                throw new ArgumentException("Schedule fingerprint must be a SHA-256 hex string.", nameof(digest));
            foreach (var c in digest)
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                    throw new ArgumentException("Schedule fingerprint must be a SHA-256 hex string.", nameof(digest));
        }

        private static long RowBytes(TimelinerTaskInfo task, bool scan)
        {
            if (!Finite(task.ProgressPercent) || !Finite(task.TotalCost))
                throw new InvalidDataException("Timeliner numeric value is not finite.");
            return 1024 + TextBytes(task.IndexPath, scan) + TextBytes(task.ParentIndexPath, scan) + TextBytes(task.Name, scan)
                + TextBytes(task.DisplayId, scan) + TextBytes(task.SynchronizationId, scan) + TextBytes(task.TaskType, scan)
                + TextBytes(task.Status, scan) + TextBytes(task.PlannedStart, scan) + TextBytes(task.PlannedEnd, scan)
                + TextBytes(task.ActualStart, scan) + TextBytes(task.ActualEnd, scan);
        }

        private static bool Finite(double? value)
        {
            return !value.HasValue || (!double.IsNaN(value.Value) && !double.IsInfinity(value.Value));
        }

        private static long TextBytes(string text, bool scan = true)
        {
            if (text == null) return 4;
            // Refine the bound for the whole row only when it might otherwise be rejected.
            if (!scan) return 2 + 6L * text.Length;
            long bytes = 2;
            for (var i = 0; i < text.Length; i++)
            {
                if ((i & 4095) == 0) CheckDeadline();
                var c = text[i];
                // Plain printable ASCII is one byte in both JSON serializers.
                // Budget for HTML-sensitive characters and non-ASCII escapes as well.
                var plain = c >= ' ' && c <= '~' && c != '"' && c != '\\' && c != '/'
                    && c != '&' && c != '\'' && c != '<' && c != '>' && c != '+' && c != '`';
                bytes += plain ? 1 : 6;
                if (bytes > PageBytes) break;
            }
            return bytes;
        }

        private static void CheckDeadline()
        {
            if (HostRequestDeadline.Current?.ShouldStop == true) throw new OperationCanceledException();
        }
    }
}
