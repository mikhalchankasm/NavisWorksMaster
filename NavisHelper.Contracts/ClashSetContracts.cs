using System;
using System.Collections.Generic;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public sealed class SelectionSetReference
    {
        public string ItemId { get; set; }
        public string Path { get; set; }
        public string Name { get; set; }
        public int? Occurrence { get; set; }
        public string RootName { get; set; }
        public string SourceFile { get; set; }
        public string ChildName { get; set; }
        public string ModelPath { get; set; }
    }

    public sealed class ClashSetPair
    {
        public SelectionSetReference A { get; set; }
        public SelectionSetReference B { get; set; }
        public string Name { get; set; }
        public string TestType { get; set; }
        public double? ToleranceMm { get; set; }
        public ClashNativeIgnoreRules IgnoreRules { get; set; }
        public bool? ASelfIntersect { get; set; }
        public bool? BSelfIntersect { get; set; }
    }

    public sealed class ClashTestsFromSetsRequest
    {
        public bool? Apply { get; set; }
        public List<ClashSetPair> Pairs { get; set; } = new List<ClashSetPair>();
        public string PlanPath { get; set; }
        public string TestType { get; set; }
        public double? ToleranceMm { get; set; }
        public string PairNameTemplate { get; set; }
        public List<string> PrimitiveTypesA { get; set; }
        public List<string> PrimitiveTypesB { get; set; }
        public int? PairNameStartIndex { get; set; }
        public bool? OverwriteExisting { get; set; }
        public bool? RunAfterCreate { get; set; }
        public int? Limit { get; set; }
        public int? RunBatchSize { get; set; }
        public int? PerTestTimeoutSeconds { get; set; }
        public ClashNativeIgnoreRules IgnoreRules { get; set; }
        public bool? ContinueOnError { get; set; }
    }

    public sealed class ClashNativeIgnoreRules
    {
        public bool? SameFile { get; set; }
    }

    public sealed class ClashTestsFromSetsResponse
    {
        public bool Applied { get; set; }
        public string SideBinding { get; set; }
        public int InputPairCount { get; set; }
        public int PlannedTestCount { get; set; }
        public int CreatedTestCount { get; set; }
        public int ReplacedTestCount { get; set; }
        public int ConflictTestCount { get; set; }
        public int SkippedTestCount { get; set; }
        public int RolledBackTestCount { get; set; }
        public bool RunAfterCreate { get; set; }
        public string RunOperationId { get; set; }
        public string PairNameTemplate { get; set; }
        public int PairNameStartIndex { get; set; }
        public double? ToleranceMm { get; set; }
        public string TestType { get; set; }
        public bool IgnoreSameFile { get; set; }
        public int IgnoreSameFileVerifiedTestCount { get; set; }
        public string Message { get; set; }
        public List<ClashSetTestPlanItem> Tests { get; set; } = new List<ClashSetTestPlanItem>();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class ClashSetTestPlanItem
    {
        public int PairIndex { get; set; }
        public string TestName { get; set; }
        public string AItemId { get; set; }
        public string AName { get; set; }
        public string APath { get; set; }
        public string AType { get; set; }
        public string BItemId { get; set; }
        public string BName { get; set; }
        public string BPath { get; set; }
        public string BType { get; set; }
        public int SelectionAItemCount { get; set; }
        public int SelectionBItemCount { get; set; }
        public string SideBinding { get; set; }
        public double? ToleranceMm { get; set; }
        public string TestType { get; set; }
        public bool ASelfIntersect { get; set; }
        public bool BSelfIntersect { get; set; }
        public bool Applied { get; set; }
        public bool Replaced { get; set; }
        public bool RolledBack { get; set; }
        public string TestHandle { get; set; }
        public string Status { get; set; }
        public string ErrorMessage { get; set; }
    }

    public sealed class ClashRunBatchRequest
    {
        public int? CheckpointEveryNTests { get; set; }
        public string RecoverCheckpointId { get; set; }
        public bool? Apply { get; set; }
        public List<string> TestNames { get; set; } = new List<string>();
        public List<string> TestHandles { get; set; } = new List<string>();
        public string NamePrefix { get; set; }
        public int? FirstN { get; set; }
        public int? BatchSize { get; set; }
        public bool? AutoContinue { get; set; }
        public int? PerTestTimeoutSeconds { get; set; }
    }

    public sealed class ClashRunResumeRequest
    {
        public string OperationId { get; set; }
        public bool? Apply { get; set; }
        public int? BatchSize { get; set; }
    }

    public static class ClashBatchRunRules
    {
        public const int MaxBatchSize = 50000;

        public static double? EstimateRemainingSeconds(ClashRunBatchResponse run)
        {
            if (run.State == "completed" && run.RemainingTestCount == 0)
                return 0;
            if (!run.IsRunning || run.CancelRequested || run.ProcessedTestCount <= 0 ||
                run.RemainingTestCount <= 0 || run.TestsTruncated)
                return null;

            // Per-test time excludes pauses between batches. Charge at most one
            // average test against the current test, even if it is unusually long.
            var spent = run.Tests.Where(t => t.Status == "completed" || t.Status == "failed")
                .Sum(t => (double)t.ElapsedMs);
            if (spent <= 0)
                return null;
            var mean = spent / run.ProcessedTestCount;
            var credit = Math.Min(mean, Math.Max(0L, run.CurrentTestElapsedMs));
            var remaining = mean * run.RemainingTestCount - credit;
            return remaining > 0 ? (double?)(remaining / 1000.0) : null;
        }

        public static int ClampBatchSize(int? requested, int defaultValue = 10)
        {
            var raw = requested.GetValueOrDefault(defaultValue);
            if (raw <= 0)
                raw = defaultValue;
            return Math.Max(1, Math.Min(MaxBatchSize, raw));
        }

        public static bool ShouldPauseAfterBatch(bool autoContinue, int batchProcessed, int batchSize)
        {
            return !autoContinue && batchProcessed >= Math.Max(1, batchSize);
        }

        /// <summary>Marks a requested name whose every matching test an earlier request already claimed.</summary>
        public const int RedundantRunTarget = -2;

        /// <summary>
        /// Maps each requested test name to a distinct position in the document's test list:
        /// the first case-insensitive match that an earlier request has not claimed. Two requests for
        /// a duplicated name therefore claim both tests, not the first one twice. A name with no test
        /// gives -1; a name whose tests are all claimed gives <see cref="RedundantRunTarget"/>, and the
        /// caller drops that request so it cannot run an already queued test again.
        /// </summary>
        public static int[] MatchRunTargets(IList<string> availableNames, IList<string> requestedNames)
        {
            var requestedCount = requestedNames == null ? 0 : requestedNames.Count;
            var availableCount = availableNames == null ? 0 : availableNames.Count;
            var result = new int[requestedCount];
            var claimed = new HashSet<int>();
            for (var requestIndex = 0; requestIndex < requestedCount; requestIndex++)
            {
                result[requestIndex] = -1;
                var wanted = requestedNames[requestIndex];
                for (var position = 0; position < availableCount; position++)
                {
                    if (!string.Equals(availableNames[position], wanted, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (claimed.Contains(position))
                    {
                        result[requestIndex] = RedundantRunTarget;
                        continue;
                    }
                    claimed.Add(position);
                    result[requestIndex] = position;
                    break;
                }
            }
            return result;
        }

        /// <summary>
        /// Finds the test a run row was started for. A recorded Guid decides alone when it matches one
        /// test or none: a deleted test fails its row instead of running a namesake. Without a Guid, or
        /// when several tests share it, the position recorded at start wins while it still holds the
        /// same name, and only then the first test with the name. Returns -1 when nothing matches.
        /// </summary>
        public static int ResolveRunTarget(
            IList<Guid> availableGuids,
            IList<string> availableNames,
            Guid wantedGuid,
            int startPosition,
            string wantedName)
        {
            var count = availableNames == null ? 0 : availableNames.Count;
            if (wantedGuid != Guid.Empty && availableGuids != null)
            {
                var match = -1;
                var matchCount = 0;
                for (var position = 0; position < availableGuids.Count && position < count; position++)
                {
                    if (availableGuids[position] != wantedGuid)
                        continue;
                    match = position;
                    matchCount++;
                }
                if (matchCount == 1)
                    return match;
                if (matchCount == 0)
                    return -1;
            }
            if (startPosition >= 0 && startPosition < count &&
                string.Equals(availableNames[startPosition], wantedName, StringComparison.OrdinalIgnoreCase))
                return startPosition;
            for (var position = 0; position < count; position++)
            {
                if (string.Equals(availableNames[position], wantedName, StringComparison.OrdinalIgnoreCase))
                    return position;
            }
            return -1;
        }

        /// <summary>
        /// Picks the operation ids to drop so that one more operation fits under
        /// <paramref name="maximumRetained"/>. Running operations are never dropped; finished ones go
        /// first, oldest first, then paused ones, oldest first, so abandoned paused runs cannot pin the map.
        /// </summary>
        public static List<string> SelectOperationsToPrune(IList<ClashRunRetentionCandidate> operations, int maximumRetained)
        {
            var result = new List<string>();
            var limit = Math.Max(1, maximumRetained);
            if (operations == null || operations.Count < limit)
                return result;
            var excess = operations.Count - limit + 1;
            var ordered = operations
                .Where(item => item != null && !string.Equals(item.State, "running", StringComparison.OrdinalIgnoreCase))
                .OrderBy(item => string.Equals(item.State, "paused", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(item => item.UpdatedAtUtc);
            foreach (var item in ordered)
            {
                if (result.Count >= excess)
                    break;
                result.Add(item.Id);
            }
            return result;
        }

        public static string BuildActiveJobsSaveWarning(IList<ActiveHostJobInfo> activeJobs)
        {
            if (activeJobs == null || activeJobs.Count == 0)
                return null;

            var parts = new List<string>(activeJobs.Count);
            foreach (var job in activeJobs)
            {
                if (job == null)
                    continue;
                var detail = string.IsNullOrWhiteSpace(job.Kind) ? "background_job" : job.Kind;
                if (!string.IsNullOrWhiteSpace(job.OperationId))
                    detail += " (" + job.OperationId + ", " + (job.State ?? "running");
                else
                    detail += " (" + (job.State ?? "running");
                if (job.TotalCount > 0)
                    detail += ", " + job.CompletedCount + "/" + job.TotalCount + ", remaining " + job.RemainingCount;
                detail += ")";
                parts.Add(detail);
            }

            if (parts.Count == 0)
                return null;

            return "Background host job(s) are active during save: " + string.Join("; ", parts)
                + ". Wait for completion or check host_status.activeJobs before saving if you need final results persisted.";
        }
    }

    public sealed class ClashRunStatusRequest
    {
        public string OperationId { get; set; }
        public int? WaitSeconds { get; set; }
        public bool? WaitForCompletion { get; set; }
    }

    public sealed class CancelClashRunRequest
    {
        public string OperationId { get; set; }
    }

    public sealed class ClashRunBatchResponse
    {
        public string CheckpointId { get; set; }
        public string CheckpointFile { get; set; }
        public int? CheckpointEveryNTests { get; set; }
        public int? CheckpointProcessedCount { get; set; }
        public bool Applied { get; set; }
        public string OperationId { get; set; }
        public string State { get; set; }
        public bool IsRunning { get; set; }
        public bool CancelRequested { get; set; }
        public bool CancelAccepted { get; set; }
        public int TotalTestCount { get; set; }
        public int ProcessedTestCount { get; set; }
        public int SucceededTestCount { get; set; }
        public int FailedTestCount { get; set; }
        public int TimedOutTestCount { get; set; }
        public int RemainingTestCount { get; set; }
        public int BatchSize { get; set; }
        public bool AutoContinue { get; set; }
        public int BatchProcessedCount { get; set; }
        public int PerTestTimeoutSeconds { get; set; }
        public string CurrentTestName { get; set; }
        public long CurrentTestElapsedMs { get; set; }
        public DateTime? StartedAtUtc { get; set; }
        public DateTime? UpdatedAtUtc { get; set; }
        public DateTime? CompletedAtUtc { get; set; }
        public long ElapsedMs { get; set; }
        public double ElapsedSeconds => Math.Max(0L, ElapsedMs) / 1000.0;
        public double? EtaSeconds { get; set; }
        public string Message { get; set; }
        public List<ClashRunTestResult> Tests { get; set; } = new List<ClashRunTestResult>();
        public bool TestsTruncated { get; set; }
        public int TotalTestRowCount { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class ClashRunTestResult
    {
        public int Index { get; set; }
        public string TestName { get; set; }
        public string TestHandle { get; set; }
        public string Status { get; set; }
        public long ElapsedMs { get; set; }
        public bool ExceededTimebox { get; set; }
        public string ErrorMessage { get; set; }
    }

    /// <summary>Host-side retention input for <see cref="ClashBatchRunRules.SelectOperationsToPrune"/>; never serialized.</summary>
    public sealed class ClashRunRetentionCandidate
    {
        public string Id { get; set; }
        public string State { get; set; }
        public DateTime UpdatedAtUtc { get; set; }
    }
}
