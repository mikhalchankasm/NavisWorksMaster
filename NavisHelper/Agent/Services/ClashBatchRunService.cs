using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using NavisHelper.Agent.Contracts;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    internal sealed class ClashBatchRunService
    {
        private readonly object _sync = new object();
        private readonly Dictionary<string, Operation> _operations = new Dictionary<string, Operation>(StringComparer.OrdinalIgnoreCase);
        private readonly Action<Action> _postToUi;
        private const int MaximumRetainedOperations = 128;

        public ClashBatchRunService(Action<Action> postToUi)
        {
            _postToUi = postToUi ?? throw new ArgumentNullException(nameof(postToUi));
        }

        public ClashRunBatchResponse Start(Document document, ClashRunBatchRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            request = request ?? new ClashRunBatchRequest();
            var tests = ClashApiCompat.GetClashTests(document.GetClash()).ToList();
            var interval = request.CheckpointEveryNTests.GetValueOrDefault();
            var recover = !string.IsNullOrEmpty(request.RecoverCheckpointId);
            if (interval < 0 || interval > 50000)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "checkpointEveryNTests must be 0-50000.");
            if (recover && (request.Apply == true || interval != 0 || request.FirstN.HasValue ||
                request.AutoContinue == true || request.BatchSize.GetValueOrDefault(10) != 10 || request.PerTestTimeoutSeconds.GetValueOrDefault(300) != 300 ||
                request.TestNames?.Count > 0 || request.TestHandles?.Count > 0 || !string.IsNullOrEmpty(request.NamePrefix)))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "Recovery is preview-only. Omit scope, execution options and checkpoint interval.");
            ClashRunCheckpoint checkpoint = null;
            if (recover || interval > 0)
            {
                if (document.IsModified)
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "Use a saved, unmodified document for checkpoint start or recovery.");
                try
                {
                    var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if (string.IsNullOrWhiteSpace(local)) throw new InvalidOperationException("Local application data is unavailable.");
                    checkpoint = new ClashRunCheckpoint(System.IO.Path.Combine(local, "NavisHelper", "Mcp", "checkpoints"), interval, document.FileName,
                        document.Models.Cast<Model>().Select(m => ClashRunCheckpoint.ModelIdentity(document.FileName, m.Guid, m.FileName)),
                        tests.Select(t => SafeGuid(t).ToString("N") + t.DisplayName).ToList());
                    if (recover) return checkpoint.Read(request.RecoverCheckpointId);
                }
                catch (Exception ex) { throw new AgentCommandException(ErrorCodes.CommandFailed, "Checkpoint unavailable. " + ex.Message); }
            }
            var selected = ResolveTests(tests, request);
            if (request.FirstN.HasValue)
                selected = selected.Take(Math.Max(0, request.FirstN.Value)).ToList();
            if (selected.Count == 0)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "No Clash Detective tests matched the requested run scope.");

            var batchSize = ClashBatchRunRules.ClampBatchSize(request.BatchSize, 10);
            var autoContinue = request.AutoContinue == true;
            var timeout = Math.Max(1, Math.Min(86400, request.PerTestTimeoutSeconds.GetValueOrDefault(300)));
            if (request.Apply != true)
            {
                return new ClashRunBatchResponse
                {
                    Applied = false,
                    State = "planned",
                    CheckpointEveryNTests = checkpoint?.Interval,
                    TotalTestCount = selected.Count,
                    RemainingTestCount = selected.Count,
                    BatchSize = batchSize,
                    AutoContinue = autoContinue,
                    PerTestTimeoutSeconds = timeout,
                    Message = "Dry-run only. Pass apply=true to start the asynchronous clash run.",
                    Tests = selected.Select((test, index) => new ClashRunTestResult
                    {
                        Index = index + 1,
                        TestName = test.DisplayName,
                        TestHandle = ClashHandleHelper.BuildTestHandle(tests.IndexOf(test) + 1),
                        Status = "pending",
                    }).ToList(),
                };
            }
            var targets = selected.Select(test => new RunTarget
            {
                Name = test.DisplayName,
                Position = tests.IndexOf(test),
                TestGuid = SafeGuid(test),
            }).ToList();
            return StartTargets(targets, batchSize, timeout, document, autoContinue, checkpoint);
        }

        public ClashRunBatchResponse StartNames(IEnumerable<string> names, int batchSize, int timeoutSeconds, Document document = null, bool autoContinue = false)
        {
            document = document ?? Autodesk.Navisworks.Api.Application.ActiveDocument;
            var requested = (names ?? Enumerable.Empty<string>())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .ToList();
            var clash = document == null ? null : document.GetClash();
            var tests = clash == null ? new List<ClashTest>() : ClashApiCompat.GetClashTests(clash).ToList();
            var positions = ClashBatchRunRules.MatchRunTargets(tests.Select(test => test.DisplayName).ToList(), requested);
            var targets = new List<RunTarget>(requested.Count);
            for (var index = 0; index < requested.Count; index++)
            {
                var position = positions[index];
                if (position == ClashBatchRunRules.RedundantRunTarget)
                    continue;
                targets.Add(new RunTarget
                {
                    Name = requested[index],
                    Position = position,
                    TestGuid = position < 0 ? Guid.Empty : SafeGuid(tests[position]),
                });
            }
            return StartTargets(targets, batchSize, timeoutSeconds, document, autoContinue);
        }

        private ClashRunBatchResponse StartTargets(IList<RunTarget> targets, int batchSize, int timeoutSeconds, Document document,
            bool autoContinue, ClashRunCheckpoint checkpoint = null)
        {
            var operation = new Operation
            {
                Id = "clash-run-" + Guid.NewGuid().ToString("N"),
                State = "running",
                BatchSize = ClashBatchRunRules.ClampBatchSize(batchSize, 10),
                AutoContinue = autoContinue,
                TimeoutSeconds = Math.Max(1, Math.Min(86400, timeoutSeconds <= 0 ? 300 : timeoutSeconds)),
                StartedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow,
                DocumentKey = BuildDocumentKey(document),
                Checkpoint = checkpoint,
            };
            var index = 0;
            foreach (var target in targets)
            {
                var row = new ClashRunTestResult
                {
                    Index = ++index,
                    TestName = target.Name,
                    TestHandle = target.Position < 0 ? null : ClashHandleHelper.BuildTestHandle(target.Position + 1),
                    Status = "pending",
                };
                operation.Tests.Add(row);
                operation.Targets[row.Index] = target;
            }
            if (operation.Tests.Count == 0)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "No created tests are available for runAfterCreate.");
            if (checkpoint != null)
            {
                try { checkpoint.Save(Snapshot(operation)); }
                catch (Exception ex) { throw new AgentCommandException(ErrorCodes.CommandFailed, "Cannot initialize checkpoint. No tests started. " + ex.Message); }
            }
            lock (_sync)
            {
                PruneOperations();
                _operations[operation.Id] = operation;
            }
            Schedule(operation);
            return Snapshot(operation);
        }

        public ClashRunBatchResponse Resume(ClashRunResumeRequest request)
        {
            var operation = Get(request == null ? null : request.OperationId);
            if (request != null && request.Apply == false)
            {
                lock (_sync)
                {
                    if (operation.State != "paused")
                        throw new AgentCommandException(ErrorCodes.SchemaViolation, "Only a paused clash run can be resumed.");
                }
                var preview = Snapshot(operation);
                preview.Applied = false;
                if (request.BatchSize.HasValue)
                    preview.BatchSize = ClashBatchRunRules.ClampBatchSize(request.BatchSize, preview.BatchSize);
                preview.Message = "Dry-run only. Pass apply=true (or omit apply) to resume the paused clash run.";
                return preview;
            }
            lock (_sync)
            {
                if (operation.State != "paused")
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "Only a paused clash run can be resumed.");
                if (request.BatchSize.HasValue)
                    operation.BatchSize = ClashBatchRunRules.ClampBatchSize(request.BatchSize, operation.BatchSize);
                operation.BatchProcessed = 0;
                operation.State = "running";
                operation.UpdatedAtUtc = DateTime.UtcNow;
            }
            Schedule(operation);
            return Snapshot(operation);
        }

        public List<ActiveHostJobInfo> GetActiveJobs()
        {
            var now = DateTime.UtcNow;
            lock (_sync)
            {
                var jobs = new List<ActiveHostJobInfo>();
                foreach (var op in _operations.Values)
                {
                    if (op.State != "running" && op.State != "paused")
                        continue;
                    var completed = op.Tests.Count(test => test.Status == "completed" || test.Status == "failed");
                    jobs.Add(new ActiveHostJobInfo
                    {
                        Kind = "clash_run_batch",
                        OperationId = op.Id,
                        State = op.State,
                        CompletedCount = completed,
                        TotalCount = op.Tests.Count,
                        RemainingCount = Math.Max(0, op.Tests.Count - completed),
                        ElapsedMs = Math.Max(0L, (long)(now - op.StartedAtUtc).TotalMilliseconds),
                        CurrentItem = op.Current,
                    });
                }
                return jobs;
            }
        }

        public ClashRunBatchResponse Status(ClashRunStatusRequest request)
        {
            return Snapshot(Get(request == null ? null : request.OperationId));
        }

        public ClashRunBatchResponse Cancel(CancelClashRunRequest request)
        {
            var operation = Get(request == null ? null : request.OperationId);
            lock (_sync)
            {
                operation.CancelRequested = true;
                operation.UpdatedAtUtc = DateTime.UtcNow;
                if (operation.State == "paused")
                    Complete(operation, "cancelled");
            }
            var response = Snapshot(operation);
            response.CancelAccepted = true;
            response.Message = response.IsRunning
                ? "Cancellation requested. The current synchronous Navisworks test cannot be interrupted; cancellation takes effect before the next test."
                : "Clash run cancelled.";
            return response;
        }

        /// <summary>
        /// Host shutdown: flags every running or paused run as cancelled. A paused run finishes at once; a
        /// running one finishes at its already posted next step, which checks the flag before it touches
        /// the document. Never waits for the test in progress.
        /// </summary>
        public void CancelAllForShutdown(string reason)
        {
            lock (_sync)
            {
                foreach (var operation in _operations.Values)
                {
                    if (operation.State != "running" && operation.State != "paused")
                        continue;
                    operation.CancelRequested = true;
                    if (!string.IsNullOrWhiteSpace(reason) && !operation.Warnings.Contains(reason))
                        operation.Warnings.Add(reason);
                    if (operation.State == "paused")
                        Complete(operation, "cancelled");
                    else
                        operation.UpdatedAtUtc = DateTime.UtcNow;
                }
            }
        }

        private void ProcessNext(string id)
        {
            var operation = Get(id);
            ClashRunTestResult row;
            RunTarget target;
            lock (_sync)
            {
                if (operation.CancelRequested)
                {
                    Complete(operation, "cancelled");
                    return;
                }
                row = operation.Tests.FirstOrDefault(test => test.Status == "pending");
                if (row == null)
                {
                    Complete(operation, "completed");
                    return;
                }
                if (ClashBatchRunRules.ShouldPauseAfterBatch(operation.AutoContinue, operation.BatchProcessed, operation.BatchSize))
                {
                    operation.State = "paused";
                    operation.UpdatedAtUtc = DateTime.UtcNow;
                    SaveProgress(operation);
                    return;
                }
                if (!operation.Targets.TryGetValue(row.Index, out target))
                    target = new RunTarget { Name = row.TestName, Position = -1, TestGuid = Guid.Empty };
                row.Status = "running";
                operation.Current = row.TestName;
                operation.CurrentStartedAtUtc = DateTime.UtcNow;
                operation.UpdatedAtUtc = DateTime.UtcNow;
            }

            var stopwatch = Stopwatch.StartNew();
            var finalStatus = "completed";
            string finalError = null;
            var documentChanged = false;
            var runWarnings = new List<string>();
            try
            {
                var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
                if (!string.Equals(BuildDocumentKey(document), operation.DocumentKey, StringComparison.Ordinal))
                    throw new DocumentChangedException("The active Navisworks document changed; the clash run was stopped without touching the new document.");
                var clash = document == null ? null : document.GetClash();
                var test = clash == null ? null : FindRunTarget(ClashApiCompat.GetClashTests(clash).ToList(), target);
                if (test == null)
                    throw new InvalidOperationException("Clash test is no longer available.");
                ClashRunPreservationService.RunTestPreservingReviewState(clash.TestsData, test, runWarnings);
            }
            catch (DocumentChangedException ex)
            {
                // Typed, not matched by message text: the whole run stops, not just this row.
                documentChanged = true;
                finalStatus = "failed";
                finalError = ex.Message;
                Logger.Error(row.TestName + ": asynchronous clash run stopped: " + ex.Message, "ClashMcp");
            }
            catch (Exception ex)
            {
                finalStatus = "failed";
                finalError = ex.Message;
                Logger.Error(row.TestName + ": asynchronous clash run failed: " + ex, "ClashMcp");
            }
            finally
            {
                stopwatch.Stop();
                lock (_sync)
                {
                    row.Status = finalStatus;
                    row.ErrorMessage = finalError;
                    row.ElapsedMs = stopwatch.ElapsedMilliseconds;
                    row.ExceededTimebox = stopwatch.Elapsed.TotalSeconds > operation.TimeoutSeconds;
                    foreach (var warning in runWarnings)
                    {
                        if (!string.IsNullOrWhiteSpace(warning) && !operation.Warnings.Contains(warning))
                            operation.Warnings.Add(warning);
                    }
                    operation.BatchProcessed++;
                    operation.Current = null;
                    operation.CurrentStartedAtUtc = null;
                    operation.UpdatedAtUtc = DateTime.UtcNow;
                    if (documentChanged)
                        Complete(operation, "failed");
                    else if (operation.Checkpoint != null && operation.Checkpoint.Due(row.Index))
                        SaveProgress(operation);
                }
            }
            if (operation.State == "running")
                Schedule(operation);
        }

        private static List<ClashTest> ResolveTests(IList<ClashTest> all, ClashRunBatchRequest request)
        {
            var result = new List<ClashTest>();
            foreach (var handle in request.TestHandles ?? new List<string>())
            {
                int index;
                if (!ClashHandleHelper.TryParseTestHandle(handle, out index) || index < 1 || index > all.Count)
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "Invalid or stale clash test handle: " + handle);
                if (!result.Contains(all[index - 1])) result.Add(all[index - 1]);
            }
            foreach (var name in request.TestNames ?? new List<string>())
            {
                var test = all.FirstOrDefault(candidate => string.Equals(candidate.DisplayName, name, StringComparison.OrdinalIgnoreCase));
                if (test == null)
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "Clash test name was not found: " + name);
                if (!result.Contains(test)) result.Add(test);
            }
            if (!string.IsNullOrWhiteSpace(request.NamePrefix))
                foreach (var test in all.Where(candidate => (candidate.DisplayName ?? string.Empty).StartsWith(request.NamePrefix.Trim(), StringComparison.OrdinalIgnoreCase)))
                    if (!result.Contains(test)) result.Add(test);
            return result;
        }

        private Operation Get(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "operationId is required.");
            lock (_sync)
            {
                Operation operation;
                if (!_operations.TryGetValue(id.Trim(), out operation))
                    throw new AgentCommandException(ErrorCodes.CommandFailed, "Clash run operation was not found: " + id);
                return operation;
            }
        }

        private void SaveProgress(Operation operation)
        {
            if (operation.Checkpoint == null) return;
            try { operation.Checkpoint.Save(Snapshot(operation)); }
            catch (Exception ex)
            {
                Logger.Warn("Clash checkpoint update failed: " + ex.Message);
                const string warning = "Checkpoint update failed. Check checkpointProcessedCount. Verify results in the model before recovery.";
                if (!operation.Warnings.Contains(warning)) operation.Warnings.Add(warning);
            }
        }

        private void Complete(Operation operation, string state)
        {
            operation.State = state;
            operation.Current = null;
            operation.CurrentStartedAtUtc = null;
            operation.UpdatedAtUtc = DateTime.UtcNow;
            operation.CompletedAtUtc = operation.UpdatedAtUtc;
            SaveProgress(operation);
        }

        private void Schedule(Operation operation)
        {
            try
            {
                _postToUi(() => ProcessNext(operation.Id));
            }
            catch (Exception ex)
            {
                lock (_sync)
                {
                    Complete(operation, "failed");
                    operation.ScheduleError = ex.Message;
                }
            }
        }

        private void PruneOperations()
        {
            var candidates = _operations.Values
                .Select(item => new ClashRunRetentionCandidate { Id = item.Id, State = item.State, UpdatedAtUtc = item.UpdatedAtUtc })
                .ToList();
            foreach (var id in ClashBatchRunRules.SelectOperationsToPrune(candidates, MaximumRetainedOperations))
                _operations.Remove(id);
        }

        private static ClashTest FindRunTarget(IList<ClashTest> tests, RunTarget target)
        {
            var position = ClashBatchRunRules.ResolveRunTarget(
                tests.Select(SafeGuid).ToList(),
                tests.Select(test => test.DisplayName).ToList(),
                target.TestGuid,
                target.Position,
                target.Name);
            return position < 0 ? null : tests[position];
        }

        private static Guid SafeGuid(SavedItem item)
        {
            try { return item == null ? Guid.Empty : item.Guid; }
            catch { return Guid.Empty; }
        }

        private static string BuildDocumentKey(Document document)
        {
            if (document == null)
                return "none";
            string fileName;
            try { fileName = document.FileName ?? string.Empty; }
            catch { fileName = string.Empty; }
            return RuntimeHelpers.GetHashCode(document).ToString(CultureInfo.InvariantCulture) + "|" + fileName;
        }

        private ClashRunBatchResponse Snapshot(Operation operation)
        {
            lock (_sync)
            {
                var now = DateTime.UtcNow;
                var processed = operation.Tests.Count(test => test.Status == "completed" || test.Status == "failed");
                var snapshot = new ClashRunBatchResponse
                {
                    Applied = true,
                    OperationId = operation.Id,
                    CheckpointId = operation.Checkpoint?.FileName == null ? null : operation.Id,
                    CheckpointFile = operation.Checkpoint?.FileName,
                    CheckpointEveryNTests = operation.Checkpoint?.Interval,
                    CheckpointProcessedCount = operation.Checkpoint?.Saved,
                    State = operation.State,
                    IsRunning = operation.State == "running",
                    CancelRequested = operation.CancelRequested,
                    TotalTestCount = operation.Tests.Count,
                    ProcessedTestCount = processed,
                    SucceededTestCount = operation.Tests.Count(test => test.Status == "completed"),
                    FailedTestCount = operation.Tests.Count(test => test.Status == "failed"),
                    TimedOutTestCount = operation.Tests.Count(test => test.ExceededTimebox),
                    RemainingTestCount = operation.Tests.Count - processed,
                    BatchSize = operation.BatchSize,
                    AutoContinue = operation.AutoContinue,
                    BatchProcessedCount = operation.BatchProcessed,
                    PerTestTimeoutSeconds = operation.TimeoutSeconds,
                    CurrentTestName = operation.Current,
                    CurrentTestElapsedMs = operation.CurrentStartedAtUtc.HasValue ? (long)(now - operation.CurrentStartedAtUtc.Value).TotalMilliseconds : 0,
                    StartedAtUtc = operation.StartedAtUtc,
                    UpdatedAtUtc = operation.UpdatedAtUtc,
                    CompletedAtUtc = operation.CompletedAtUtc,
                    ElapsedMs = (long)((operation.CompletedAtUtc ?? now) - operation.StartedAtUtc).TotalMilliseconds,
                    Message = !string.IsNullOrWhiteSpace(operation.ScheduleError)
                        ? "Clash run scheduling failed: " + operation.ScheduleError
                        : operation.State == "paused" ? "Batch completed. Call clash_run_resume to continue." : "Clash run state: " + operation.State + ".",
                    Tests = operation.Tests.Select(test => new ClashRunTestResult
                    {
                        Index = test.Index, TestName = test.TestName, TestHandle = test.TestHandle, Status = test.Status,
                        ElapsedMs = test.ElapsedMs, ExceededTimebox = test.ExceededTimebox, ErrorMessage = test.ErrorMessage,
                    }).ToList(),
                    Warnings = operation.Warnings.ToList(),
                };
                snapshot.EtaSeconds = ClashBatchRunRules.EstimateRemainingSeconds(snapshot);
                return snapshot;
            }
        }

        private sealed class Operation
        {
            public ClashRunCheckpoint Checkpoint;
            public string Id;
            public string State;
            public int BatchSize;
            public bool AutoContinue;
            public int BatchProcessed;
            public int TimeoutSeconds;
            public bool CancelRequested;
            public string Current;
            public DateTime? CurrentStartedAtUtc;
            public DateTime StartedAtUtc;
            public DateTime UpdatedAtUtc;
            public DateTime? CompletedAtUtc;
            public string DocumentKey;
            public string ScheduleError;
            public readonly List<ClashRunTestResult> Tests = new List<ClashRunTestResult>();
            public readonly List<string> Warnings = new List<string>();

            /// <summary>Stable identity of each row's test, keyed by row index; host-side only.</summary>
            public readonly Dictionary<int, RunTarget> Targets = new Dictionary<int, RunTarget>();
        }

        /// <summary>
        /// The test a row was started for. The Guid survives renames and duplicate names; the
        /// position and name are fallbacks for tests whose Guid is empty or shared.
        /// </summary>
        private sealed class RunTarget
        {
            public string Name;
            public int Position;
            public Guid TestGuid;
        }

        private sealed class DocumentChangedException : InvalidOperationException
        {
            public DocumentChangedException(string message) : base(message) { }
        }
    }
}
