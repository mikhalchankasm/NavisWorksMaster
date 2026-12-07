using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace NavisHelper.Agent.Contracts
{
    /// <summary>Visibility and filesystem operations supplied by the export host.</summary>
    public interface IFbxExportHost
    {
        void SetHidden(IReadOnlyList<IFbxTreeNode> nodes, bool hidden);
        string Export(string path);
        bool FileExists(string path);
        long FileSize(string path);
        long FreeBytes(string folder);
    }

    /// <summary>Optional host capability for enforcing the job's policy at FBX publication.</summary>
    public interface IFbxExportOverwriteHost
    {
        string Export(string path, bool overwrite);
    }

    /// <summary>Publishes a staged FBX without replacing another writer's output unless allowed.</summary>
    public static class FbxOutputFile
    {
        public static void Publish(string staging, string destination, bool overwrite)
        {
            try
            {
                File.Move(staging, destination);
            }
            catch (IOException) when (overwrite && File.Exists(destination))
            {
                File.Replace(staging, destination, null);
            }
        }
    }

    /// <summary>Checks that the model items retained by the export plan are still valid.</summary>
    public interface IFbxExportDocumentGuard
    {
        bool DocumentUnchanged();
    }

    /// <summary>Exports one planned item per step, restoring visibility before returning.</summary>
    public sealed class FbxLevelExportJob
    {
        public const int StatusFileLimit = 20;
        public const int MaxQueuedCopies = 2;

        private readonly object _gate = new object();
        private readonly FbxLevelExportPlan _plan;
        private readonly string _folder;
        private readonly bool _overwrite;
        private readonly ItemExportFormats _formats;
        private readonly DateTime _startedAtUtc;
        private readonly List<FbxLevelExportFile> _files = new List<FbxLevelExportFile>();
        private string _state = FbxLevelExportJobStates.Running;
        private string _errorMessage;
        private DateTime? _completedAtUtc;
        private int _nextItem;
        private long _largestFileBytes;
        private long _largestCopyBytes;
        private bool _cancelRequested;
        private bool _stepInProgress;
        private bool _stepWaiting;
        private bool _conversionInProgress;
        private readonly Queue<KeyValuePair<string, FbxLevelExportFile>> _copies =
            new Queue<KeyValuePair<string, FbxLevelExportFile>>();

        private FbxLevelExportJob(string operationId, FbxLevelExportPlan plan,
            string folder, bool overwrite, DateTime nowUtc, ItemExportFormats formats)
        {
            OperationId = operationId;
            _plan = plan;
            _folder = folder;
            _overwrite = overwrite;
            _formats = formats;
            _startedAtUtc = nowUtc;
        }

        public string OperationId { get; }

        public string State
        {
            get { lock (_gate) return _state; }
        }

        public bool IsRunning
        {
            get { lock (_gate) return _state == FbxLevelExportJobStates.Running; }
        }

        /// <summary>The file name shown for the running item: a Datasmith-only job names its .udatasmith output.</summary>
        public static string CurrentItemName(string fbxFileName, ItemExportFormats formats)
        {
            if (string.IsNullOrEmpty(fbxFileName) || (formats & ItemExportFormats.Fbx) != 0)
                return fbxFileName;
            return Path.ChangeExtension(fbxFileName, ".udatasmith");
        }

        public static FbxLevelExportJob Start(string operationId, FbxLevelExportPlan plan,
            string folder, bool overwrite, IFbxExportHost host, FbxLevelExportJob previous,
            DateTime nowUtc)
        {
            return Start(operationId, plan, folder, overwrite, host, previous, nowUtc, ItemExportFormats.Fbx);
        }

        public static FbxLevelExportJob Start(string operationId, FbxLevelExportPlan plan,
            string folder, bool overwrite, IFbxExportHost host, FbxLevelExportJob previous,
            DateTime nowUtc, ItemExportFormats formats)
        {
            if (previous != null && previous.IsRunning)
                throw new InvalidOperationException("An FBX export job is already running.");
            if (string.IsNullOrWhiteSpace(operationId))
                throw new ArgumentException("operationId is required.", nameof(operationId));
            if (plan == null)
                throw new ArgumentNullException(nameof(plan));
            if (folder == null)
                throw new ArgumentNullException(nameof(folder));
            if (host == null)
                throw new ArgumentNullException(nameof(host));
            if (formats == ItemExportFormats.None || (formats & ~(ItemExportFormats.Fbx | ItemExportFormats.Datasmith)) != 0)
                throw new ArgumentException("At least one supported export format is required.", nameof(formats));
            if ((formats & ItemExportFormats.Datasmith) != 0 && !(host is IItemExportHost))
                throw new ArgumentException("Datasmith requires an item export host.", nameof(host));

            if (!overwrite)
            {
                foreach (FbxLevelExportPlanItem item in plan.Items)
                    foreach (string name in OutputNames(item, formats))
                        if (host.FileExists(Path.Combine(folder, name)))
                            throw new InvalidOperationException(name
                                + " already exists; enable overwrite to replace it.");
            }

            return new FbxLevelExportJob(operationId, plan, folder, overwrite, nowUtc, formats);
        }

        private static IEnumerable<string> OutputNames(FbxLevelExportPlanItem item, ItemExportFormats formats)
        {
            if ((formats & ItemExportFormats.Fbx) != 0)
                yield return item.FileName;
            if ((formats & ItemExportFormats.Datasmith) != 0)
                yield return Path.ChangeExtension(item.FileName, ".udatasmith");
        }

        /// <summary>Exports at most one item. <paramref name="utcNow"/> is read at the start and
        /// again after the export, so a long export counts toward the completion time.</summary>
        public bool Step(IFbxExportHost host, Func<DateTime> utcNow)
        {
            if (utcNow == null)
                throw new ArgumentNullException(nameof(utcNow));
            DateTime nowUtc = utcNow();
            FbxLevelExportPlanItem item;
            long largestFileBytes;
            long largestCopyBytes;
            lock (_gate)
            {
                if (_state != FbxLevelExportJobStates.Running)
                    return false;
                // A reentrant or concurrent Step cannot export the same item twice.
                if (_stepInProgress)
                    return true;
                if (_cancelRequested)
                {
                    if (_copies.Count == 0 && !_conversionInProgress)
                        Finish(FbxLevelExportJobStates.Canceled, nowUtc);
                    return false;
                }
                // After cancellation: a cancel the user asked for is honoured even if the model changed too.
                var documentGuard = host as IFbxExportDocumentGuard;
                if (documentGuard != null && !documentGuard.DocumentUnchanged())
                {
                    _errorMessage = "The model changed during the export.";
                    Finish(FbxLevelExportJobStates.Failed, nowUtc);
                    return false;
                }
                if (_nextItem == _plan.Items.Count)
                {
                    if (_copies.Count == 0 && !_conversionInProgress)
                        Finish(FbxLevelExportJobStates.Completed, nowUtc);
                    return false;
                }
                if ((_formats & ItemExportFormats.Datasmith) != 0
                    && _copies.Count + (_conversionInProgress ? 1 : 0) >= MaxQueuedCopies)
                {
                    _stepWaiting = true;
                    return false;
                }
                _stepWaiting = false;
                item = _plan.Items[_nextItem];
                largestFileBytes = _largestFileBytes;
                largestCopyBytes = _largestCopyBytes;
                _stepInProgress = true;
            }

            string error = null;
            string path = Path.Combine(_folder, item.FileName);
            string errorName = item.FileName;
            string copy = null;
            long copyBytes = 0;
            var itemHost = host as IItemExportHost;
            var writtenPaths = new List<string>();
            var writtenFiles = new List<FbxLevelExportFile>();
            var timer = Stopwatch.StartNew();
            try
            {
                // Start checked the targets, but a file may appear while the job runs.
                foreach (string name in OutputNames(item, _formats))
                    if (!_overwrite && host.FileExists(Path.Combine(_folder, name)))
                    {
                        errorName = name;
                        error = "already exists; enable overwrite to replace it.";
                        break;
                    }
                if (error == null && !FbxLevelExportPlan.HasRoomForNext(host.FreeBytes(_folder), largestFileBytes))
                    error = "Insufficient free space for the next export.";
                // Copies wait for the background runner, so the temporary drive is checked too (review P2).
                if (error == null && itemHost != null && (_formats & ItemExportFormats.Datasmith) != 0
                    && !FbxLevelExportPlan.HasRoomForNext(
                        host.FreeBytes(Path.GetPathRoot(itemHost.TempFolder) ?? itemHost.TempFolder), largestCopyBytes))
                    error = "Insufficient free space in the temporary folder for the next NWD copy.";
                if (error == null)
                {
                    IReadOnlyList<IFbxTreeNode> hide = FbxLevelExportPlan.HideSet(item);
                    // IsHidden is live: capture the user's visibility before hiding.
                    IReadOnlyList<IFbxTreeNode> unhide = FbxLevelExportPlan.UnhideSet(hide);
                    try
                    {
                        if (hide.Count > 0)
                            host.SetHidden(hide, true);
                        if ((_formats & ItemExportFormats.Fbx) != 0)
                        {
                            var overwriteHost = host as IFbxExportOverwriteHost;
                            error = overwriteHost != null ? overwriteHost.Export(path, _overwrite) : host.Export(path);
                            if (error == null)
                                writtenPaths.Add(path);
                        }
                        if (error == null && (_formats & ItemExportFormats.Datasmith) != 0)
                        {
                            errorName = Path.ChangeExtension(item.FileName, ".udatasmith");
                            copy = Path.Combine(itemHost.TempFolder, Path.ChangeExtension(item.FileName, ".nwd"));
                            error = itemHost.PublishCopy(copy);
                            if (error == null)
                                copyBytes = host.FileSize(copy);
                        }
                    }
                    catch (Exception ex)
                    {
                        error = ex.Message;
                    }
                    finally
                    {
                        if (unhide.Count > 0)
                            host.SetHidden(unhide, false);
                    }
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            finally
            {
                try
                {
                    if (error != null && _formats == ItemExportFormats.Fbx)
                        writtenPaths.Clear();
                    foreach (string writtenPath in writtenPaths)
                        writtenFiles.Add(new FbxLevelExportFile
                        {
                            Index = item.Index,
                            Name = Path.GetFileName(writtenPath),
                            Path = writtenPath,
                            Bytes = host.FileSize(writtenPath)
                        });
                }
                catch (Exception ex)
                {
                    error = error ?? ex.Message;
                }
                try
                {
                    if (copy != null && error != null)
                        itemHost.DeleteFile(copy);
                }
                catch (Exception ex)
                {
                    error = error + "; " + ex.Message;
                }
                timer.Stop();
            }

            DateTime finishedUtc = utcNow();
            lock (_gate)
            {
                _stepInProgress = false;
                if (copy != null && error == null)
                    _largestCopyBytes = Math.Max(_largestCopyBytes, copyBytes);
                if (copy != null && error == null)
                    _copies.Enqueue(new KeyValuePair<string, FbxLevelExportFile>(copy,
                        new FbxLevelExportFile { Index = item.Index, Name = errorName,
                            Path = Path.Combine(_folder, errorName) }));
                foreach (FbxLevelExportFile file in writtenFiles)
                {
                    file.ElapsedMs = timer.ElapsedMilliseconds;
                    _files.Add(file);
                    if (_files.Count > StatusFileLimit)
                        _files.RemoveAt(0);
                    _largestFileBytes = Math.Max(_largestFileBytes, file.Bytes);
                }
                if (error != null)
                {
                    _errorMessage = errorName + ": " + error;
                    Finish(FbxLevelExportJobStates.Failed, finishedUtc);
                    return false;
                }

                _nextItem++;
                if ((_formats & ItemExportFormats.Datasmith) != 0
                    && _state == FbxLevelExportJobStates.Running && !_cancelRequested
                    && _copies.Count + (_conversionInProgress ? 1 : 0) >= MaxQueuedCopies)
                {
                    _stepWaiting = true;
                    return false;
                }
                if (_nextItem == _plan.Items.Count)
                {
                    if (_copies.Count == 0 && !_conversionInProgress && _state == FbxLevelExportJobStates.Running)
                        Finish(FbxLevelExportJobStates.Completed, finishedUtc);
                    return false;
                }
                return _formats == ItemExportFormats.Fbx
                    || (_state == FbxLevelExportJobStates.Running && !_cancelRequested);
            }
        }

        /// <summary>Claims a paused UI step once a queued copy has been removed.</summary>
        public bool TakeWaitingStep()
        {
            lock (_gate)
            {
                if (!_stepWaiting || _state != FbxLevelExportJobStates.Running || _cancelRequested
                    || _copies.Count + (_conversionInProgress ? 1 : 0) >= MaxQueuedCopies)
                    return false;
                _stepWaiting = false;
                return true;
            }
        }

        /// <summary>Converts one queued copy off the UI thread; no Navisworks API calls are made.</summary>
        public bool ConvertNext(IItemExportHost host, Func<DateTime> utcNow)
        {
            if (utcNow == null) throw new ArgumentNullException(nameof(utcNow));
            KeyValuePair<string, FbxLevelExportFile> copy;
            lock (_gate)
            {
                if (_conversionInProgress) return true;
                if (_cancelRequested || _state != FbxLevelExportJobStates.Running || _copies.Count == 0)
                    return FinishConversions(host, utcNow());
                copy = _copies.Dequeue();
                _conversionInProgress = true;
            }
            string error = null;
            var timer = Stopwatch.StartNew();
            try
            {
                // The target was checked when the copy was published, possibly minutes ago (review P2).
                if (!_overwrite && host.FileExists(copy.Value.Path))
                    error = "already exists; enable overwrite to replace it.";
                else
                    error = host.ExportDatasmith(copy.Key, copy.Value.Path);
                if (error == null) copy.Value.Bytes = host.FileSize(copy.Value.Path);
            }
            catch (Exception ex) { error = ex.Message; }
            finally
            {
                try { host.DeleteFile(copy.Key); }
                catch (Exception ex) { error = error ?? ex.Message; }
            }
            lock (_gate)
            {
                _conversionInProgress = false;
                if (!_cancelRequested && _state == FbxLevelExportJobStates.Running)
                {
                    if (error != null)
                    {
                        _errorMessage = copy.Value.Name + ": " + error;
                        Finish(FbxLevelExportJobStates.Failed, utcNow());
                    }
                    else
                    {
                        copy.Value.ElapsedMs = timer.ElapsedMilliseconds;
                        _files.Add(copy.Value);
                        if (_files.Count > StatusFileLimit) _files.RemoveAt(0);
                        _largestFileBytes = Math.Max(_largestFileBytes, copy.Value.Bytes);
                    }
                }
                return FinishConversions(host, utcNow());
            }
        }

        // Called under _gate, including after a publishing failure or cancellation.
        private bool FinishConversions(IItemExportHost host, DateTime nowUtc)
        {
            if (_cancelRequested || _state != FbxLevelExportJobStates.Running)
                while (_copies.Count > 0)
                {
                    var copy = _copies.Dequeue();
                    try { host.DeleteFile(copy.Key); }
                    catch (Exception ex)
                    {
                        _errorMessage = _errorMessage ?? copy.Value.Name + ": " + ex.Message;
                        Finish(FbxLevelExportJobStates.Failed, nowUtc);
                    }
                }
            if (_stepInProgress || _conversionInProgress) return true;
            if (_state != FbxLevelExportJobStates.Running) return false;
            if (!_cancelRequested && (_copies.Count > 0 || _nextItem < _plan.Items.Count)) return true;
            Finish(_cancelRequested ? FbxLevelExportJobStates.Canceled : FbxLevelExportJobStates.Completed, nowUtc);
            return false;
        }

        public bool Cancel(DateTime nowUtc)
        {
            lock (_gate)
            {
                if (_state != FbxLevelExportJobStates.Running || _cancelRequested)
                    return false;
                _cancelRequested = true;
                return true;
            }
        }

        public FbxLevelExportStatusResponse BuildStatus(DateTime nowUtc)
        {
            lock (_gate)
            {
                var files = new List<FbxLevelExportFile>(_files.Count);
                foreach (FbxLevelExportFile file in _files)
                    files.Add(new FbxLevelExportFile
                    {
                        Index = file.Index,
                        Name = file.Name,
                        Path = file.Path,
                        Bytes = file.Bytes,
                        ElapsedMs = file.ElapsedMs
                    });

                bool running = _state == FbxLevelExportJobStates.Running;
                return new FbxLevelExportStatusResponse
                {
                    OperationId = OperationId,
                    State = _state,
                    IsRunning = running,
                    Depth = _plan.Level,
                    Folder = _folder,
                    TotalItems = _plan.TotalItems,
                    ExportedItems = _nextItem,
                    SkippedItems = _plan.Skipped.Count,
                    CurrentItem = running && _nextItem < _plan.Items.Count
                        ? CurrentItemName(_plan.Items[_nextItem].FileName, _formats) : null,
                    Files = files,
                    ErrorMessage = _errorMessage,
                    StartedAtUtc = _startedAtUtc,
                    CompletedAtUtc = _completedAtUtc,
                    ElapsedMs = (long)((_completedAtUtc ?? nowUtc) - _startedAtUtc).TotalMilliseconds
                };
            }
        }

        // Called only while holding _gate.
        private void Finish(string state, DateTime nowUtc)
        {
            _state = state;
            _completedAtUtc = nowUtc;
        }
    }
}
