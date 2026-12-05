using System.Diagnostics;
using NavisHelper.Core;
using Xunit;

namespace NavisHelper.McpServer.Tests;

/// <summary>
/// The Navisworks UI thread marks itself non-blocking; its log writes must not wait on a log mutex that another
/// thread or process holds. Each test uses a private mutex and its own log file, so a live host is never blocked.
/// </summary>
[Collection("Blocking infrastructure")]
public sealed class LoggerNonBlockingTests
{
    [Fact]
    public void Non_blocking_thread_drops_and_counts_a_write_while_the_log_mutex_is_held()
    {
        using var log = new IsolatedLog();
        using var mutex = new Mutex(false);
        string marker = "dropped-" + Guid.NewGuid().ToString("N");
        long droppedBefore = Logger.DroppedWriteCount;
        var elapsed = TimeSpan.Zero;

        using (MutexHolder.Hold(mutex))
        {
            RunOnThread(() =>
            {
                Logger.MarkCurrentThreadNonBlocking();
                var stopwatch = Stopwatch.StartNew();
                Logger.WriteLog("INFO", marker, "LoggerTest", log.ModelPath, mutex: mutex);
                elapsed = stopwatch.Elapsed;
            });
        }

        // The bound is 20 ms; 250 ms leaves room for a loaded runner while still failing a half-second wait.
        Assert.True(elapsed < TimeSpan.FromMilliseconds(250), "A non-blocking write waited " + elapsed + " for the log mutex.");
        Assert.True(Logger.DroppedWriteCount > droppedBefore, "The dropped write was not counted.");
        Assert.DoesNotContain(marker, log.ReadAll());
    }

    [Fact]
    public void Wait_is_short_on_a_marked_thread_and_zero_after_a_drop_until_a_write_succeeds()
    {
        using var log = new IsolatedLog();
        using var mutex = new Mutex(false);
        var waits = new List<TimeSpan>();

        RunOnThread(() =>
        {
            waits.Add(Logger.CurrentThreadMutexWait);
            Logger.MarkCurrentThreadNonBlocking();
            waits.Add(Logger.CurrentThreadMutexWait);
            using (MutexHolder.Hold(mutex))
            {
                Logger.WriteLog("INFO", "first", "LoggerTest", log.ModelPath, mutex: mutex);
                waits.Add(Logger.CurrentThreadMutexWait);
                Logger.WriteLog("INFO", "second", "LoggerTest", log.ModelPath, mutex: mutex);
                waits.Add(Logger.CurrentThreadMutexWait);
            }
            Logger.WriteLog("INFO", "third", "LoggerTest", log.ModelPath, mutex: mutex);
            waits.Add(Logger.CurrentThreadMutexWait);
        });

        Assert.Equal(TimeSpan.FromSeconds(2), waits[0]);
        Assert.Equal(TimeSpan.FromMilliseconds(20), waits[1]);
        Assert.Equal(TimeSpan.Zero, waits[2]);
        Assert.Equal(TimeSpan.Zero, waits[3]);
        Assert.Equal(TimeSpan.FromMilliseconds(20), waits[4]);
    }

    [Fact]
    public void Other_threads_still_wait_for_the_log_mutex()
    {
        using var log = new IsolatedLog();
        using var mutex = new Mutex(false);
        string marker = "waited-" + Guid.NewGuid().ToString("N");
        var writer = new Thread(() => Logger.WriteLog("INFO", marker, "LoggerTest", log.ModelPath, mutex: mutex))
            { IsBackground = true };

        using (MutexHolder.Hold(mutex))
        {
            writer.Start();
            Assert.False(writer.Join(TimeSpan.FromMilliseconds(300)), "A background-thread write gave up instead of waiting.");
        }

        Assert.True(writer.Join(TimeSpan.FromSeconds(10)), "The background-thread write did not finish after release.");
        Assert.Contains(marker, log.ReadAll());
    }

    [Fact]
    public void The_next_successful_write_reports_dropped_writes_before_its_own_line()
    {
        using var log = new IsolatedLog();
        using var mutex = new Mutex(false);
        string dropped = "dropped-" + Guid.NewGuid().ToString("N");
        string written = "written-" + Guid.NewGuid().ToString("N");

        RunOnThread(() =>
        {
            Logger.MarkCurrentThreadNonBlocking();
            using (MutexHolder.Hold(mutex))
                Logger.WriteLog("INFO", dropped, "LoggerTest", log.ModelPath, mutex: mutex);
            // The thread is now in its contended state; a free mutex must still be taken at once.
            Logger.WriteLog("INFO", written, "LoggerTest", log.ModelPath, mutex: mutex);
        });

        var lines = log.ReadAll().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.DoesNotContain(lines, line => line.Contains(dropped, StringComparison.Ordinal));
        int writtenIndex = Array.FindIndex(lines, line => line.Contains(written, StringComparison.Ordinal));
        Assert.True(writtenIndex > 0, "The write after the drop was lost or had no drop notice before it.");
        Assert.Contains("[WARN] [Logger]", lines[writtenIndex - 1]);
        Assert.Contains("log write(s) dropped while the log mutex was busy", lines[writtenIndex - 1]);
    }

    private static void RunOnThread(Action action)
    {
        Exception failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "The logging thread did not finish.");
        if (failure != null)
            throw new InvalidOperationException("The logging thread failed.", failure);
    }

    private sealed class MutexHolder : IDisposable
    {
        private readonly ManualResetEventSlim _release = new ManualResetEventSlim();
        private readonly Thread _thread;

        private MutexHolder(Mutex mutex)
        {
            using var held = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                bool owns = false;
                try
                {
                    try { owns = mutex.WaitOne(TimeSpan.FromSeconds(5)); }
                    catch (AbandonedMutexException) { owns = true; }
                    if (owns) held.Set();
                    _release.Wait();
                }
                finally { if (owns) mutex.ReleaseMutex(); }
            }) { IsBackground = true };
            _thread.Start();
            Assert.True(held.Wait(TimeSpan.FromSeconds(10)), "The holder thread did not take the mutex.");
        }

        public static MutexHolder Hold(Mutex mutex) => new MutexHolder(mutex);

        public void Dispose()
        {
            _release.Set();
            _thread.Join(TimeSpan.FromSeconds(10));
            _release.Dispose();
        }
    }

    private sealed class IsolatedLog : IDisposable
    {
        private readonly string _directory =
            Path.Combine(Path.GetTempPath(), "navishelper-logger-tests-" + Guid.NewGuid().ToString("N"));

        public IsolatedLog()
        {
            Directory.CreateDirectory(_directory);
        }

        public string ModelPath => Path.Combine(_directory, "model.nwd");

        public string ReadAll()
        {
            string path = Logger.GetLogFilePath(ModelPath);
            if (!File.Exists(path))
                return string.Empty;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        public void Dispose()
        {
            try { Directory.Delete(_directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
