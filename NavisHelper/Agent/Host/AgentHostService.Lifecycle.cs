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
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;
using NavisHelper.Agent.Session;
using NavisHelper.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace NavisHelper.Agent.Host
{
    internal sealed partial class AgentHostService : IDisposable
    {

        public void Start(SynchronizationContext uiContext)
        {
            if (uiContext == null)
                throw new ArgumentNullException(nameof(uiContext));

            lock (_listenerSync)
            {
                if (_isStarted)
                    return;

                try
                {
                    _uiContext = uiContext;
                    _uiControl = null;
                    _shutdownCts = new CancellationTokenSource();

                    var startedAt = DateTime.UtcNow;
                    var version = DetectNavisworksVersion();
                    var pid = CurrentProcessId;
                    _startedAtUtc = startedAt;
                    _processStartedAtUtc = GetCurrentProcessStartTimeUtc();

                    _instanceId = string.Format("nw-{0}-{1}-{2:yyyyMMddTHHmmssZ}", version, pid, startedAt);
                    _pipeName = "navishelper-mcp-" + pid;
                    _discoveryFilePath = Path.Combine(GetInstancesDirectory(), _instanceId + ".json");

                    CleanupOwnStaleDiscoveryFiles(pid);
                    SubscribeToApplicationEvents();
                    AttachTrackedDocument(Autodesk.Navisworks.Api.Application.ActiveDocument, DocumentResetTrigger.ActiveDocumentChanged);

                    for (var index = 0; index < ListenerSlots; index++)
                    {
                        StartListener();
                    }

                    WriteDiscoveryFile(GetDocumentTitleSafe());
                    _isStarted = true;
                    Logger.Info("AgentHost started. Pipe=" + _pipeName + " " + GetLoadedAssemblyInfo(), "AgentHost");
                }
                catch
                {
                    RollbackFailedStart();
                    throw;
                }
            }
        }

        public void Start(Control uiControl)
        {
            if (uiControl == null)
                throw new ArgumentNullException(nameof(uiControl));

            lock (_listenerSync)
            {
                if (_isStarted)
                    return;

                try
                {
                    _uiContext = null;
                    _uiControl = uiControl;
                    _shutdownCts = new CancellationTokenSource();

                    var startedAt = DateTime.UtcNow;
                    var version = DetectNavisworksVersion();
                    var pid = CurrentProcessId;
                    _startedAtUtc = startedAt;
                    _processStartedAtUtc = GetCurrentProcessStartTimeUtc();

                    _instanceId = string.Format("nw-{0}-{1}-{2:yyyyMMddTHHmmssZ}", version, pid, startedAt);
                    _pipeName = "navishelper-mcp-" + pid;
                    _discoveryFilePath = Path.Combine(GetInstancesDirectory(), _instanceId + ".json");

                    CleanupOwnStaleDiscoveryFiles(pid);
                    SubscribeToApplicationEvents();
                    AttachTrackedDocument(Autodesk.Navisworks.Api.Application.ActiveDocument, DocumentResetTrigger.ActiveDocumentChanged);

                    for (var index = 0; index < ListenerSlots; index++)
                    {
                        StartListener();
                    }

                    WriteDiscoveryFile(GetDocumentTitleSafe());
                    _isStarted = true;
                    Logger.Info("AgentHost started. Pipe=" + _pipeName + " " + GetLoadedAssemblyInfo(), "AgentHost");
                }
                catch
                {
                    RollbackFailedStart();
                    throw;
                }
            }
        }

        private void RollbackFailedStart()
        {
            _isStarted = false;
            var shutdownCts = _shutdownCts;
            _shutdownCts = null;
            if (shutdownCts != null)
                RunFailedStartRollbackStep(() => shutdownCts.Cancel(), "listener cancellation");

            foreach (var listener in _listeners.ToArray())
                RunFailedStartRollbackStep(() => listener.Dispose(), "pipe listener");
            _listeners.Clear();

            RunFailedStartRollbackStep(UnsubscribeApplicationEvents, "application events");
            RunFailedStartRollbackStep(DetachTrackedDocument, "tracked document");
            RunFailedStartRollbackStep(DeleteDiscoveryFile, "discovery file");
            if (shutdownCts != null)
                RunFailedStartRollbackStep(() => shutdownCts.Dispose(), "cancellation source");

            _uiContext = null;
            _uiControl = null;
            _lastDocumentFileName = string.Empty;
            _lastDiscoveryDocumentTitle = string.Empty;
        }

        private static void RunFailedStartRollbackStep(Action step, string resource)
        {
            try
            {
                step();
            }
            catch (Exception ex)
            {
                Logger.Warn("Could not clean up " + resource + " after failed agent host start: " + ex.Message, "AgentHost");
            }
        }

        private static int _listenerDisposeFailureLogged;

        public void Stop()
        {
            lock (_listenerSync)
            {
                if (!_isStarted)
                    return;

                _shutdownCts.Cancel();

                foreach (var listener in _listeners.ToArray())
                {
                    try
                    {
                        listener.Dispose();
                    }
                    catch (Exception ex)
                    {
                        // Log only the first failure per process; later failures are not logged.
                        if (Interlocked.Exchange(ref _listenerDisposeFailureLogged, 1) == 0)
                            Logger.Warn("Could not dispose agent pipe listener during shutdown: " + ex.Message, "AgentHost");
                    }
                }

                _listeners.Clear();
                _matchSessionStore.Clear();
                _searchService.InvalidateRootSearchIndex();
                _commandService.FailRunningSubtreeNameDumps("Agent host stopped while dump job was running.");
                _commandService.FailRunningClashReport("Agent host stopped while clash report was running.");
                StopBackgroundJobsForShutdown();
                _clashIsolationService.ResetForDocumentChange(Autodesk.Navisworks.Api.Application.ActiveDocument);
                _modelColorSchemeService.DiscardForDocumentChange();
                DetachTrackedDocument();
                UnsubscribeApplicationEvents();
                DeleteDiscoveryFile();

                _shutdownCts.Dispose();
                _shutdownCts = null;
                _uiContext = null;
                _uiControl = null;
                _lastDocumentFileName = string.Empty;
                _lastDiscoveryDocumentTitle = string.Empty;
                _isStarted = false;

                Logger.Info("AgentHost stopped.", "AgentHost");
            }
        }

        /// <summary>
        /// Requests cooperative cancellation of every host-owned background job on Navisworks exit or plugin
        /// unload. Nothing here waits: each job's next posted step or timer tick sees the flag and returns
        /// without touching a document, and a pending save is dropped before it starts.
        /// </summary>
        private void StopBackgroundJobsForShutdown()
        {
            const string reason = "Agent host stopped while the job was running.";
            RunShutdownStep(() => _clashBatchRunService.CancelAllForShutdown(reason), "clash run");
            RunShutdownStep(() => _findItemsJobService.CancelForShutdown(reason), "find_items");
            RunShutdownStep(() => _saveDocumentJobService.CancelForShutdown(reason), "save");
            RunShutdownStep(() => _fbxLevelExportJobService.CancelForShutdown(reason), "item export");
        }

        private static void RunShutdownStep(Action step, string jobKind)
        {
            try
            {
                step();
            }
            catch (Exception ex)
            {
                // One job kind failing to stop must not keep the host from shutting down the others.
                Logger.Warn("Could not cancel the " + jobKind + " job during shutdown: " + ex.Message, "AgentHost");
            }
        }

        public void AttachSynchronizationContext(SynchronizationContext uiContext)
        {
            if (uiContext == null)
                return;

            lock (_listenerSync)
            {
                _uiContext = uiContext;
                _uiControl = null;
                Logger.Info("AgentHost synchronization context updated and preferred over the background control dispatcher.", "AgentHost");
            }
        }

        public void AttachControl(Control uiControl)
        {
            if (uiControl == null)
                return;

            lock (_listenerSync)
            {
                _uiControl = uiControl;
                Logger.Info("AgentHost control dispatcher attached.", "AgentHost");
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
