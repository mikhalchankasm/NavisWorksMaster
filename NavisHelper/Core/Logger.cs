using System;
using System.IO;
using System.Text;
using System.Threading;

namespace NavisHelper.Core
{
    public static class Logger
    {
        private const long MaxLogFileBytes = 5 * 1024 * 1024;
        private const int BackupFileCount = 3;
        private static readonly Mutex LogMutex = new Mutex(false, @"Local\NavisHelper.Core.Logger");
        private static readonly TimeSpan BlockingMutexWait = TimeSpan.FromSeconds(2);

        /// <summary>Longest a non-blocking thread waits for the log mutex before it drops the write.</summary>
        internal static readonly TimeSpan NonBlockingMutexWait = TimeSpan.FromMilliseconds(20);

        [ThreadStatic]
        private static bool _nonBlockingThread;

        // Set after a non-blocking thread drops a write; its next attempts do not wait at all until one succeeds,
        // so a long-held mutex costs the UI thread one short wait rather than one per log line.
        [ThreadStatic]
        private static bool _nonBlockingThreadContended;

        private static long _droppedWriteCount;
        private static long _unreportedDroppedWriteCount;

        /// <summary>
        /// Marks the calling thread, the Navisworks UI thread, as one that must never block on the cross-process
        /// log mutex: its writes wait at most <see cref="NonBlockingMutexWait"/> and are dropped and counted when
        /// another thread or process holds the mutex. Other threads keep waiting up to two seconds.
        /// </summary>
        public static void MarkCurrentThreadNonBlocking()
        {
            _nonBlockingThread = true;
        }

        /// <summary>Writes dropped since the process started because the log mutex was busy.</summary>
        internal static long DroppedWriteCount => Interlocked.Read(ref _droppedWriteCount);

        public static void Info(string message, string context = null, string modelPath = null)
        {
            WriteLog("INFO", message, context, modelPath);
        }

        public static void Warn(string message, string context = null, string modelPath = null)
        {
            WriteLog("WARN", message, context, modelPath);
        }

        public static void Error(string message, string context = null, string modelPath = null)
        {
            WriteLog("ERROR", message, context, modelPath);
        }

        internal static void Diagnostic(string message, string context, bool transient = false, Mutex mutex = null)
        {
            WriteLog(transient ? "WARN" : "ERROR", message, context, null, waitForMutex: false, mutex: mutex);
        }

        internal static void WriteLog(string level, string message, string context, string modelPath, bool waitForMutex = true, Mutex mutex = null)
        {
            bool hasMutex = false;
            var logMutex = mutex ?? LogMutex;
            bool nonBlocking = waitForMutex && _nonBlockingThread;

            try
            {
                try
                {
                    hasMutex = logMutex.WaitOne(ResolveMutexWait(waitForMutex, nonBlocking));
                }
                catch (AbandonedMutexException)
                {
                    hasMutex = true;
                }

                if (nonBlocking)
                    _nonBlockingThreadContended = !hasMutex;

                if (!hasMutex)
                {
                    Interlocked.Increment(ref _droppedWriteCount);
                    Interlocked.Increment(ref _unreportedDroppedWriteCount);
                    return;
                }

                string logFileName = GetLogFileName(modelPath);
                string directory = Path.GetDirectoryName(logFileName);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                RotateLogFileIfNeeded(logFileName);

                string timestamp = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}]";
                string prefix = $"{timestamp} [{level}]";
                if (!string.IsNullOrEmpty(context))
                    prefix += $" [{context}]";

                long dropped = Interlocked.Exchange(ref _unreportedDroppedWriteCount, 0);
                try
                {
                    using (var stream = new FileStream(logFileName, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                    using (var writer = new StreamWriter(stream, Encoding.UTF8))
                    {
                        if (dropped > 0)
                            writer.WriteLine($"{timestamp} [WARN] [Logger] {dropped} log write(s) dropped while the log mutex was busy.");
                        writer.WriteLine($"{prefix} {message}");
                    }
                }
                catch
                {
                    // The notice may not have reached the file; keep the count for the next successful write.
                    if (dropped > 0)
                        Interlocked.Add(ref _unreportedDroppedWriteCount, dropped);
                    throw;
                }
            }
            catch
            {
                // Logging must never break Navisworks plugin commands or MCP requests.
            }
            finally
            {
                if (hasMutex)
                {
                    try
                    {
                        logMutex.ReleaseMutex();
                    }
                    catch
                    {
                        // Mutex cleanup failures must not escape logging; the logger cannot report itself.
                    }
                }
            }
        }

        /// <summary>How long a write from the calling thread would wait for the log mutex right now.</summary>
        internal static TimeSpan CurrentThreadMutexWait => ResolveMutexWait(true, _nonBlockingThread);

        private static TimeSpan ResolveMutexWait(bool waitForMutex, bool nonBlocking)
        {
            if (!waitForMutex)
                return TimeSpan.Zero;
            if (!nonBlocking)
                return BlockingMutexWait;
            return _nonBlockingThreadContended ? TimeSpan.Zero : NonBlockingMutexWait;
        }

        /// <summary>
        /// Environment variable that moves the default log file.
        ///
        /// This file is compiled into NavisHelper.McpServer.Tests, so a test run
        /// writes to the same `%TEMP%\navishelper_log.txt` that a live Navisworks
        /// host is writing to. Two sessions reading that log to diagnose a live
        /// problem found each other's xUnit stack traces interleaved with rig
        /// traffic, and had to work out whose worktree each trace came from before
        /// they could use the file. Diagnosis is what this log is for, so polluting
        /// it defeats its purpose.
        /// </summary>
        public const string LogFileOverrideVariable = "NAVISHELPER_LOG_FILE";

        /// <summary>
        /// The default log path, given the override's value. Separated from the
        /// environment read so it can be tested without setting a process-wide
        /// variable that parallel tests would race on.
        /// </summary>
        public static string ResolveDefaultLogFilePath(string overrideValue)
        {
            if (!string.IsNullOrWhiteSpace(overrideValue))
                return overrideValue.Trim();

            return Path.Combine(Path.GetTempPath(), "navishelper_log.txt");
        }

        public static string GetLogFilePath(string modelPath = null)
        {
            if (string.IsNullOrEmpty(modelPath))
            {
                string overrideValue = null;
                try
                {
                    overrideValue = Environment.GetEnvironmentVariable(LogFileOverrideVariable);
                }
                catch
                {
                    // Reading the environment must never break a log write.
                }

                return ResolveDefaultLogFilePath(overrideValue);
            }

            string directory = Path.GetDirectoryName(modelPath);
            if (string.IsNullOrEmpty(directory))
                directory = Path.GetTempPath();

            string fileName = Path.GetFileNameWithoutExtension(modelPath);
            if (string.IsNullOrEmpty(fileName))
                fileName = "navishelper";

            return Path.Combine(directory, fileName + "_navishelper_log.txt");
        }

        private static string GetLogFileName(string modelPath)
        {
            return GetLogFilePath(modelPath);
        }

        private static void RotateLogFileIfNeeded(string logFileName)
        {
            try
            {
                if (string.IsNullOrEmpty(logFileName) || !File.Exists(logFileName))
                    return;

                var info = new FileInfo(logFileName);
                if (info.Length < MaxLogFileBytes)
                    return;

                var oldestBackupPath = GetBackupPath(logFileName, BackupFileCount);
                if (File.Exists(oldestBackupPath))
                    File.Delete(oldestBackupPath);

                for (var index = BackupFileCount - 1; index >= 1; index--)
                {
                    var sourcePath = GetBackupPath(logFileName, index);
                    if (!File.Exists(sourcePath))
                        continue;

                    File.Move(sourcePath, GetBackupPath(logFileName, index + 1));
                }

                File.Move(logFileName, GetBackupPath(logFileName, 1));
            }
            catch
            {
                // Rotation is best effort; reporting its failure through Logger would recurse.
            }
        }

        private static string GetBackupPath(string logFileName, int index)
        {
            return logFileName + "." + index;
        }
    }
}
