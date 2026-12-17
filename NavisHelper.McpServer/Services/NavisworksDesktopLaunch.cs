using System.Runtime.InteropServices;
using System.Diagnostics;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.McpServer.Services;

internal sealed record DesktopRoamer(int Pid, string Executable, int SessionId, DateTime StartedUtc);

internal interface IDesktopShell
{
    int SessionId { get; }
    IReadOnlyList<DesktopRoamer> Snapshot();
    Task ExecuteAsync(string executable, string argument, string directory, CancellationToken token);
    INavisworksProcess Open(DesktopRoamer identity);
}

// Desktop launches deliberately have no direct-launch handoff policy.
internal sealed class NavisworksDesktopLaunch(IDesktopShell shell)
{
    internal static bool ValidateMode(string mode, string filePath, bool waitForHost)
    {
        if (mode == "direct")
            return false;
        if (mode != "desktop")
            throw new ArgumentException("launchMode must be direct or desktop.", nameof(mode));
        if (!waitForHost || string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Desktop launch requires an explicit full existing filePath and waitForHost=true.");
        return true;
    }

    internal static string FileArgument(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.Any(c => c == '"' || char.IsControl(c)) ||
            !HiddenFileTransferRunner.SourceFileExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Desktop launch requires one full model path without quotes or control characters.");
        // Model extensions cannot end in a backslash, so quoting cannot escape the closing quote.
        return "\"" + path + "\"";
    }

    internal IEnumerable<NavisworksHostInfo> SameSessionHosts(IEnumerable<NavisworksHostInfo> hosts, string executable)
    {
        var pids = shell.Snapshot().Where(p => Matches(p, executable, shell.SessionId)).Select(p => p.Pid).ToHashSet();
        return hosts.Where(h => pids.Contains(h.Pid));
    }

    internal static DesktopRoamer SelectNew(IReadOnlyList<DesktopRoamer> snapshot, HashSet<int> before,
        string executable, int sessionId, DateTime launchUtc)
    {
        var candidates = snapshot.Where(p => !before.Contains(p.Pid) && p.StartedUtc >= launchUtc &&
            Matches(p, executable, sessionId)).ToList();
        if (candidates.Count > 1)
            throw new InvalidOperationException("Desktop launch is ambiguous: multiple new matching Roamer processes; no PID was selected.");
        return candidates.SingleOrDefault();
    }

    private static bool Matches(DesktopRoamer process, string executable, int sessionId) =>
        process.SessionId == sessionId && process.Pid > 0 &&
        string.Equals(process.Executable, executable, StringComparison.OrdinalIgnoreCase);

    internal static bool ProvesDocument(NavisworksHostInfo host, HostStatusResponse status,
        int pid, string version, string path) =>
        host.Pid == pid && status?.Pid == pid && status.HasActiveDocument &&
        string.Equals(host.InstanceId, status.InstanceId, StringComparison.Ordinal) &&
        string.Equals(host.NavisworksVersion, version, StringComparison.Ordinal) &&
        Path.IsPathFullyQualified(status.DocumentFileName ?? string.Empty) &&
        NavisworksAttachPolicy.DocumentPathMatches(status.DocumentFileName, path);

    internal async Task StartAsync(StartNavisworksResponse response,
        Func<IReadOnlyList<NavisworksHostInfo>> hosts,
        Func<NavisworksHostInfo, CancellationToken, Task<HostStatusResponse>> probe,
        TimeSpan timeout, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var argument = FileArgument(response.FilePath);
        var clock = Stopwatch.StartNew();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(timeout);
        INavisworksProcess process = null;
        DesktopRoamer bound = null;
        var result = NavisworksStartupMonitorResult.HostTimeout();
        try
        {
            async Task<T> ReadAsync<T>(Func<T> read)
            {
                var value = await Task.Run(read, budget.Token).WaitAsync(budget.Token).ConfigureAwait(false);
                budget.Token.ThrowIfCancellationRequested();
                if (clock.Elapsed >= timeout)
                    throw new OperationCanceledException();
                return value;
            }

            var before = (await ReadAsync(shell.Snapshot).ConfigureAwait(false)).Select(p => p.Pid).ToHashSet();
            var launchUtc = DateTime.UtcNow;
            await shell.ExecuteAsync(response.RoamerPath, argument, Path.GetDirectoryName(response.RoamerPath), budget.Token)
                .WaitAsync(budget.Token).ConfigureAwait(false);
            while (clock.Elapsed < timeout)
            {
                budget.Token.ThrowIfCancellationRequested();
                if (process?.HasExited == true) break;
                var snapshot = await ReadAsync(shell.Snapshot).ConfigureAwait(false);
                if (process?.HasExited == true) break;
                var candidate = SelectNew(snapshot, before, response.RoamerPath, shell.SessionId, launchUtc);
                if (bound != null && candidate != null && bound != candidate)
                    throw new InvalidOperationException("Desktop launch PID changed; refusing to bind another process.");
                if (bound == null && candidate != null)
                {
                    bound = candidate;
                    process = shell.Open(bound);
                    if (process.Id != bound.Pid)
                        throw new InvalidOperationException("Desktop launch process identity changed.");
                    response.ProcessCreated = true;
                    response.ProcessId = bound.Pid;
                }
                if (process != null)
                {
                    if (process.HasExited)
                    {
                        result = NavisworksStartupMonitorResult.Exited(process.TryGetExitCode());
                        break;
                    }
                    var candidates = (await ReadAsync(hosts).ConfigureAwait(false)).Where(h => h.Pid == bound.Pid && h.NavisworksVersion == response.NavisworksVersion).ToList();
                    if (candidates.Count > 1)
                        throw new InvalidOperationException("Desktop launch host discovery is ambiguous.");
                    var host = candidates.SingleOrDefault();
                    if (host != null)
                    {
                        HostStatusResponse status = null;
                        using var probeBudget = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
                        probeBudget.CancelAfter(TimeSpan.FromSeconds(5));
                        try
                        {
                            status = await probe(host, probeBudget.Token).WaitAsync(probeBudget.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!budget.IsCancellationRequested) { }
                        catch (Exception ex) when (ex is not OperationCanceledException) { }
                        budget.Token.ThrowIfCancellationRequested();
                        if (clock.Elapsed >= timeout)
                            break;
                        // Recheck process identity and uniqueness after a possibly slow host call.
                        snapshot = await ReadAsync(shell.Snapshot).ConfigureAwait(false);
                        if (process.HasExited) break;
                        var confirmed = SelectNew(snapshot, before, response.RoamerPath, shell.SessionId, launchUtc);
                        if (confirmed == bound && !process.HasExited &&
                            ProvesDocument(host, status, bound.Pid, response.NavisworksVersion, response.FilePath))
                        {
                            result = NavisworksStartupMonitorResult.HostReady(host);
                            break;
                        }
                    }
                }
                await Task.Delay(TimeSpan.FromMilliseconds(100), budget.Token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        finally
        {
            if (process != null && result.Host == null && process.HasExited)
                result = NavisworksStartupMonitorResult.Exited(process.TryGetExitCode());
            process?.Dispose(); // Releases our handle only; never closes Navisworks.
        }
        token.ThrowIfCancellationRequested();
        NavisworksLaunchService.ApplyStartupResult(response, result, waitedForHost: true);
        response.Started = response.HostReady;
        if (result.Outcome == StartNavisworksOutcomes.HostTimeout)
        {
            response.Warnings.Remove(response.FailureReason);
            response.FailureReason = bound == null
                ? "Desktop shell did not produce a unique new matching Roamer PID before the timeout."
                : "Desktop launch did not prove the requested full document path on the bound PID before the timeout.";
            response.Warnings.Add(response.FailureReason);
            response.Message = response.FailureReason;
        }
        response.StartupElapsedMs = clock.ElapsedMilliseconds;
        AddLicensingHint(response);
    }

    internal static void AddLicensingHint(StartNavisworksResponse response)
    {
        if (!response.HostReady && response.ProcessExited && response.ExitCode == 2 &&
            response.StartupElapsedMs >= 25000 && response.StartupElapsedMs <= 35000)
            response.Warnings.Add("ExitCode=2 near 30 seconds may indicate an Autodesk licensing agent timeout. " +
                "Check Autodesk licensing agent logs; this timing and exit code do not prove a licensing failure.");
    }
}

internal sealed class WindowsDesktopShell : IDesktopShell
{
    public int SessionId
    {
        get { using var current = Process.GetCurrentProcess(); return current.SessionId; }
    }

    public IReadOnlyList<DesktopRoamer> Snapshot()
    {
        var processes = Process.GetProcessesByName("Roamer");
        try
        {
            var session = SessionId;
            var snapshot = new List<DesktopRoamer>();
            foreach (var p in processes)
            {
                try
                {
                    if (p.SessionId != session || p.HasExited) continue;
                    var image = p.MainModule?.FileName;
                    if (string.IsNullOrEmpty(image))
                        throw new InvalidOperationException("Cannot identify Roamer executable.");
                    snapshot.Add(new DesktopRoamer(p.Id, image, session, p.StartTime.ToUniversalTime()));
                }
                catch (Exception) when (p.HasExited)
                {
                    // A process can disappear between enumeration and reading its metadata.
                    // Leave live but inaccessible processes as errors to avoid guessing a PID.
                }
            }
            return snapshot;
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }

    public INavisworksProcess Open(DesktopRoamer identity)
    {
        var process = Process.GetProcessById(identity.Pid);
        try
        {
            // Acquire and retain the native handle before checking identity to guard against PID reuse.
            _ = process.Handle;
            if (process.SessionId != identity.SessionId || process.StartTime.ToUniversalTime() != identity.StartedUtc ||
                !string.Equals(process.MainModule.FileName, identity.Executable, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Desktop Roamer executable, session or start time changed.");
            return new SystemNavisworksProcess(process);
        }
        catch { process.Dispose(); throw; }
    }

    public Task ExecuteAsync(string executable, string argument, string directory, CancellationToken token)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var owned = new List<object>();
            try
            {
                token.ThrowIfCancellationRequested();
                var shellWindow = GetShellWindow();
                if (shellWindow == IntPtr.Zero)
                    throw new InvalidOperationException("No interactive desktop shell is available; no fallback was attempted.");
                GetWindowThreadProcessId(shellWindow, out var shellPid);
                using var explorer = Process.GetProcessById(checked((int)shellPid));
                if (explorer.SessionId != SessionId)
                    throw new InvalidOperationException("Desktop shell is in a different Windows session.");

                object Keep(object value) { owned.Add(value); return value; }
                dynamic application = Keep(Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", throwOnError: true)));
                dynamic windows = Keep(application.Windows());
                object location = 0, root = 0;
                int desktopHwnd;
                // SWC_DESKTOP / SWFO_NEEDDISPATCH: use the desktop's automation object, never a new shell context.
                object desktop = Keep(windows.FindWindowSW(ref location, ref root, 8, out desktopHwnd, 1));
                if (desktop == null || unchecked((uint)desktopHwnd) != unchecked((uint)shellWindow.ToInt64()))
                    throw new InvalidOperationException("Interactive desktop automation is unavailable.");
                var service = (IShellServiceProvider)desktop;
                var browserService = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
                var browserIid = typeof(IShellBrowser).GUID;
                service.QueryService(ref browserService, ref browserIid, out var browserObject);
                var browser = (IShellBrowser)Keep(browserObject);
                browser.QueryActiveShellView(out var view);
                Keep(view);
                var dispatchIid = new Guid("00020400-0000-0000-C000-000000000046");
                view.GetItemObject(0, ref dispatchIid, out var folderObject); // SVGIO_BACKGROUND
                dynamic folder = Keep(folderObject);
                dynamic desktopApplication = Keep(folder.Application);
                token.ThrowIfCancellationRequested();
                desktopApplication.ShellExecute(executable, argument, directory, "open", 1);
                completion.TrySetResult();
            }
            catch (Exception ex) { completion.TrySetException(ex); }
            finally
            {
                foreach (var value in owned.AsEnumerable().Reverse())
                    if (value != null && Marshal.IsComObject(value))
                    {
                        try { Marshal.ReleaseComObject(value); }
                        catch (InvalidComObjectException) { }
                        catch (COMException) { }
                    }
            }
        }) { IsBackground = true, Name = "NavisHelper desktop launch" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellServiceProvider
    {
        void QueryService(ref Guid service, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object result);
    }

    // Unused methods preserve COM vtable slots; only QueryActiveShellView and GetItemObject are called.
    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void GetWindow(); void ContextSensitiveHelp(); void InsertMenusSB(); void SetMenuSB(); void RemoveMenusSB();
        void SetStatusTextSB(); void EnableModelessSB(); void TranslateAcceleratorSB(); void BrowseObject();
        void GetViewStateStream(); void GetControlWindow(); void SendControlMsg();
        void QueryActiveShellView(out IShellView view);
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        void GetWindow(); void ContextSensitiveHelp(); void TranslateAccelerator(); void EnableModeless();
        void UIActivate(); void Refresh(); void CreateViewWindow(); void DestroyViewWindow(); void GetCurrentInfo();
        void AddPropertySheetPages(); void SaveViewState(); void SelectItem();
        void GetItemObject(uint item, ref Guid iid, [MarshalAs(UnmanagedType.IDispatch)] out object result);
    }
}
