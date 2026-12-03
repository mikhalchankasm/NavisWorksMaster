using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NavisHelper.McpConfigurator;

internal static partial class Program
{
    internal static string? FindExecutable(string name, string? pathValue = null, string? pathExtValue = null)
    {
        pathValue ??= Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var pathExt = (pathExtValue ?? Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT;.PS1")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var candidates = new List<string>();
        if (Path.HasExtension(name))
        {
            candidates.Add(name);
        }
        else
        {
            // On Windows, npm installs an extensionless POSIX shell script alongside `.cmd`
            // (e.g. `claude` + `claude.cmd`); Process.Start cannot execute the extensionless shim.
            if (!OperatingSystem.IsWindows())
                candidates.Add(name);
            candidates.AddRange(pathExt.Select(ext => name + ext));
        }

        foreach (var directory in pathValue.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = directory.Trim().Trim('"');
            if (trimmed.Length == 0) continue;
            foreach (var candidate in candidates)
            {
                var fullPath = Path.Combine(trimmed, candidate);
                if (File.Exists(fullPath))
                    return fullPath;
            }
        }

        return null;
    }

    internal static ProcessResult RunProcess(string fileName, IReadOnlyList<string> args, string? standardInput = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardInput = standardInput != null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (standardInput != null)
            startInfo.StandardInputEncoding = new UTF8Encoding(false);

        foreach (var arg in args)
            startInfo.ArgumentList.Add(arg);

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start " + fileName);
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        var inputTask = standardInput == null ? Task.CompletedTask : Task.Run(() =>
        {
            try { process.StandardInput.Write(standardInput); }
            catch (IOException) { /* Child may exit before reading stdin. */ }
            finally { process.StandardInput.Close(); }
        });
        if (!process.WaitForExit(60000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Best effort cleanup after a stuck third-party CLI.
            }
            try { inputTask.Wait(1000); } catch { }

            return new ProcessResult(-1, "Process timed out after 60000 ms.");
        }
        inputTask.GetAwaiter().GetResult();

        var output = outputTask.GetAwaiter().GetResult();
        var error = errorTask.GetAwaiter().GetResult();
        return new ProcessResult(process.ExitCode, (output + Environment.NewLine + error).Trim());
    }

    private static string QuoteForDisplay(string value)
    {
        return value.Contains(' ') ? "\"" + value + "\"" : value;
    }

    internal sealed record ProcessResult(int ExitCode, string Output);
}
