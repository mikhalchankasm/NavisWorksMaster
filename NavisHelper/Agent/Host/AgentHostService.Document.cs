using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.ApplicationParts;
using Autodesk.Navisworks.Api.DocumentParts;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;
using NavisHelper.Agent.Session;
using NavisHelper.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace NavisHelper.Agent.Host
{
    internal sealed class ModelFilesService
    {
        private readonly ModelFilesCommand _command = new ModelFilesCommand();

        public void Invalidate() => _command.Invalidate();

        // BY_HANDLE_FILE_INFORMATION contains 13 consecutive DWORD fields.
        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,
            [System.Runtime.InteropServices.Out] uint[] fields);

        internal static string Inspect(string path)
        {
            if (!File.Exists(path)) return null;
            using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var info = new uint[13];
                if (!GetFileInformationByHandle(file.SafeFileHandle, info))
                    throw new ArgumentException("Cannot inspect file identity.");
                return info[7] + ":" + info[11] + ":" + info[12] + "/" + info[8] + ":" + info[9] + "/" + info[5] + ":" + info[6];
            }
        }

        public ModelFilesResponse Execute(Document document, ModelFilesRequest request, Action invalidate)
        {
            try
            {
                return _command.Run(request, document.FileName ?? string.Empty, () => document.Models.Count(),
                    Inspect,
                    () => HostRequestDeadline.Current?.ShouldStop == true,
                    paths => document.TryAppendFiles(paths), paths => document.TryMergeFiles(paths), invalidate);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message);
            }
        }
    }


    internal sealed partial class AgentHostService : IDisposable
    {

        private readonly DocumentActionCommand _actions = new DocumentActionCommand();

        private void InvalidateDocumentActions(object sender, EventArgs e) => _actions.Invalidate();

        private DocumentActionResponse RunDocumentAction(Document document, DocumentActionRequest request)
        {
            if (document.IsActiveTransaction || CollectActiveJobs().Count > 0)
                throw new AgentCommandException(ErrorCodes.HostBusy, "Wait for document edits and background jobs to finish.");
            if (!ReferenceEquals(document, _trackedDocument))
                throw new AgentCommandException(ErrorCodes.HostBusy, "Document tracking is not ready.");
            try
            {
                return _actions.Run(request, document.FileName, document.IsModified,
                    document.IsUndoDisabled ? null : document.NextUndo, document.IsUndoDisabled ? null : document.NextRedo,
                    () => HostRequestDeadline.Current?.ShouldStop == true, document.TryUndo, document.TryRedo, document.Clear, document.TryOpenFile,
                    () =>
                    {
                        _modelFiles.Invalidate();
                        try { _matchSessionStore.Clear(); }
                        finally { _searchService.InvalidateRootSearchIndex(); }
                    });
            }
            catch (ArgumentException ex)
            {
                throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message);
            }
        }

        private readonly ModelFilesService _modelFiles = new ModelFilesService();
        private DocumentModels _trackedReportModels;

        private HostStatusResponse BuildHostStatus(Document document)
        {
            var counters = ProcessCounters.ReadCurrent();
            var hasDocument = document != null;
            var documentFileName = hasDocument ? document.FileName ?? string.Empty : string.Empty;
            var documentTitle = string.IsNullOrWhiteSpace(documentFileName)
                ? string.Empty
                : Path.GetFileName(documentFileName);
            var modelCount = hasDocument && document.Models != null
                ? document.Models.Count()
                : 0;
            var rootItemCount = hasDocument ? _searchService.GetRootItemCount(document) : 0;
            _lastKnownModelCount = modelCount;
            _lastKnownRootItemCount = rootItemCount;
            var pluginAssembly = GetPluginAssemblyFileInfo();

            return new HostStatusResponse
            {
                ProtocolVersion = ProtocolConstants.CurrentProtocolVersion,
                InstanceId = _instanceId ?? string.Empty,
                Pid = CurrentProcessId,
                NavisworksVersion = DetectNavisworksVersion(),
                HasActiveDocument = hasDocument,
                DocumentTitle = documentTitle,
                DocumentFileName = documentFileName,
                ModelCount = modelCount,
                RootItemCount = rootItemCount,
                WorkingSetMb = counters.WorkingSetMb,
                GcGen0Collections = GC.CollectionCount(0),
                GcGen1Collections = GC.CollectionCount(1),
                GcGen2Collections = GC.CollectionCount(2),
                ManagedHeapMb = Math.Round(GC.GetTotalMemory(false) / 1024.0 / 1024.0, 1),
                PrivateMemoryMb = counters.PrivateMemoryMb,
                ProcessCpuMs = counters.ProcessCpuMs,
                HandleCount = counters.HandleCount,
                PluginVersion = pluginAssembly.Version,
                PluginAssemblyPath = pluginAssembly.Path,
                PluginAssemblyLastWriteUtc = pluginAssembly.LastWriteUtc,
                PluginAssemblyLength = pluginAssembly.Length,
                // AgentHost writes centralized request diagnostics to the shared
                // temp log so the path remains valid even for unsaved models.
                HostLogFilePath = Logger.GetLogFilePath(),
                Busy = false,
                ActiveOperation = null,
                ActiveJobs = CollectActiveJobs(),
            };
        }

        private HostStatusResponse BuildBusyHostStatus()
        {
            var counters = ProcessCounters.ReadCurrent();
            var documentFileName = _lastDocumentFileName ?? string.Empty;
            var documentTitle = !string.IsNullOrWhiteSpace(_lastDiscoveryDocumentTitle)
                ? _lastDiscoveryDocumentTitle
                : (string.IsNullOrWhiteSpace(documentFileName) ? string.Empty : Path.GetFileName(documentFileName));
            var hasDocument = !string.IsNullOrWhiteSpace(documentTitle) || !string.IsNullOrWhiteSpace(documentFileName);
            var pluginAssembly = GetPluginAssemblyFileInfo();

            return new HostStatusResponse
            {
                ProtocolVersion = ProtocolConstants.CurrentProtocolVersion,
                InstanceId = _instanceId ?? string.Empty,
                Pid = CurrentProcessId,
                NavisworksVersion = DetectNavisworksVersion(),
                HasActiveDocument = hasDocument,
                DocumentTitle = documentTitle,
                DocumentFileName = documentFileName,
                ModelCount = _lastKnownModelCount,
                RootItemCount = _lastKnownRootItemCount,
                WorkingSetMb = counters.WorkingSetMb,
                GcGen0Collections = GC.CollectionCount(0),
                GcGen1Collections = GC.CollectionCount(1),
                GcGen2Collections = GC.CollectionCount(2),
                ManagedHeapMb = Math.Round(GC.GetTotalMemory(false) / 1024.0 / 1024.0, 1),
                PrivateMemoryMb = counters.PrivateMemoryMb,
                ProcessCpuMs = counters.ProcessCpuMs,
                HandleCount = counters.HandleCount,
                PluginVersion = pluginAssembly.Version,
                PluginAssemblyPath = pluginAssembly.Path,
                PluginAssemblyLastWriteUtc = pluginAssembly.LastWriteUtc,
                PluginAssemblyLength = pluginAssembly.Length,
                HostLogFilePath = Logger.GetLogFilePath(),
                Busy = true,
                ActiveOperation = _activeOperations.GetSnapshot(),
                ActiveJobs = CollectActiveJobs(),
            };
        }

        /// <summary>
        /// Memory and CPU counters that host_status reports. They change between polls, so they are read
        /// from a fresh Process object each time, which is disposed straight away instead of being left to
        /// the finalizer (host_status is polled by MCP clients).
        /// </summary>
        private struct ProcessCounters
        {
            public double WorkingSetMb;
            public double PrivateMemoryMb;
            public long ProcessCpuMs;
            public int HandleCount;

            public static ProcessCounters ReadCurrent()
            {
                using (var process = Process.GetCurrentProcess())
                {
                    return new ProcessCounters
                    {
                        WorkingSetMb = Math.Round(process.WorkingSet64 / 1024.0 / 1024.0, 1),
                        PrivateMemoryMb = Math.Round(process.PrivateMemorySize64 / 1024.0 / 1024.0, 1),
                        ProcessCpuMs = (long)process.TotalProcessorTime.TotalMilliseconds,
                        HandleCount = process.HandleCount,
                    };
                }
            }
        }

        private List<ActiveHostJobInfo> CollectActiveJobs()
        {
            var jobs = new List<ActiveHostJobInfo>();
            jobs.AddRange(_clashBatchRunService.GetActiveJobs());
            var findJob = _findItemsJobService.TryGetActiveJob();
            if (findJob != null) jobs.Add(findJob);
            var saveJob = _saveDocumentJobService.TryGetActiveJob();
            if (saveJob != null) jobs.Add(saveJob);
            var fbxJob = _fbxLevelExportJobService.TryGetActiveJob();
            if (fbxJob != null) jobs.Add(fbxJob);
            var clashReportJob = _commandService.TryGetActiveClashReportJob();
            if (clashReportJob != null) jobs.Add(clashReportJob);
            jobs.AddRange(_commandService.GetActiveSubtreeDumpJobs());
            return jobs;
        }

        private void SubscribeToApplicationEvents()
        {
            Autodesk.Navisworks.Api.Application.ActiveDocumentChanging += OnActiveDocumentChanging;
            Autodesk.Navisworks.Api.Application.ActiveDocumentChanged += OnActiveDocumentChanged;
        }

        private void UnsubscribeApplicationEvents()
        {
            Autodesk.Navisworks.Api.Application.ActiveDocumentChanging -= OnActiveDocumentChanging;
            Autodesk.Navisworks.Api.Application.ActiveDocumentChanged -= OnActiveDocumentChanged;
        }

        private void OnActiveDocumentChanging(object sender, EventArgs e)
        {
            _actions.Invalidate();
            _modelFiles.Invalidate();
            _lastKnownModelCount = 0;
            _lastKnownRootItemCount = 0;
            _clashIsolationService.ResetForDocumentChange(Autodesk.Navisworks.Api.Application.ActiveDocument);
            _modelColorSchemeService.DiscardForDocumentChange();
            _matchSessionStore.Clear();
            _searchService.InvalidateRootSearchIndex();
            _commandService.FailRunningSubtreeNameDumps("Active document changed while dump job was running.");
            _commandService.FailRunningClashReport("Active document changed while clash report was running.");
            DetachTrackedDocument();
            UpdateTrackedDocumentMetadata(null, DocumentResetTrigger.Closed);
            RefreshDiscoveryFile(null);
        }

        private void OnActiveDocumentChanged(object sender, EventArgs e)
        {
            _actions.Invalidate();
            _modelFiles.Invalidate();
            _lastKnownModelCount = 0;
            _lastKnownRootItemCount = 0;
            var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
            _clashIsolationService.DiscardForDocumentChange();
            _modelColorSchemeService.DiscardForDocumentChange();
            _matchSessionStore.Clear();
            _searchService.InvalidateRootSearchIndex();
            // Overlay world markers belong to the document they were set on; the store
            // drops them when the active document is another one (or none).
            WorldMarkerOverlayStore.OnDocumentChanged(document);
            AttachTrackedDocument(document, DocumentResetTrigger.ActiveDocumentChanged);
            RefreshDiscoveryFile(document);
        }

        private void OnTrackedDocumentFileNameChanged(object sender, EventArgs e)
        {
            _actions.Invalidate();
            _modelFiles.Invalidate();
            _lastKnownModelCount = 0;
            _lastKnownRootItemCount = 0;
            var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
            _clashIsolationService.HandleDocumentFileNameChanged(document);
            _modelColorSchemeService.HandleDocumentFileNameChanged(document);
            _worldMarkerOverlayService.HandleDocumentFileNameChanged(document);
            _matchSessionStore.Clear();
            _searchService.InvalidateRootSearchIndex();
            _commandService.FailRunningSubtreeNameDumps("Active document file name changed while dump job was running.");
            _commandService.FailRunningClashReport("Active document file name changed while clash report was running.");
            AttachTrackedDocument(document, DocumentResetTrigger.FileNameChanged);
            RefreshDiscoveryFile(document);
        }

        private void AttachTrackedDocument(Document document, DocumentResetTrigger trigger)
        {
            if (!ReferenceEquals(_trackedDocument, document))
            {
                DetachTrackedDocument();
                _trackedDocument = document;
                if (_trackedDocument != null)
                {
                    _trackedDocument.FileNameChanged += OnTrackedDocumentFileNameChanged;
                    _trackedDocument.TransactionBeginning += InvalidateDocumentActions;
                    _trackedDocument.FilesUpdating += InvalidateDocumentActions;
                    _trackedDocument.ActiveViewChanging += OnClearanceViewChanging;
                }
            }
            else
                _measureMinDistanceService.ResetCapture();

            WatchReportModels(document?.Models);
            UpdateTrackedDocumentMetadata(document, trigger);
        }

        private void WatchReportModels(DocumentModels models)
        {
            if (ReferenceEquals(_trackedReportModels, models))
                return;
            if (_trackedReportModels != null)
            {
                try { _trackedReportModels.CollectionChanged -= OnReportModelsChanged; }
                catch (Exception ex)
                {
                    Logger.Warn("Could not detach the report model collection: " + ex.Message, "AgentHost");
                }
            }
            _trackedReportModels = null;
            if (models != null)
            {
                models.CollectionChanged += OnReportModelsChanged;
                _trackedReportModels = models;
            }
        }

        private void OnClearanceViewChanging(object sender, EventArgs e)
        {
            _measureMinDistanceService.ResetCapture();
        }

        private void OnReportModelsChanged(object sender, EventArgs e)
        {
            // Saving an FBX export's staging NWD also raises this event without changing the loaded model.
            if (!_fbxLevelExportJobService.IsPublishingCopy)
            {
                _measureMinDistanceService.ResetCapture();
                _commandService.FailRunningClashReport("The loaded model collection changed.");
                _actions.Invalidate();
                _modelFiles.Invalidate();
            }
        }

        private void DetachTrackedDocument()
        {
            _measureMinDistanceService.ResetCapture();
            WatchReportModels(null);
            if (_trackedDocument != null)
            {
                _trackedDocument.FileNameChanged -= OnTrackedDocumentFileNameChanged;
                _trackedDocument.TransactionBeginning -= InvalidateDocumentActions;
                _trackedDocument.FilesUpdating -= InvalidateDocumentActions;
                _trackedDocument.ActiveViewChanging -= OnClearanceViewChanging;
                _trackedDocument = null;
            }
        }

        private void UpdateTrackedDocumentMetadata(Document document, DocumentResetTrigger trigger)
        {
            _lastDocumentFileName = document == null
                ? string.Empty
                : document.FileName ?? string.Empty;
            // Called on the UI thread at startup and on document/file-name changes.
            // Pipe requests consume only this managed snapshot.
            var documentKey = string.IsNullOrWhiteSpace(_lastDocumentFileName)
                ? (document == null ? string.Empty : document.Title ?? string.Empty)
                : _lastDocumentFileName;
            var reset = DocumentInstanceTracker.ShouldReset(AgentRuntime.CurrentDocumentKey, documentKey, trigger);
            Logger.Info(DocumentInstanceTracker.LogLine(AgentRuntime.CurrentDocumentKey, documentKey, trigger), "AgentHost");
            AgentRuntime.CurrentDocumentKey = documentKey;
            if (reset)
                AgentRuntime.ProtectedModeApprovals.DocumentChanged(documentKey);
        }
    }
}
