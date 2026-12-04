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
    private const int MaxDiagnosticsChars = 2000;
    private const long MaxBundleBytes = 100L * 1024 * 1024;
    private const string TempFolderPrefix = "NavisHelper-Transfer-";
    private static readonly Regex TempFolderPattern = new(@"\ANavisHelper-Transfer-[0-9a-f]{32}\z", RegexOptions.CultureInvariant);
    private static readonly SemaphoreSlim RunGate = new(1, 1);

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

    internal static string ValidateSourceFilePath(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            throw new ArgumentException("sourceFilePath is required.", nameof(rawPath));

        var expanded = Environment.ExpandEnvironmentVariables(rawPath.Trim());
        if (!Path.IsPathFullyQualified(expanded))
            throw new ArgumentException("sourceFilePath must be an absolute drive or UNC path.", nameof(rawPath));

        var fullPath = Path.GetFullPath(expanded);
        var ext = Path.GetExtension(fullPath);
        if (!string.Equals(ext, ".nwd", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ext, ".nwf", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ext, ".nwc", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("sourceFilePath must have extension .nwd, .nwf, or .nwc.", nameof(rawPath));
        }

        if (!File.Exists(fullPath))
            throw new FileNotFoundException("Source Navisworks file was not found: " + fullPath, fullPath);

        return fullPath;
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
            throw new InvalidOperationException("Another hidden-file transfer export is already running. Wait for it to finish before starting another.");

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
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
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
