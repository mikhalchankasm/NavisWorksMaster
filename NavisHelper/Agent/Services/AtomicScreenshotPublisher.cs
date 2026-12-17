using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using NavisHelper.Agent.Contracts;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    internal static class AtomicScreenshotPublisher
    {
        internal static bool CaptureAndPublish(string outputPath, bool overwrite, Func<string, bool> capture,
            Action<string, string, string> replace = null, Action<string, string> move = null, Action<int> delay = null,
            Func<long> elapsedMilliseconds = null)
        {
            replace = replace ?? ((source, target, copy) => File.Replace(source, target, copy));
            move = move ?? ((source, target) => File.Move(source, target));
            delay = delay ?? (milliseconds => Thread.Sleep(milliseconds));
            var directory = Path.GetDirectoryName(outputPath);
            var temporaryPath = Path.Combine(directory ?? string.Empty,
                "." + Path.GetFileNameWithoutExtension(outputPath) + "." + Guid.NewGuid().ToString("N") + ".tmp" + Path.GetExtension(outputPath));
            try
            {
                CheckDeadline();
                if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
                if (!capture(temporaryPath)) return false;
                var clock = Stopwatch.StartNew();
                elapsedMilliseconds = elapsedMilliseconds ?? (() => clock.ElapsedMilliseconds);
                var backoff = new[] { 20, 40, 80, 120 };
                IOException lastError = null;
                var backup = temporaryPath + ".bak";
                for (var attempt = 0; ; attempt++)
                {
                    CheckDeadline();
                    var replacing = overwrite && File.Exists(outputPath);
                    CheckDeadline();
                    if (lastError != null && elapsedMilliseconds() >= 300) throw lastError;
                    try
                    {
                        if (replacing)
                        {
                            replace(temporaryPath, outputPath, backup);
                            try { File.Delete(backup); }
                            catch (Exception ex) { Logger.Warn("Screenshot replaced, old backup retained: " + backup + ": " + ex.Message, "ClashMcp"); }
                        }
                        else move(temporaryPath, outputPath); // Move never overwrites, including destination races.
                        return true;
                    }
                    catch (Exception failure) when (failure is IOException || failure is UnauthorizedAccessException)
                    {
                        // ReplaceFile can fail after moving the old destination. Never discard that backup.
                        if (replacing && File.Exists(backup))
                        {
                            try { File.Move(backup, outputPath); }
                            catch (Exception restore) { throw new IOException("Previous screenshot retained at " + backup + ": " + restore.Message, failure); }
                            throw;
                        }
                        if (!(failure is IOException ex)) throw;
                        lastError = ex;
                        var code = ex.HResult & 0xffff;
                        var transient = replacing && (code == 32 || code == 33 || code == 1175);
                        var race = overwrite && ((!replacing && (code == 80 || code == 183)) ||
                            (replacing && code == 2 && File.Exists(temporaryPath) && !File.Exists(outputPath)));
                        if ((!transient && !race) || attempt == backoff.Length) throw;
                        // Bound total waiting and poll the host's cancellation/deadline during backoff.
                        for (var left = backoff[attempt]; left > 0;)
                        {
                            CheckDeadline();
                            var remaining = Math.Min(300 - elapsedMilliseconds(), HostRequestDeadline.Current?.Remaining ?? 300);
                            if (remaining <= 0) { CheckDeadline(); throw; }
                            var slice = (int)Math.Min(Math.Min(left, 10), remaining);
                            delay(slice);
                            left -= slice;
                        }
                        if (elapsedMilliseconds() >= 300) throw;
                    }
                }
            }
            finally
            {
                try { File.Delete(temporaryPath); }
                catch (Exception ex) { Logger.Warn("Could not remove temporary clash screenshot: " + DescribeFailure(ex), "ClashMcp"); }
            }
        }

        internal static string DescribeFailure(Exception ex)
        {
            var code = ex.HResult & 0xffff;
            var action = code == 32 || code == 33 || code == 1175
                ? "Close applications holding the destination image and retry."
                : code == 5 ? "Check write/delete permissions and read-only attributes for the destination and its folder."
                : code == 80 || code == 183 ? "The destination appeared or already exists; replacement requires overwrite=true."
                : "Check that the output folder is available and writable.";
            return ex.Message + " (code " + code + ", HRESULT 0x" + ex.HResult.ToString("X8") + "). " + action;
        }

        private static void CheckDeadline()
        {
            var deadline = HostRequestDeadline.Current;
            if (deadline != null && deadline.ShouldStop)
                throw new OperationCanceledException("Screenshot publication stopped before modifying the destination.");
        }
    }
}
