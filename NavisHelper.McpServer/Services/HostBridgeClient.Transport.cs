using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.McpServer.Services;

internal sealed partial class HostBridgeClient
{
    private static async Task TrySendBestEffortCancelAsync(InstanceDiscoveryRecord record, string requestId, string reason)
    {
        if (record == null || string.IsNullOrWhiteSpace(record.PipeName) || string.IsNullOrWhiteSpace(requestId))
            return;

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var cancelClient = new NamedPipeClientStream(".", record.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await cancelClient.ConnectAsync(cts.Token).ConfigureAwait(false);
            VerifyConnectedPipeServer(cancelClient, record);
            var cancelRequestId = "cancel-" + Guid.NewGuid().ToString("N");
            var payload = new CancelCurrentOperationRequest { RequestId = requestId, Reason = reason };
            var requestJson = HostRequestEnvelope.Build(cancelRequestId, record.InstanceId,
                HostCommandNames.CancelCurrentOperation, 2000, payload, McpSessionIdentity.Id, "auto-cancel");
            await WriteFrameAsync(cancelClient, requestJson, cts.Token).ConfigureAwait(false);
            await ReadFrameAsync(cancelClient, cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort cancellation on timeout/disconnect: never throw on the fire-and-forget path.
        }
    }

    internal static JsonSerializerOptions RequestJsonOptions => JsonOptions;

    // Printer submissions need the transport dispatch boundary to distinguish an uncertain outcome from a local failure.
    public async Task<PrintCurrentViewResponse> PrintCurrentViewAsync(
        PrintCurrentViewRequest request, CancellationToken cancellationToken, HostTargetOptions target)
    {
        if (string.IsNullOrWhiteSpace(target?.InstanceId) || target.InstanceId != target.InstanceId.Trim())
            throw new HostCallException(ErrorCodes.SchemaViolation, "print_current_view requires an explicit instanceId.");
        return await SendPrintOnceAsync(request, track => CallHostAsync<PrintCurrentViewResponse>(
            HostCommandNames.PrintCurrentView, request, cancellationToken, target, trackSubmission: track)).ConfigureAwait(false);
    }

    internal static async Task<PrintCurrentViewResponse> SendPrintOnceAsync(
        PrintCurrentViewRequest request, Func<Action<bool>, Task<PrintCurrentViewResponse>> send)
    {
        var dispatched = false;
        try
        {
            var response = await send(value => dispatched = value).ConfigureAwait(false);
            if (response.PrinterName == request.PrinterName && response.Apply == request.Apply &&
                (request.Apply ? response.SubmissionState is "submitted" or "unknown" : response.SubmissionState == "preview"))
                return response;
            throw new InvalidDataException("Invalid print submission response.");
        }
        catch (Exception) when (dispatched && request.Apply)
        {
            return new PrintCurrentViewResponse { PrinterName = request.PrinterName, Apply = true, SubmissionState = "unknown" };
        }
    }

    private async Task<TResponse> CallHostAsync<TResponse>(string command, object payload, CancellationToken cancellationToken,
        HostTargetOptions target = null, int timeoutMs = DefaultTimeoutMs, Action<bool> trackSubmission = null)
    {
        var stopwatch = Stopwatch.StartNew();
        InstanceDiscoveryRecord record = null;
        var hostBusyRetryCount = 0;
        var effectiveTimeoutMs = Math.Max(HostTimeoutMarginMs + 1, timeoutMs);

        while (true)
        {
            var requestId = "req-" + Guid.NewGuid().ToString("N");

            try
            {
                var allowAutoRebind =
                    HostTargetResolver.IsSafeReadOnlyRebindCommand(command) &&
                    !HostTargetResolver.PayloadCarriesRuntimeHandle(payload);
                var resolution = ResolveTargetHostWithRecovery(target, allowAutoRebind);
                record = resolution.Record;
                if (!string.IsNullOrWhiteSpace(resolution.AutoRebindWarning))
                {
                    _callLogger.Log(new
                    {
                        event_name = "instance_auto_rebind",
                        timestamp_utc = DateTime.UtcNow,
                        command = command,
                        request_id = requestId,
                        requested_instance_id = resolution.AutoReboundFromInstanceId,
                        rebound_instance_id = record.InstanceId,
                        document_title = record.DocumentTitle,
                        pid = record.Pid,
                        navisworks_version = record.NavisworksVersion,
                    });
                }
                var remainingTimeoutMs = effectiveTimeoutMs - (int)stopwatch.ElapsedMilliseconds;
                if (remainingTimeoutMs <= HostTimeoutMarginMs)
                    throw new HostCallException(ErrorCodes.RequestTimeout, "Navisworks host did not become available within " + effectiveTimeoutMs + " ms.");

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(remainingTimeoutMs));
                using var connectCts = _connectTimeout.HasValue
                    ? CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token)
                    : null;
                connectCts?.CancelAfter(_connectTimeout.Value);

                using var client = new NamedPipeClientStream(
                    ".",
                    record.PipeName,
                    PipeDirection.InOut,
                    PipeOptions.Asynchronous);

                try
                {
                    await client.ConnectAsync((connectCts ?? timeoutCts).Token).ConfigureAwait(false);
                    VerifyConnectedPipeServer(client, record);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    TryDeleteStaleRecord(record);
                    throw new HostCallException(ErrorCodes.TransportConnectFailed, "Timed out while connecting to Navisworks host.");
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    TryDeleteStaleRecord(record);
                    throw new HostCallException(ErrorCodes.TransportConnectFailed, "Unable to connect to Navisworks host.");
                }

                var hostTimeoutMs = Math.Max(1, remainingTimeoutMs - HostTimeoutMarginMs);
                var requestJson = HostRequestEnvelope.Build(requestId, record.InstanceId,
                    command, hostTimeoutMs, payload, McpSessionIdentity.Id, _callLogger.ClientName);

                string responseJson;
                try
                {
                    timeoutCts.Token.ThrowIfCancellationRequested();
                    trackSubmission?.Invoke(true);
                    await WriteFrameAsync(client, requestJson, timeoutCts.Token).ConfigureAwait(false);
                    responseJson = await ReadFrameAsync(client, timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    if (!HostRequestPolicy.IsRequestGateBypassCommand(command))
                        _ = TrySendBestEffortCancelAsync(record, requestId, "client_timeout");
                    throw new HostCallException(ErrorCodes.RequestTimeout, "Navisworks host did not respond within " + effectiveTimeoutMs + " ms.");
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    if (!HostRequestPolicy.IsRequestGateBypassCommand(command))
                        _ = TrySendBestEffortCancelAsync(record, requestId, "client_cancelled");
                    throw;
                }
                catch (IOException ex)
                {
                    // EndOfStreamException is an IOException too: both mean Navisworks closed the pipe mid-call.
                    throw new HostCallException(ErrorCodes.TransportConnectFailed,
                        DescribeLostConnection(record, InstanceDiscoveryStore.IsProcessGone(record, _probeHostProcess)), ex);
                }

                using var responseDocument = JsonDocument.Parse(responseJson);
                var root = responseDocument.RootElement;
                ValidateResponseProtocolVersion(root);

                var ok = root.GetProperty("ok").GetBoolean();
                if (!ok)
                {
                    var failure = ReadHostFailure(root, requestId, trackSubmission);
                    if (CanRetryBusy(command, failure.ErrorCode))
                    {
                        var retryDelayMs = GetHostBusyRetryDelayMs(hostBusyRetryCount);
                        if (stopwatch.ElapsedMilliseconds + retryDelayMs < effectiveTimeoutMs - HostTimeoutMarginMs)
                        {
                            hostBusyRetryCount++;
                            _callLogger.Log(new
                            {
                                event_name = "host_busy_retry",
                                timestamp_utc = DateTime.UtcNow,
                                command = command,
                                request_id = requestId,
                                retry_count = hostBusyRetryCount,
                                delay_ms = retryDelayMs,
                                elapsed_ms = stopwatch.ElapsedMilliseconds,
                                instance_id = record.InstanceId,
                                pipe_name = record.PipeName,
                                pid = record.Pid,
                                navisworks_version = record.NavisworksVersion,
                                document_title = record.DocumentTitle,
                                plugin_version = record.PluginVersion,
                                plugin_assembly_path = record.PluginAssemblyPath,
                                plugin_assembly_last_write_utc = record.PluginAssemblyLastWriteUtc,
                                plugin_assembly_length = record.PluginAssemblyLength,
                            });

                            await Task.Delay(retryDelayMs, cancellationToken).ConfigureAwait(false);
                            continue;
                        }
                    }

                    throw failure;
                }

                var responseRequestId = GetRequiredString(root, "request_id");
                if (!string.Equals(requestId, responseRequestId, StringComparison.Ordinal))
                    throw new HostCallException(ErrorCodes.SchemaViolation, "request_id mismatch.");

                if (!root.TryGetProperty("payload", out var payloadElement) || payloadElement.ValueKind == JsonValueKind.Null)
                {
                    var emptyResponse = Activator.CreateInstance<TResponse>();
                    HostTargetResolver.TryAppendWarning(emptyResponse, resolution.AutoRebindWarning);
                    stopwatch.Stop();
                    _callLogger.LogHostCall(command, requestId, record, stopwatch.ElapsedMilliseconds, "ok", null, null, ResponseSummaryFormatter.Build(emptyResponse));
                    return emptyResponse;
                }

                var response = payloadElement.Deserialize<TResponse>(JsonOptions);
                if (response == null)
                    throw new HostCallException(ErrorCodes.SchemaViolation, "Empty payload.");

                HostTargetResolver.TryAppendWarning(response, resolution.AutoRebindWarning);
                stopwatch.Stop();
                _callLogger.LogHostCall(command, requestId, record, stopwatch.ElapsedMilliseconds, "ok", null, null, ResponseSummaryFormatter.Build(response));
                return response;
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                var callStatus = cancellationToken.IsCancellationRequested ? "cancelled" : "error";
                _callLogger.LogHostCall(
                    command, requestId, record, stopwatch.ElapsedMilliseconds, callStatus, McpToolErrors.ExtractErrorCode(ex), ex.Message, null);
                throw;
            }
        }
    }

    // The request had already been sent, so the text must not promise that nothing was done.
    internal static string DescribeLostConnection(InstanceDiscoveryRecord record, bool processGone)
    {
        var host = "Navisworks" + (string.IsNullOrWhiteSpace(record?.NavisworksVersion) ? string.Empty : " " + record.NavisworksVersion) +
                   " (pid " + (record?.Pid ?? 0).ToString(CultureInfo.InvariantCulture) + ")";
        return processGone
            ? host + " closed before it answered. The result of this call is unknown. " +
              "Call start_navisworks and check the document before repeating a call that changes it."
            : host + " dropped the connection before it answered, but its process is still running: it may be closing. " +
              "The result of this call is unknown. Call list_navisworks_hosts and host_status, " +
              "and check the document before repeating a call that changes it.";
    }

    internal static HostCallException ReadHostFailure(JsonElement root, string requestId, Action<bool> trackSubmission)
    {
        var errorCode = GetOptionalString(root, "error_code") ?? ErrorCodes.SchemaViolation;
        var errorMessage = GetOptionalString(root, "error_message") ?? "Unknown host error.";
        if (trackSubmission != null && IsCorrelatedPrintRefusal(root, requestId))
            trackSubmission(false);
        return new HostCallException(errorCode, errorMessage);
    }

    private static bool IsCorrelatedPrintRefusal(JsonElement response, string requestId) =>
        !string.IsNullOrWhiteSpace(requestId) && response.ValueKind == JsonValueKind.Object &&
        response.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False &&
        response.TryGetProperty("request_id", out var id) && id.ValueKind == JsonValueKind.String &&
        string.Equals(requestId, id.GetString(), StringComparison.Ordinal) &&
        response.TryGetProperty("error_message", out var message) && message.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(message.GetString()) &&
        response.TryGetProperty("error_code", out var code) && code.ValueKind == JsonValueKind.String &&
        code.GetString() is ErrorCodes.HostBusy or ErrorCodes.SchemaViolation or ErrorCodes.NoActiveView or ErrorCodes.NoActiveDocument
            or ErrorCodes.ApprovalRequired or ErrorCodes.InteractiveBusy;

    internal static bool CanRetryBusy(string command, string errorCode) =>
        command != HostCommandNames.PrintCurrentView && command != HostCommandNames.AnimatorPlayScene &&
        command != HostCommandNames.TimelinerBindAnimation && command != HostCommandNames.TimelinerSimulateAnimation &&
        string.Equals(errorCode, ErrorCodes.HostBusy, StringComparison.OrdinalIgnoreCase);

    private static int GetHostBusyRetryDelayMs(int retryCount)
    {
        var delay = HostBusyRetryDelayBaseMs * Math.Max(1, retryCount + 1);
        return Math.Min(delay, HostBusyRetryDelayMaxMs);
    }

    private static void VerifyConnectedPipeServer(NamedPipeClientStream client, InstanceDiscoveryRecord record)
    {
        if (client == null || record == null)
            return;

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return;

        try
        {
            uint serverPid;
            if (!GetNamedPipeServerProcessId(client.SafePipeHandle, out serverPid))
                throw new HostCallException(ErrorCodes.TransportConnectFailed, "Unable to verify named-pipe server process id.");

            if (serverPid != (uint)record.Pid)
            {
                InstanceDiscoveryStore.TryDelete(record, GetInstancesDirectory());
                throw new HostCallException(
                    ErrorCodes.TransportConnectFailed,
                    "Named-pipe server pid " + serverPid.ToString(CultureInfo.InvariantCulture) +
                    " does not match discovery pid " + record.Pid.ToString(CultureInfo.InvariantCulture) + ".");
            }
        }
        catch (HostCallException)
        {
            throw;
        }
        catch (ObjectDisposedException)
        {
            throw new HostCallException(ErrorCodes.TransportConnectFailed, "Named pipe closed before server pid verification.");
        }
    }

    private static async Task<string> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        var lengthBuffer = await ReadExactlyAsync(stream, 4, cancellationToken).ConfigureAwait(false);
        var length = BitConverter.ToInt32(lengthBuffer, 0);
        if (length <= 0)
            throw new HostCallException(ErrorCodes.SchemaViolation, "Invalid frame length.");
        if (length > MaxFrameLengthBytes)
            throw new HostCallException(ErrorCodes.SchemaViolation, "Frame length exceeds the maximum of " + MaxFrameLengthBytes + " bytes.");

        var payload = await ReadExactlyAsync(stream, length, cancellationToken).ConfigureAwait(false);
        return Encoding.UTF8.GetString(payload);
    }

    private static async Task<byte[]> ReadExactlyAsync(Stream stream, int count, CancellationToken cancellationToken)
    {
        var buffer = new byte[count];
        var offset = 0;

        while (offset < count)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), cancellationToken).ConfigureAwait(false);
            if (read <= 0)
                throw new EndOfStreamException("Pipe closed while reading frame.");

            offset += read;
        }

        return buffer;
    }

    private static async Task WriteFrameAsync(Stream stream, string json, CancellationToken cancellationToken)
    {
        var payload = Encoding.UTF8.GetBytes(json);
        if (payload.Length > MaxFrameLengthBytes)
            throw new HostCallException(ErrorCodes.SchemaViolation, "Frame length exceeds the maximum of " + MaxFrameLengthBytes + " bytes.");
        var length = BitConverter.GetBytes(payload.Length);

        await stream.WriteAsync(length.AsMemory(0, length.Length), cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload.AsMemory(0, payload.Length), cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint serverProcessId);
}
