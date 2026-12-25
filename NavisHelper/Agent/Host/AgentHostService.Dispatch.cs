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

        private void HandleRequest(NamedPipeServerStream server, JObject requestObject, string requestId,
            RequestGateLease requestGateLease, ApprovalTicket approvalTicket, ActiveOperationLease operationLease)
        {
            var command = requestObject.Value<string>("command");
            var instanceId = requestObject.Value<string>("instance_id");
            var payloadToken = requestObject["payload"];
            var timeoutMs = ClampTimeoutMs(requestObject.Value<int?>("timeout_ms"));

            if (string.IsNullOrWhiteSpace(requestId))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "request_id is required.");
            if (string.IsNullOrWhiteSpace(command))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "command is required.");
            if (string.Equals(command, HostCommandNames.PrintCurrentView, StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(instanceId))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "print_current_view requires explicit instance_id.");
            if (!string.IsNullOrWhiteSpace(instanceId) && !string.Equals(instanceId, _instanceId, StringComparison.OrdinalIgnoreCase))
                throw new AgentCommandException(ErrorCodes.InstanceNotFound, "The request targets another Navisworks instance.");
            if (_uiContext == null && _uiControl == null)
                throw new AgentCommandException(ErrorCodes.HostUiContextUnavailable, "UI synchronization context is not available.");

            var startedAt = Stopwatch.StartNew();
            var dispatcher = GetUiDispatcherLabel();

            object payload = InvokeOnUiThread<object>(() =>
            {
                if (operationLease != null && operationLease.Token.IsCancellationRequested)
                    throw new AgentCommandException(ErrorCodes.OperationCancelled, "The operation was cancelled before UI dispatch.");

                // Read before any document work: this is the wait for the UI thread, which
                // is what separates a starved dispatcher from a slow command.
                var uiWaitMs = startedAt.ElapsedMilliseconds;

                var document = Autodesk.Navisworks.Api.Application.ActiveDocument;
                // Final protected-mode check on the UI thread, right before the command runs.
                if (approvalTicket == null)
                    throw new AgentCommandException(ErrorCodes.ApprovalRequired,
                        "The request carries no approval ticket.");
                if (approvalTicket.RequiresApproval)
                {
                    var documentKey = document == null ? string.Empty : document.FileName ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(documentKey))
                        documentKey = document == null ? string.Empty : document.Title ?? string.Empty;
                    if (!AgentRuntime.ProtectedModeApprovals.Confirm(approvalTicket, documentKey))
                        throw new AgentCommandException(ErrorCodes.ApprovalRequired,
                            "The document changed or the approval was revoked; ask the user to approve again.");
                }
                RefreshDiscoveryFile(document);
                Logger.Info(
                    HostRequestLogLines.OperationStart(
                        requestId,
                        command,
                        timeoutMs,
                        dispatcher,
                        GetDocumentTitleForLog(document),
                        GetSelectedItemCountForLog(document),
                        BuildPayloadSummaryForLog(payloadToken),
                        uiWaitMs),
                    "AgentHost");

                // The client stops waiting at timeoutMs; serializing the reply and
                // writing the frame need the reserve. The deadline is measured on
                // the request's own clock, which already counts the UI wait, so it
                // is not reduced by the time elapsed so far.
                var reserveMs = Math.Max(2000, timeoutMs / 10);
                var budgetMs = timeoutMs - reserveMs;
                using (HostRequestDeadline.Begin(
                    budgetMs,
                    () => startedAt.ElapsedMilliseconds,
                    operationLease == null ? CancellationToken.None : operationLease.Token,
                    operationLease == null ? (Action<int, int>)null : operationLease.UpdateProgress))
                {
                    if (string.Equals(command, HostCommandNames.FindItems, StringComparison.OrdinalIgnoreCase))
                    {
                        EnsureDocument(document);
                        var request = DeserializePayload<FindItemsRequest>(payloadToken);
                        return _searchService.FindItems(document, request, _matchSessionStore, timeoutMs);
                    }

                    object routedPayload;
                    // Every router handler, including close preparation/save/discard,
                    // executes inside this UI-dispatched callback.
                    if (_commandRouter.TryDispatch(command, document, payloadToken, EnsureDocument, out routedPayload))
                        return routedPayload;
                }

                throw new AgentCommandException(ErrorCodes.SchemaViolation, "Unsupported command: " + command);
            }, timeoutMs, requestGateLease, requestId, command, startedAt, operationLease);

            startedAt.Stop();

            bool responseTruncated;
            var responseJson = BuildSuccessResponseJson(requestId, startedAt.ElapsedMilliseconds, payload, out responseTruncated);
            RecordOperationCompleted(requestId, command, startedAt.ElapsedMilliseconds, payload, responseTruncated);

            Logger.Info(HostRequestLogLines.Completed(requestId, command, startedAt.ElapsedMilliseconds), "AgentHost");
            if (CloseNavisworksReplyDelivery.IsCommittedClose(payload))
            {
                CloseNavisworksReplyDelivery.Deliver(
                    () => WriteFrame(server, responseJson),
                    () => WaitForCloseResponseDrain(server),
                    ScheduleNavisworksExit);
            }
            else
                WriteFrame(server, responseJson);
        }

        private static void WaitForCloseResponseDrain(NamedPipeServerStream server)
        {
            try
            {
                server.WaitForPipeDrain();
            }
            catch (Exception ex)
            {
                Logger.Error(
                    "Could not confirm close_navisworks response drain; keeping the delayed exit fallback: " + ex.Message,
                    "CloseNavisworks");
            }
        }

        private void ScheduleNavisworksExit()
        {
            var uiContext = _uiContext;
            var uiControl = uiContext == null ? GetAttachedControl() : null;
            Task.Run(async () =>
            {
                await Task.Delay(250).ConfigureAwait(false);
                try
                {
                    if (uiContext != null)
                    {
                        uiContext.Post(_ => NavisworksApplicationCloseService.ExecuteScheduledExit(), null);
                    }
                    else if (uiControl != null && !uiControl.IsDisposed && uiControl.IsHandleCreated)
                    {
                        uiControl.BeginInvoke(new Action(NavisworksApplicationCloseService.ExecuteScheduledExit));
                    }
                    else
                    {
                        Logger.Error("Scheduled Navisworks exit lost its UI dispatcher.", "CloseNavisworks");
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error("Could not dispatch scheduled Navisworks exit: " + ex, "CloseNavisworks");
                }
            });
        }

        private void PostToUi(Action action)
        {
            if (action == null)
                return;
            var context = _uiContext;
            var control = context == null ? GetAttachedControl() : null;
            if (context != null)
                context.Post(_ => action(), null);
            else if (control != null && !control.IsDisposed && control.IsHandleCreated)
                control.BeginInvoke(action);
            else
                throw new AgentCommandException(ErrorCodes.HostUiContextUnavailable, "Could not schedule asynchronous clash work: UI dispatcher is unavailable.");
        }

        private static void ValidateProtocolVersion(string protocolVersion)
        {
            if (string.IsNullOrWhiteSpace(protocolVersion))
                return;

            if (!string.Equals(protocolVersion.Trim(), ProtocolConstants.CurrentProtocolVersion, StringComparison.Ordinal))
            {
                throw new AgentCommandException(
                    ErrorCodes.SchemaViolation,
                    "protocol_version mismatch. Client sent " + protocolVersion.Trim() + ", host expects " + ProtocolConstants.CurrentProtocolVersion + ".");
            }
        }

        private void HandleRequestGateBypass(NamedPipeServerStream server, JObject requestObject, string requestId)
        {
            var command = requestObject.Value<string>("command");
            var instanceId = requestObject.Value<string>("instance_id");
            var payloadToken = requestObject["payload"];
            var startedAt = Stopwatch.StartNew();

            if (string.IsNullOrWhiteSpace(requestId))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "request_id is required.");
            if (string.IsNullOrWhiteSpace(command))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "command is required.");
            if (!string.IsNullOrWhiteSpace(instanceId) && !string.Equals(instanceId, _instanceId, StringComparison.OrdinalIgnoreCase))
                throw new AgentCommandException(ErrorCodes.InstanceNotFound, "The request targets another Navisworks instance.");

            object payload;
            switch (HostRequestPolicy.GetRequestGateBypassKind(command))
            {
                case HostRequestGateBypassKind.ClashReportStatus:
                    payload = _commandService.ClashReportStatus(DeserializePayload<ClashReportStatusRequest>(payloadToken));
                    break;
                case HostRequestGateBypassKind.LastOperationStatus:
                    payload = GetLastOperationStatus(DeserializePayload<LastOperationStatusRequest>(payloadToken));
                    break;
                case HostRequestGateBypassKind.CancelClashReport:
                    payload = _commandService.CancelClashReport(DeserializePayload<CancelClashReportRequest>(payloadToken));
                    break;
                case HostRequestGateBypassKind.CancelSubtreeNamesDump:
                    payload = AttachInstanceId(_commandService.CancelSubtreeNamesDump(DeserializePayload<CancelSubtreeNamesDumpRequest>(payloadToken)));
                    break;
                case HostRequestGateBypassKind.ClashRunStatus:
                    payload = _clashBatchRunService.Status(DeserializePayload<ClashRunStatusRequest>(payloadToken));
                    break;
                case HostRequestGateBypassKind.CancelClashRun:
                    payload = _clashBatchRunService.Cancel(DeserializePayload<CancelClashRunRequest>(payloadToken));
                    break;
                case HostRequestGateBypassKind.SaveDocumentStatus:
                    payload = AttachInstanceId(_saveDocumentJobService.Status(DeserializePayload<SaveDocumentStatusRequest>(payloadToken)));
                    break;
                case HostRequestGateBypassKind.FbxLevelExportStatus:
                    payload = AttachInstanceId(_fbxLevelExportJobService.Status(DeserializePayload<FbxLevelExportStatusRequest>(payloadToken)));
                    break;
                case HostRequestGateBypassKind.CancelFbxLevelExport:
                    payload = AttachInstanceId(_fbxLevelExportJobService.Cancel(DeserializePayload<CancelFbxLevelExportRequest>(payloadToken)));
                    break;
                case HostRequestGateBypassKind.FindItemsJobStatus:
                    payload = AttachInstanceId(_findItemsJobService.Status(DeserializePayload<FindItemsJobStatusRequest>(payloadToken)));
                    break;
                case HostRequestGateBypassKind.CancelFindItemsJob:
                    payload = AttachInstanceId(_findItemsJobService.Cancel(DeserializePayload<CancelFindItemsJobRequest>(payloadToken)));
                    break;
                case HostRequestGateBypassKind.CancelCurrentOperation:
                    var cancelRequest = DeserializePayload<CancelCurrentOperationRequest>(payloadToken);
                    var cancelResponse = _activeOperations.RequestCancel(cancelRequest?.RequestId, cancelRequest?.Reason);
                    cancelResponse.InstanceId = _instanceId ?? string.Empty;
                    payload = cancelResponse;
                    break;
                default:
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "Unsupported request gate bypass command: " + command);
            }

            startedAt.Stop();
            bool responseTruncated;
            var responseJson = BuildSuccessResponseJson(requestId, startedAt.ElapsedMilliseconds, payload, out responseTruncated);
            RecordOperationCompleted(requestId, command, startedAt.ElapsedMilliseconds, payload, responseTruncated);

            Logger.Info(HostRequestLogLines.BypassCompleted(requestId, command, startedAt.ElapsedMilliseconds), "AgentHost");
            WriteFrame(server, responseJson);
        }

        private T InvokeOnUiThread<T>(Func<T> callback, int timeoutMs, RequestGateLease requestGateLease, string requestId, string command, Stopwatch startedAt, ActiveOperationLease operationLease)
        {
            var uiContext = _uiContext;
            // A WPF dispatcher captured by RibbonLoader is the actual Navisworks
            // UI context. The fallback control exists only for headless startup.
            var uiControl = uiContext == null ? GetAttachedControl() : null;

            if (uiContext == null && uiControl == null)
                throw new AgentCommandException(ErrorCodes.HostUiContextUnavailable, "UI synchronization context is not available.");

            if (uiContext != null && SynchronizationContext.Current == uiContext)
                return callback();

            if (uiControl != null)
            {
                if (!uiControl.IsHandleCreated)
                    throw new AgentCommandException(ErrorCodes.HostUiContextUnavailable, "UI control dispatcher handle is not available.");

                if (!uiControl.InvokeRequired)
                    return callback();

                T resultFromControl = default(T);
                var controlCompletion = new TaskCompletionSource<T>();
                var controlAdmission = new UiCallbackAdmission();
                try
                {
                    uiControl.BeginInvoke(new Action(() =>
                    {
                        if (!controlAdmission.TryStart())
                        {
                            controlCompletion.TrySetCanceled();
                            return;
                        }
                        try
                        {
                            resultFromControl = callback();
                            controlCompletion.TrySetResult(resultFromControl);
                        }
                        catch (Exception ex)
                        {
                            controlCompletion.TrySetException(ex);
                        }
                    }));
                }
                catch (ObjectDisposedException)
                {
                    ClearDisposedControl(uiControl);
                    uiControl = null;
                }
                catch (InvalidOperationException)
                {
                    ClearDisposedControl(uiControl);
                    uiControl = null;
                }

                if (uiControl != null)
                {
                    try
                    {
                        if (!controlCompletion.Task.Wait(timeoutMs))
                        {
                            operationLease?.RequestCancel("host_timeout");
                            if (controlAdmission.TryAbandon())
                            {
                                var message = "The request exceeded the timeout of " + timeoutMs + " ms and was not executed.";
                                RecordOperationFailed(requestId, command, ErrorCodes.RequestTimeout, message);
                                throw new AgentCommandException(ErrorCodes.RequestTimeout, message);
                            }
                            var dispatcherControl = uiControl;
                            RecordDeferredOperationCompletion(controlCompletion.Task, requestId, command, startedAt);
                            requestGateLease.DeferRelease(
                                controlCompletion.Task,
                                timeoutMs + DeferredGateReleaseGraceMs,
                                requestId,
                                command,
                                () => IsDispatcherControlUnavailable(dispatcherControl),
                                () => RecordOperationFailed(
                                    requestId,
                                    command,
                                    ErrorCodes.HostUiContextUnavailable,
                                    "UI callback did not complete because the dispatcher control is no longer available."));
                            throw new AgentCommandException(ErrorCodes.RequestTimeout, "The request exceeded the timeout of " + timeoutMs + " ms.");
                        }

                        return controlCompletion.Task.GetAwaiter().GetResult();
                    }
                    catch (AggregateException ex) when (ex.InnerException is AgentCommandException)
                    {
                        throw ex.InnerException;
                    }
                }
            }

            if (uiContext == null)
                throw new AgentCommandException(ErrorCodes.HostUiContextUnavailable, "UI synchronization context is not available.");

            T result = default(T);
            var completion = new TaskCompletionSource<T>();
            var admission = new UiCallbackAdmission();

            uiContext.Post(_ =>
            {
                if (!admission.TryStart())
                {
                    completion.TrySetCanceled();
                    return;
                }
                try
                {
                    result = callback();
                    completion.TrySetResult(result);
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            }, null);

            try
            {
                if (!completion.Task.Wait(timeoutMs))
                {
                    operationLease?.RequestCancel("host_timeout");
                    if (admission.TryAbandon())
                    {
                        var message = "The request exceeded the timeout of " + timeoutMs + " ms and was not executed.";
                        RecordOperationFailed(requestId, command, ErrorCodes.RequestTimeout, message);
                        throw new AgentCommandException(ErrorCodes.RequestTimeout, message);
                    }
                    RecordDeferredOperationCompletion(completion.Task, requestId, command, startedAt);
                    requestGateLease.DeferRelease(completion.Task, timeoutMs + DeferredGateReleaseGraceMs, requestId, command);
                    throw new AgentCommandException(ErrorCodes.RequestTimeout, "The request exceeded the timeout of " + timeoutMs + " ms.");
                }

                return completion.Task.GetAwaiter().GetResult();
            }
            catch (AggregateException ex) when (ex.InnerException is AgentCommandException)
            {
                throw ex.InnerException;
            }
        }

        private DumpSubtreeNamesJobStatusResponse AttachInstanceId(DumpSubtreeNamesJobStatusResponse response)
        {
            if (response != null)
                response.InstanceId = _instanceId ?? string.Empty;
            return response;
        }

        private StartSaveDocumentResponse AttachInstanceId(StartSaveDocumentResponse response)
        {
            if (response != null)
                response.InstanceId = _instanceId ?? string.Empty;
            return response;
        }

        private FbxLevelExportStatusResponse AttachInstanceId(FbxLevelExportStatusResponse response)
        {
            if (response != null)
                response.InstanceId = _instanceId ?? string.Empty;
            return response;
        }

        private FindItemsJobStatusResponse AttachInstanceId(FindItemsJobStatusResponse response)
        {
            if (response != null)
                response.InstanceId = _instanceId ?? string.Empty;
            return response;
        }

        private SaveDocumentStatusResponse AttachInstanceId(SaveDocumentStatusResponse response)
        {
            if (response != null)
                response.InstanceId = _instanceId ?? string.Empty;
            return response;
        }

        private Control GetAttachedControl()
        {
            var uiControl = _uiControl;
            if (uiControl == null)
                return null;

            if (uiControl.IsDisposed)
            {
                ClearDisposedControl(uiControl);
                return null;
            }

            if (uiControl.IsHandleCreated)
                return uiControl;

            return null;
        }

        private static bool IsDispatcherControlUnavailable(Control uiControl)
        {
            if (uiControl == null)
                return true;

            try
            {
                return uiControl.IsDisposed || !uiControl.IsHandleCreated;
            }
            catch (ObjectDisposedException)
            {
                return true;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }

        private void ClearDisposedControl(Control disposedControl)
        {
            if (disposedControl == null)
                return;

            lock (_listenerSync)
            {
                if (ReferenceEquals(_uiControl, disposedControl) && _uiControl.IsDisposed)
                {
                    _uiControl = null;
                    Logger.Info("Disposed UI control dispatcher cleared.", "AgentHost");
                }
            }
        }

        private static T DeserializePayload<T>(JToken payloadToken)
        {
            if (payloadToken == null || payloadToken.Type == JTokenType.Null)
                return Activator.CreateInstance<T>();

            return payloadToken.ToObject<T>(JsonDeserializer);
        }

        private void EnsureDocument(Document document)
        {
            if (document == null)
                throw new AgentCommandException(ErrorCodes.NoActiveDocument, "There is no active document.");
        }

        private static int ClampTimeoutMs(int? timeoutMs)
        {
            var value = timeoutMs.GetValueOrDefault(60000);
            if (value < 1)
                return 1;
            if (value > ProtocolConstants.MaximumHostRequestTimeoutMilliseconds)
                return ProtocolConstants.MaximumHostRequestTimeoutMilliseconds;
            return value;
        }
    }
}
