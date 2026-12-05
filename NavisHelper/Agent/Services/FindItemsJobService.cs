using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Session;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    /// <summary>
    /// Host-owned UI-yielding background search job for <c>find_items</c> (#555).
    /// Walks the model tree in bounded chunks via <see cref="System.Windows.Forms.Timer"/>
    /// so Navisworks UI stays responsive, status polls and cancel bypass host_busy, and
    /// large ~1M-element searches do not fail at the 55-second synchronous pipe timeout.
    /// </summary>
    internal sealed class FindItemsJobService
    {
        private readonly object _sync = new object();
        private readonly Action<Action> _postToUi;
        private readonly SearchService _searchService;
        private readonly MatchSessionStore _sessionStore;
        private ActiveJob _activeJob;

        public FindItemsJobService(Action<Action> postToUi, SearchService searchService, MatchSessionStore sessionStore)
        {
            _postToUi = postToUi ?? throw new ArgumentNullException(nameof(postToUi));
            _searchService = searchService ?? throw new ArgumentNullException(nameof(searchService));
            _sessionStore = sessionStore ?? throw new ArgumentNullException(nameof(sessionStore));
        }

        public FindItemsJobStatusResponse Start(Document document, StartFindItemsJobRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            if (request == null || request.Search == null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "Search request payload is required.");

            var searchRequest = request.Search;
            var handlePerCondition = searchRequest.HandlePerCondition.GetValueOrDefault(false);
            var rawSearch = searchRequest.Searches == null ? null : searchRequest.Searches.FirstOrDefault();
            var conditionHandleError = FindItemsConditionHandles.Describe(
                handlePerCondition,
                searchRequest.Searches == null ? 0 : searchRequest.Searches.Count,
                rawSearch?.CombineOperator,
                rawSearch?.Conditions?.Count ?? 0,
                searchRequest.CountOnly.GetValueOrDefault(false),
                searchRequest.Scope);
            if (conditionHandleError != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, conditionHandleError);

            var previewLimit = SearchService.ClampPreviewLimit(searchRequest.PreviewLimit);
            var searches = SearchService.NormalizeSearches(searchRequest);
            if (searches.Count != 1)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "start_find_items requires exactly one query/search per call.");

            var search = searches[0];
            if (search.Conditions.Any(condition => !SearchService.CanEvaluateConditionManually(condition)))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "start_find_items requires conditions that can be evaluated manually.");

            SearchService.EnsureSearchIsSafeToExecute(search);

            var scope = SearchService.NormalizeFindItemsScope(searchRequest.Scope);
            var matchDepth = SearchService.NormalizeFindItemsMatchDepth(searchRequest.MatchDepth);
            var countOnly = searchRequest.CountOnly.GetValueOrDefault(false);
            var roots = SearchService.ResolveFindItemsScopeRoots(document, searchRequest, scope, _sessionStore);

            var chunkMaxItems = FindItemsJobRules.ClampChunkMaxItems(request.ChunkMaxItems);
            var chunkMaxMs = FindItemsJobRules.ClampChunkMaxMs(request.ChunkMaxMs);
            var maxScannedItems = FindItemsJobRules.ClampMaxScannedItems(request.MaxScannedItems);

            var operationId = "find-job-" + Guid.NewGuid().ToString("N");
            var documentKey = BuildDocumentKey(document);
            var prepared = SearchService.PrepareManualSearch(search);

            var job = new ActiveJob(
                new FindItemsJobState(operationId, DateTime.UtcNow),
                documentKey,
                search,
                prepared,
                scope,
                matchDepth,
                countOnly,
                handlePerCondition,
                previewLimit,
                chunkMaxItems,
                chunkMaxMs,
                maxScannedItems,
                roots);

            lock (_sync)
            {
                if (_activeJob != null && _activeJob.State.IsRunning)
                {
                    throw new AgentCommandException(
                        ErrorCodes.HostBusy,
                        "Another background find_items job is already running (" + _activeJob.State.OperationId + "). Poll find_items_status or cancel_find_items first.");
                }
                _activeJob = job;
            }

            ScheduleFirstChunk(job);
            lock (_sync)
            {
                var status = job.State.BuildStatus(DateTime.UtcNow);
                status.Message = "Background find_items started; poll find_items_status or stop with cancel_find_items.";
                return status;
            }
        }

        public FindItemsJobStatusResponse Status(FindItemsJobStatusRequest request)
        {
            lock (_sync)
            {
                var job = FindJob(request == null ? null : request.OperationId);
                return job.State.BuildStatus(DateTime.UtcNow);
            }
        }

        public FindItemsJobStatusResponse Cancel(CancelFindItemsJobRequest request)
        {
            lock (_sync)
            {
                var job = FindJob(request == null ? null : request.OperationId);
                var requested = job.State.RequestCancel(DateTime.UtcNow);
                var status = job.State.BuildStatus(DateTime.UtcNow);
                status.Message = requested
                    ? "Cancellation requested; the background find_items job will stop before the next chunk."
                    : "The background find_items job has already stopped (" + status.State + ").";
                return status;
            }
        }

        /// <summary>
        /// Host shutdown: requests cancellation of the running job without waiting. Its next chunk, already
        /// posted or on a one-shot timer, sees the flag, releases its wrappers and stops before it reads the
        /// active document.
        /// </summary>
        public void CancelForShutdown(string reason)
        {
            string operationId = null;
            lock (_sync)
            {
                var job = _activeJob;
                if (job != null && job.State.RequestCancel(DateTime.UtcNow))
                    operationId = job.State.OperationId;
            }
            if (operationId != null)
                Logger.Info("Background find_items " + operationId + " cancelled: " + reason, "Search");
        }

        public ActiveHostJobInfo TryGetActiveJob()
        {
            lock (_sync)
            {
                var job = _activeJob;
                if (job == null)
                    return null;
                var status = job.State.BuildStatus(DateTime.UtcNow);
                if (!status.IsRunning)
                    return null;
                return new ActiveHostJobInfo
                {
                    Kind = "find_items",
                    OperationId = status.OperationId,
                    State = status.State,
                    CompletedCount = status.ScannedItemCount,
                    ElapsedMs = status.ElapsedMs,
                };
            }
        }

        private ActiveJob FindJob(string operationId)
        {
            if (string.IsNullOrWhiteSpace(operationId))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "operationId is required.");
            if (_activeJob == null || !string.Equals(_activeJob.State.OperationId, operationId.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new AgentCommandException(ErrorCodes.CommandFailed, "Background find_items job was not found: " + operationId);
            return _activeJob;
        }

        private void ScheduleFirstChunk(ActiveJob job)
        {
            try
            {
                _postToUi(() => ProcessChunk(job));
            }
            catch (Exception ex)
            {
                FailJob(job, "The background find_items job could not be scheduled on the UI thread: " + ex.Message);
            }
        }

        private void ScheduleAfterInput(ActiveJob job)
        {
            try
            {
                var timer = new System.Windows.Forms.Timer { Interval = 1 };
                timer.Tick += (sender, args) =>
                {
                    timer.Stop();
                    timer.Dispose();
                    ProcessChunk(job);
                };
                timer.Start();
            }
            catch (Exception ex)
            {
                FailJob(job, "The background find_items job could not schedule its next chunk: " + ex.Message);
            }
        }

        private void ProcessChunk(ActiveJob job)
        {
            try
            {
                bool shouldCancel;
                lock (_sync)
                {
                    if (!job.State.IsRunning)
                        return;
                    shouldCancel = job.State.CancelRequested;
                }

                if (shouldCancel)
                {
                    ReleasePendingAndMatched(job, releaseMatched: true);
                    lock (_sync)
                        job.State.MarkCanceled(DateTime.UtcNow);
                    return;
                }

                var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
                if (!string.Equals(BuildDocumentKey(document), job.DocumentKey, StringComparison.Ordinal))
                {
                    FailJob(job, "The active Navisworks document changed; background find_items was stopped.");
                    return;
                }

                var chunkStarted = Stopwatch.StartNew();
                var scannedInChunk = 0;
                var matchedInChunk = 0;
                var reachedScanLimit = false;

                using (var failures = new CatchFailureSummary("Background find_items chunk cleanup", "Search"))
                {
                    while (job.Stack.Count > 0)
                    {
                        if (scannedInChunk >= job.ChunkMaxItems || chunkStarted.ElapsedMilliseconds >= job.ChunkMaxMs)
                            break;

                        if (job.TotalScanned >= job.MaxScannedItems)
                        {
                            reachedScanLimit = true;
                            break;
                        }

                        var frame = job.Stack.Pop();
                        var item = frame.Item;
                        if (item == null)
                            continue;

                        scannedInChunk++;
                        job.TotalScanned++;
                        var kept = false;
                        try
                        {
                            var matched = SearchService.MatchesSearchManually(item, job.PreparedSearch);
                            if (matched)
                            {
                                matchedInChunk++;
                                job.TotalMatched++;
                                if (!job.DepthHistogram.ContainsKey(frame.Depth))
                                    job.DepthHistogram[frame.Depth] = 0;
                                job.DepthHistogram[frame.Depth]++;

                                if (!job.CountOnly)
                                {
                                    job.MatchedItems.Add(item);
                                    kept = true;
                                }

                                if (job.SampleValues.Count < 10)
                                {
                                    var sample = SearchService.ReadSearchSampleValue(item, job.Search);
                                    if (!string.IsNullOrWhiteSpace(sample))
                                        job.SampleValues.Add(sample);
                                }

                                if (string.Equals(job.MatchDepth, FindItemsMatchDepths.First, StringComparison.Ordinal))
                                    continue;
                            }

                            var itemChildren = item.Children;
                            if (itemChildren != null)
                            {
                                var children = new List<ModelItem>();
                                try
                                {
                                    foreach (ModelItem child in itemChildren)
                                    {
                                        if (child != null)
                                            children.Add(child);
                                    }
                                }
                                finally
                                {
                                    if (itemChildren is IDisposable disposableChildren)
                                    {
                                        try { disposableChildren.Dispose(); }
                                        catch (Exception ex) { failures.Record(ex); }
                                    }
                                }
                                for (var i = children.Count - 1; i >= 0; i--)
                                    job.Stack.Push(new StackFrame(children[i], frame.Depth + 1, isRoot: false));
                            }
                        }
                        finally
                        {
                            if (!kept && !frame.IsRoot && !job.ScopeRoots.Contains(item))
                            {
                                try { item.Dispose(); }
                                catch (Exception ex) { failures.Record(ex); }
                            }
                        }
                    }
                }

                lock (_sync)
                    job.State.RecordChunk(scannedInChunk, matchedInChunk);

                if (reachedScanLimit)
                {
                    FailJob(job, "Background find_items exceeded maxScannedItems (" + job.MaxScannedItems.ToString(CultureInfo.InvariantCulture) + "). Narrow the scope or raise maxScannedItems.");
                    return;
                }

                if (job.Stack.Count > 0)
                {
                    ScheduleAfterInput(job);
                    return;
                }

                // Completed all nodes! Finalize FindItemsResponse and handles.
                var response = BuildFinalResponse(job);
                lock (_sync)
                    job.State.MarkCompleted(response, DateTime.UtcNow);
            }
            catch (Exception ex)
            {
                FailJob(job, ex.Message);
            }
        }

        private FindItemsResponse BuildFinalResponse(ActiveJob job)
        {
            var response = new FindItemsResponse
            {
                Scope = job.Scope,
                MatchDepth = job.MatchDepth,
                CountOnly = job.CountOnly,
                ScannedItemCount = job.TotalScanned,
                MatchedItemCount = job.TotalMatched,
                DepthHistogram = new Dictionary<int, int>(job.DepthHistogram),
                SampleValuesFromModel = job.SampleValues.ToList(),
            };
            SearchService.AddSearchRiskWarnings(job.Search, job.Scope, response.Warnings);

            var result = new FindItemsResult
            {
                Query = job.Search.Query,
                Status = job.TotalMatched == 0 ? FindItemStatuses.NotFound : FindItemStatuses.Matched,
            };
            if (job.TotalMatched > 0)
            {
                response.Summary.MatchedQueries = 1;
                response.Summary.TotalItemsInMatches = job.TotalMatched;
                if (!job.CountOnly)
                {
                    result.Matches.Add(new FindItemsMatch
                    {
                        MatchHandle = _sessionStore.Add(job.MatchedItems),
                        ItemCount = job.MatchedItems.Count,
                        Preview = job.MatchedItems.Take(job.PreviewLimit).Select(SearchService.BuildPreviewItem).ToList(),
                        PreviewTruncated = job.MatchedItems.Count > job.PreviewLimit,
                    });
                }
            }
            else
            {
                response.Summary.NotFoundQueries = 1;
            }

            response.Results.Add(result);
            if (job.HandlePerCondition)
                SearchService.AddConditionHandles(response, job.Search, _sessionStore);

            return response;
        }

        private void FailJob(ActiveJob job, string message)
        {
            ReleasePendingAndMatched(job, releaseMatched: true);
            lock (_sync)
                job.State.MarkFailed(message, DateTime.UtcNow);
        }

        private static void ReleasePendingAndMatched(ActiveJob job, bool releaseMatched)
        {
            using (var failures = new CatchFailureSummary("Background find_items abort cleanup", "Search"))
            {
                while (job.Stack.Count > 0)
                {
                    var frame = job.Stack.Pop();
                    if (frame.Item != null && !frame.IsRoot && !job.ScopeRoots.Contains(frame.Item))
                    {
                        try { frame.Item.Dispose(); }
                        catch (Exception ex) { failures.Record(ex); }
                    }
                }
                if (releaseMatched && job.MatchedItems != null)
                {
                    foreach (var item in job.MatchedItems)
                    {
                        if (item != null && !job.ScopeRoots.Contains(item))
                        {
                            try { item.Dispose(); }
                            catch (Exception ex) { failures.Record(ex); }
                        }
                    }
                    job.MatchedItems.Clear();
                }
            }
        }

        private static string BuildDocumentKey(Document document)
        {
            if (document == null)
                return string.Empty;
            var file = document.FileName ?? string.Empty;
            var title = document.Title ?? string.Empty;
            return file + "|" + title;
        }

        private sealed class ActiveJob
        {
            public ActiveJob(
                FindItemsJobState state,
                string documentKey,
                FindItemsSearch search,
                SearchService.PreparedManualSearch preparedSearch,
                string scope,
                string matchDepth,
                bool countOnly,
                bool handlePerCondition,
                int previewLimit,
                int chunkMaxItems,
                int chunkMaxMs,
                int maxScannedItems,
                IList<ModelItem> roots)
            {
                State = state;
                DocumentKey = documentKey;
                Search = search;
                PreparedSearch = preparedSearch;
                Scope = scope;
                MatchDepth = matchDepth;
                CountOnly = countOnly;
                HandlePerCondition = handlePerCondition;
                PreviewLimit = previewLimit;
                ChunkMaxItems = chunkMaxItems;
                ChunkMaxMs = chunkMaxMs;
                MaxScannedItems = maxScannedItems;
                MatchedItems = countOnly ? null : new List<ModelItem>();
                ScopeRoots = new HashSet<ModelItem>(roots ?? Array.Empty<ModelItem>());

                if (roots != null)
                {
                    for (var i = roots.Count - 1; i >= 0; i--)
                    {
                        if (roots[i] != null)
                            Stack.Push(new StackFrame(roots[i], SearchService.GetModelItemDepth(roots[i]), isRoot: true));
                    }
                }
            }

            public FindItemsJobState State { get; private set; }
            public string DocumentKey { get; private set; }
            public FindItemsSearch Search { get; private set; }
            public SearchService.PreparedManualSearch PreparedSearch { get; private set; }
            public string Scope { get; private set; }
            public string MatchDepth { get; private set; }
            public bool CountOnly { get; private set; }
            public bool HandlePerCondition { get; private set; }
            public int PreviewLimit { get; private set; }
            public int ChunkMaxItems { get; private set; }
            public int ChunkMaxMs { get; private set; }
            public int MaxScannedItems { get; private set; }
            public Stack<StackFrame> Stack { get; } = new Stack<StackFrame>();
            public HashSet<ModelItem> ScopeRoots { get; private set; }
            public List<ModelItem> MatchedItems { get; private set; }
            public Dictionary<int, int> DepthHistogram { get; } = new Dictionary<int, int>();
            public HashSet<string> SampleValues { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public int TotalScanned { get; set; }
            public int TotalMatched { get; set; }
        }

        private struct StackFrame
        {
            public StackFrame(ModelItem item, int depth, bool isRoot)
            {
                Item = item;
                Depth = depth;
                IsRoot = isRoot;
            }

            public ModelItem Item;
            public int Depth;
            public bool IsRoot;
        }
    }
}
