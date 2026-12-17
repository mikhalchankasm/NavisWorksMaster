using System.Diagnostics;
using System.Globalization;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.McpServer.Services;

internal static class HiddenFileTransferRunner
{
    internal const string AllowUncPathsEnvironmentVariable = "NAVISHELPER_TRANSFER_ALLOW_UNC";
    private const int MaxDiagnosticsChars = 2000;
    private const long MaxBundleBytes = 100L * 1024 * 1024;
    private const string TempFolderPrefix = "NavisHelper-Transfer-";
    private static readonly Regex TempFolderPattern = new(@"\ANavisHelper-Transfer-[0-9a-f]{32}\z", RegexOptions.CultureInvariant);
    // One headless Automation Navisworks at a time: Datasmith exports take this gate as well.
    internal static readonly SemaphoreSlim RunGate = new(1, 1);
    internal static readonly IReadOnlyList<string> SourceFileExtensions = Array.AsReadOnly(new[] { ".nwd", ".nwf", ".nwc" });

    internal delegate Task<HiddenTransferExportBundle> HiddenTransferExecutor(
        string resolvedSourcePath,
        HiddenTransferExportRequest request,
        string preferredVersion,
        string fallbackVersion,
        int normalizedTimeoutSeconds,
        CancellationToken cancellationToken);

    internal static IReadOnlyList<string> SupportedVersions { get; } = Array.AsReadOnly(new[] { "2027", "2026", "2025", "2024" });

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    internal static bool ParseAllowUnc(string environmentValue)
    {
        var value = environmentValue?.Trim();
        return string.Equals(value, "1", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    internal static string ValidateSourceFilePath(string rawPath, bool? allowUnc = null) =>
        ValidateTransferFilePath(rawPath, "sourceFilePath", SourceFileExtensions, requireExists: true, allowUnc: allowUnc);

    internal static string ValidateTransferFilePath(
        string rawPath,
        string paramName,
        IReadOnlyList<string> allowedExtensions,
        bool requireExists = false,
        bool? allowUnc = null,
        bool expandEnvironmentVariables = true)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            throw new ArgumentException(paramName + " is required.", paramName);

        var trimmed = rawPath.Trim();
        var expanded = expandEnvironmentVariables ? Environment.ExpandEnvironmentVariables(trimmed) : trimmed;
        if (expanded.IndexOf('\0') >= 0)
            throw new ArgumentException(paramName + " contains invalid characters.", paramName);

        if (!Path.IsPathFullyQualified(expanded))
            throw new ArgumentException(paramName + " must be a fully qualified absolute path.", paramName);

        if (IsDevicePath(expanded) && !IsDeviceUncPath(expanded))
            throw new ArgumentException(paramName + " must not use a Windows device path.", paramName);

        var uncAllowed = allowUnc ?? ParseAllowUnc(Environment.GetEnvironmentVariable(AllowUncPathsEnvironmentVariable));
        if (IsUncPath(expanded))
        {
            if (!uncAllowed)
                throw new ArgumentException(
                    $"{paramName} must not use a UNC path unless {AllowUncPathsEnvironmentVariable}=1 is set.",
                    paramName);
            ValidateUncAuthority(expanded, paramName);
        }

        var fullPath = Path.GetFullPath(expanded);
        if (IsUncPath(fullPath) && !uncAllowed)
            throw new ArgumentException(
                $"{paramName} must not use a UNC path unless {AllowUncPathsEnvironmentVariable}=1 is set.",
                paramName);

        if (allowedExtensions != null && allowedExtensions.Count > 0)
        {
            var rawExt = Path.GetExtension(expanded);
            var ext = Path.GetExtension(fullPath);
            if (!allowedExtensions.Any(allowed => string.Equals(rawExt, allowed, StringComparison.OrdinalIgnoreCase)) ||
                !allowedExtensions.Any(allowed => string.Equals(ext, allowed, StringComparison.OrdinalIgnoreCase)))
            {
                var expected = allowedExtensions.Count == 1
                    ? allowedExtensions[0]
                    : string.Join(", ", allowedExtensions.Take(allowedExtensions.Count - 1)) + ", or " + allowedExtensions[allowedExtensions.Count - 1];
                throw new ArgumentException($"{paramName} must have extension {expected}.", paramName);
            }
        }

        if (requireExists && !File.Exists(fullPath))
            throw new FileNotFoundException($"File for {paramName} was not found: {fullPath}", fullPath);

        return fullPath;
    }

    private static bool IsSeparator(char c) => c == '\\' || c == '/';

    private static bool IsUncPath(string path) =>
        !string.IsNullOrEmpty(path) && path.Length >= 2 && IsSeparator(path[0]) && IsSeparator(path[1]);

    // \\server\share or a device path to UNC (\\?\UNC\, \??\UNC\); \\?\D:\ is a local extended-length path.
    internal static bool IsNetworkPath(string path) => IsDevicePath(path)
        ? path.Length >= 8 && path.AsSpan(4, 3).Equals("UNC", StringComparison.OrdinalIgnoreCase) && IsSeparator(path[7])
        : IsUncPath(path);

    private static bool IsDevicePath(string path) =>
        !string.IsNullOrEmpty(path) && path.Length >= 4 && (
            (IsSeparator(path[0]) && IsSeparator(path[1]) && (path[2] == '?' || path[2] == '.') && IsSeparator(path[3])) ||
            (IsSeparator(path[0]) && path[1] == '?' && path[2] == '?' && IsSeparator(path[3])));

    private static bool IsDeviceUncPath(string path) =>
        !string.IsNullOrEmpty(path) && path.Length >= 8 &&
        IsSeparator(path[0]) && IsSeparator(path[1]) && (path[2] == '?' || path[2] == '.') && IsSeparator(path[3]) &&
        path.AsSpan(4, 3).Equals("UNC", StringComparison.OrdinalIgnoreCase) && IsSeparator(path[7]);

    private static void ValidateUncAuthority(string path, string paramName)
    {
        var start = IsDeviceUncPath(path) ? 8 : 2;
        var remainder = path.Substring(start);
        var slash = remainder.IndexOfAny(new[] { '\\', '/' });
        var authority = slash >= 0 ? remainder.Substring(0, slash) : remainder;
        if (string.IsNullOrWhiteSpace(authority))
            throw new ArgumentException($"{paramName} has an empty UNC server authority.", paramName);
        if (authority.Contains('@'))
            throw new ArgumentException($"{paramName} must not contain credentials in a UNC path.", paramName);
        var afterAuthority = slash >= 0 ? remainder.Substring(slash + 1) : string.Empty;
        var shareSlash = afterAuthority.IndexOfAny(new[] { '\\', '/' });
        var share = shareSlash >= 0 ? afterAuthority.Substring(0, shareSlash) : afterAuthority;
        if (string.IsNullOrWhiteSpace(share) || shareSlash < 0 || string.IsNullOrWhiteSpace(afterAuthority.Substring(shareSlash + 1)))
            throw new ArgumentException($"{paramName} must include a UNC share and file path.", paramName);
    }

    internal static string ResolveNavisworksDirectory(string preferredVersion, string fallbackVersion, string programFiles)
    {
        if (string.IsNullOrWhiteSpace(programFiles))
            throw new InvalidOperationException("ProgramFiles path is not available.");

        if (!string.IsNullOrWhiteSpace(preferredVersion))
        {
            var version = preferredVersion.Trim();
            if (!SupportedVersions.Contains(version, StringComparer.Ordinal))
                throw new ArgumentException("Supported Navisworks versions for hidden file transfer: 2024, 2025, 2026, 2027.", nameof(preferredVersion));

            var directory = Path.Combine(programFiles, "Autodesk", "Navisworks Manage " + version);
            var assembly = Path.Combine(directory, "Autodesk.Navisworks.Automation.dll");
            if (!File.Exists(assembly))
                throw new FileNotFoundException("Navisworks Manage " + version + " Automation assembly not found: " + assembly, assembly);
            return directory;
        }

        if (!string.IsNullOrWhiteSpace(fallbackVersion))
        {
            var fallback = fallbackVersion.Trim();
            if (SupportedVersions.Contains(fallback, StringComparer.Ordinal))
            {
                var directory = Path.Combine(programFiles, "Autodesk", "Navisworks Manage " + fallback);
                if (File.Exists(Path.Combine(directory, "Autodesk.Navisworks.Automation.dll")))
                    return directory;
            }
        }

        foreach (var version in SupportedVersions)
        {
            var directory = Path.Combine(programFiles, "Autodesk", "Navisworks Manage " + version);
            if (File.Exists(Path.Combine(directory, "Autodesk.Navisworks.Automation.dll")))
                return directory;
        }

        throw new FileNotFoundException(
            "No supported Autodesk Navisworks Manage (2024-2027) installation with Autodesk.Navisworks.Automation.dll was found under '" + programFiles + "'.");
    }

    internal static int NormalizeTimeoutSeconds(int timeoutSeconds)
    {
        if (timeoutSeconds == 0)
            return HiddenTransferExportConstants.DefaultTimeoutSeconds;
        if (timeoutSeconds < HiddenTransferExportConstants.MinTimeoutSeconds ||
            timeoutSeconds > HiddenTransferExportConstants.MaxTimeoutSeconds)
        {
            throw new ArgumentException(
                $"timeoutSeconds must be between {HiddenTransferExportConstants.MinTimeoutSeconds} and {HiddenTransferExportConstants.MaxTimeoutSeconds}, or 0 for default.",
                nameof(timeoutSeconds));
        }
        return timeoutSeconds;
    }

    internal static IReadOnlyList<string> BuildRunnerArguments(
        string navisworksDirectory,
        string sourceFilePath,
        string requestPath,
        string outputPath,
        string jobName = null)
    {
        var args = new List<string>
        {
            "transfer-export",
            "--navisworks-dir", navisworksDirectory,
            "--source", sourceFilePath,
            "--request", requestPath,
            "--output", outputPath,
            "--overwrite",
        };
        if (!string.IsNullOrWhiteSpace(jobName))
        {
            args.Add("--job");
            args.Add(jobName);
        }
        return args;
    }

    internal static Task<HiddenTransferExportBundle> ExportFromFileAsync(
        string sourceFilePath,
        HiddenTransferExportRequest request,
        string preferredVersion,
        string fallbackVersion,
        int timeoutSeconds,
        CancellationToken cancellationToken) =>
        ExportFromFileAsync(
            sourceFilePath,
            request,
            preferredVersion,
            fallbackVersion,
            timeoutSeconds,
            RunAutomationProcessAsync,
            cancellationToken);

    internal static async Task<HiddenTransferExportBundle> ExportFromFileAsync(
        string sourceFilePath,
        HiddenTransferExportRequest request,
        string preferredVersion,
        string fallbackVersion,
        int timeoutSeconds,
        HiddenTransferExecutor executor,
        CancellationToken cancellationToken)
    {
        var resolvedSource = ValidateSourceFilePath(sourceFilePath);
        var validationError = HiddenTransferExportHelper.ValidateRequest(request);
        if (!string.IsNullOrEmpty(validationError))
            throw new ArgumentException(validationError, nameof(request));

        var timeout = NormalizeTimeoutSeconds(timeoutSeconds);
        if (executor == null)
            throw new ArgumentNullException(nameof(executor));

        cancellationToken.ThrowIfCancellationRequested();
        if (!RunGate.Wait(0))
            throw new InvalidOperationException(ErrorCodes.HostBusy +
                ": Another hidden Navisworks run (file transfer or Datasmith export) is already running. Wait for it to finish before starting another.");

        try
        {
            return await executor(resolvedSource, request, preferredVersion, fallbackVersion, timeout, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            RunGate.Release();
        }
    }

    private static async Task<HiddenTransferExportBundle> RunAutomationProcessAsync(
        string resolvedSource,
        HiddenTransferExportRequest request,
        string preferredVersion,
        string fallbackVersion,
        int timeout,
        CancellationToken cancellationToken)
    {
        var navisworksDirectory = ResolveNavisworksDirectory(
            preferredVersion,
            fallbackVersion,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        var runnerPath = DatasmithExportPlan.ResolveRunnerPath(
            Environment.GetEnvironmentVariable(DatasmithExportPlan.RunnerPathEnvironmentVariable),
            AppContext.BaseDirectory);
        if (!File.Exists(runnerPath))
            throw new FileNotFoundException("Automation runner not found: " + runnerPath, runnerPath);

        SweepStaleTempDirectories(Path.GetTempPath(), DateTime.UtcNow);
        var tempDir = Path.Combine(Path.GetTempPath(), TempFolderPrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var requestPath = Path.Combine(tempDir, "request.json");
        var outputPath = Path.Combine(tempDir, "output.json");

        try
        {
            var requestJson = JsonSerializer.Serialize(request, JsonOptions);
            await File.WriteAllTextAsync(requestPath, requestJson, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);

            using var runnerJob = new KillOnCloseJob(@"Local\NavisHelper-Transfer-");
            using var process = new Process();
            var startInfo = new ProcessStartInfo(runnerPath)
            {
                WorkingDirectory = navisworksDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.Environment.Remove(DatasmithExportPlan.AiWorkerKeyEnvironmentVariable);
            foreach (var arg in BuildRunnerArguments(navisworksDirectory, resolvedSource, requestPath, outputPath, runnerJob.Name))
                startInfo.ArgumentList.Add(arg);
            process.StartInfo = startInfo;

            if (!process.Start())
                throw new InvalidOperationException("Automation runner did not start for hidden file transfer.");
            try
            {
                runnerJob.Assign(process);
            }
            catch
            {
                TerminateProcessSafely(process);
                throw;
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeout));

            var stdoutTail = new RunnerStreamTail(64 * 1024, keepText: false);
            var stderrTail = new RunnerStreamTail(MaxDiagnosticsChars);
            var stdoutTask = ReadTailAsync(process.StandardOutput, stdoutTail, timeoutCts.Token);
            var stderrTask = ReadTailAsync(process.StandardError, stderrTail, timeoutCts.Token);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                // Release any descendant holding stdout/stderr before awaiting final drain.
                runnerJob.Dispose();
                await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TerminateProcessSafely(process);
                runnerJob.Dispose();
                if (cancellationToken.IsCancellationRequested)
                    throw;
                throw new TimeoutException(
                    "Hidden file transfer export timed out after " + timeout.ToString(CultureInfo.InvariantCulture) + " s.");
            }
            finally
            {
                runnerJob.Dispose();
                timeoutCts.Cancel();
                try { await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }

            var outcome = DatasmithExportPlan.ParseRunnerOutput(stdoutTail.LastLine ?? string.Empty, process.ExitCode);
            if (!outcome.Ok)
            {
                var detail = outcome.Error ?? "Hidden file transfer export failed.";
                if (!string.IsNullOrWhiteSpace(stderrTail.Text))
                    detail += " " + stderrTail.Text;
                throw new InvalidOperationException(detail);
            }

            return ReadAndValidateBundle(outputPath);
        }
        finally
        {
            TryDeleteTempDirectory(Path.GetTempPath(), tempDir);
        }
    }

    internal static HiddenTransferExportBundle ReadAndValidateBundle(string outputPath)
    {
        var info = new FileInfo(outputPath);
        if (!info.Exists)
            throw new FileNotFoundException("Hidden transfer export bundle was not created: " + outputPath, outputPath);
        if (info.Length > MaxBundleBytes)
            throw new InvalidOperationException($"Hidden transfer export bundle exceeds maximum supported size ({MaxBundleBytes / (1024 * 1024)} MB).");

        var json = File.ReadAllText(outputPath, Encoding.UTF8);
        var bundle = JsonSerializer.Deserialize<HiddenTransferExportBundle>(json, JsonOptions);
        var error = HiddenTransferExportHelper.ValidateBundle(bundle);
        if (!string.IsNullOrEmpty(error))
            throw new InvalidOperationException(error);
        return bundle;
    }

    internal static int SweepStaleTempDirectories(string tempRoot, DateTime nowUtc)
    {
        var deleted = 0;
        try
        {
            if (!Directory.Exists(tempRoot))
                return 0;
            foreach (var dir in Directory.GetDirectories(tempRoot, TempFolderPrefix + "*"))
            {
                try
                {
                    if (Directory.GetLastWriteTimeUtc(dir) < nowUtc.AddHours(-24) && TryDeleteTempDirectory(tempRoot, dir))
                        deleted++;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (SecurityException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (SecurityException) { }
        return deleted;
    }

    private static bool TryDeleteTempDirectory(string tempRoot, string directory)
    {
        try
        {
            char[] separators = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
            var root = Path.GetFullPath(tempRoot).TrimEnd(separators);
            var target = Path.GetFullPath(directory);
            var parent = Path.GetDirectoryName(target);
            if (parent == null ||
                !string.Equals(parent.TrimEnd(separators), root, StringComparison.OrdinalIgnoreCase) ||
                !TempFolderPattern.IsMatch(Path.GetFileName(target)) ||
                !Directory.Exists(target) ||
                (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }
            Directory.Delete(target, recursive: true);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (SecurityException) { return false; }
    }

    private static async Task ReadTailAsync(StreamReader reader, RunnerStreamTail tail, CancellationToken cancellationToken)
    {
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            tail.Append(line);
    }

    private static void TerminateProcessSafely(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) when (process.HasExited) { }
    }
}
