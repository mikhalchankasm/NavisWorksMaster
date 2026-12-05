using System.Diagnostics;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class NavisworksLaunchInputTests
{
    [Fact]
    public async Task StartAsync_ConcurrentCalls_DecideAndLaunchOneAtATime()
    {
        var root = Directory.CreateTempSubdirectory("nh_launch_gate_").FullName;
        try
        {
            var roamer = Path.Combine(root, "Roamer.exe");
            var model = Path.Combine(root, "nh-launch-gate-" + Guid.NewGuid().ToString("N") + ".nwd");
            File.WriteAllText(roamer, "stub");
            File.WriteAllText(model, "stub");
            using var launcher = new BlockingProcessLauncher();
            var service = CreateService(root, launcher, roamer);
            var ct = TestContext.Current.CancellationToken;

            var first = Task.Run(() => service.StartAsync("2026", model, false, false, 30, ct), ct);
            await launcher.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            var second = Task.Run(() => service.StartAsync("2026", model, false, false, 30, ct), ct);
            await Task.Delay(300, ct);
            Assert.Equal(1, launcher.StartCount); // the second call waits for the first decision
            Assert.False(second.IsCompleted);

            launcher.Release.Set();
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(30), ct);
            Assert.Equal(2, launcher.StartCount);
            Assert.Equal(1, launcher.MaxConcurrent);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task StartAsync_RefusesRelativeUncAndNonModelPathsBeforeLaunching()
    {
        var root = Directory.CreateTempSubdirectory("nh_launch_path_").FullName;
        try
        {
            var notAModel = Path.Combine(root, "model.txt");
            File.WriteAllText(notAModel, "stub");
            using var launcher = new BlockingProcessLauncher();
            var service = CreateService(root, launcher, notAModel);
            var ct = TestContext.Current.CancellationToken;

            await Assert.ThrowsAsync<ArgumentException>(() => service.StartAsync("2026", @"models\model.nwd", false, false, 30, ct));
            await Assert.ThrowsAsync<ArgumentException>(() => service.StartAsync("2026", notAModel, false, false, 30, ct));
            if (!HiddenFileTransferRunner.ParseAllowUnc(Environment.GetEnvironmentVariable(HiddenFileTransferRunner.AllowUncPathsEnvironmentVariable)))
            {
                var unc = await Assert.ThrowsAsync<ArgumentException>(() =>
                    service.StartAsync("2026", @"\\server.invalid\share\model.nwd", false, false, 30, ct));
                Assert.Contains(HiddenFileTransferRunner.AllowUncPathsEnvironmentVariable, unc.Message, StringComparison.Ordinal);
            }

            Assert.Equal(0, launcher.StartCount);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SelectRecentFiles_ProbesOnlyWhatTheLimitNeedsAndSkipsUncUnlessOptedIn()
    {
        var paths = new[] { @"\\server\share\a.nwd", @"D:\m\missing.nwd", @"D:\m\b.nwd", @"D:\m\c.nwd" };
        var newest = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        NavisworksRecentFileInfo[] Entries() => paths
            .Select((path, index) => new NavisworksRecentFileInfo { Path = path, Slot = index, LastOpenedUtc = newest.AddDays(-index) })
            .Reverse().ToArray();
        var probed = new List<string>();
        bool Exists(string path)
        {
            probed.Add(path);
            return !path.Contains("missing", StringComparison.Ordinal);
        }

        var warnings = new List<string>();
        var files = NavisworksRecentFilesService.SelectRecentFiles(Entries(), 1, existingOnly: true, allowUnc: false, Exists, warnings);
        Assert.Equal(new[] { paths[2] }, files.Select(file => file.Path));
        Assert.Equal(new[] { paths[1], paths[2] }, probed);
        Assert.Contains(warnings, warning => warning.Contains(HiddenFileTransferRunner.AllowUncPathsEnvironmentVariable, StringComparison.Ordinal));

        probed.Clear();
        files = NavisworksRecentFilesService.SelectRecentFiles(Entries(), 2, existingOnly: false, allowUnc: true, Exists, new List<string>());
        Assert.Equal(new[] { paths[0], paths[1] }, files.Select(file => file.Path));
        Assert.Equal(new[] { paths[0], paths[1] }, probed);
        Assert.False(files[1].Exists);
    }

    private static NavisworksLaunchService CreateService(string root, INavisworksProcessLauncher launcher, string roamer)
    {
        var logger = new McpCallLogger(Path.Combine(root, "logs"));
        return new NavisworksLaunchService(new HostBridgeClient(logger), logger, new NavisworksRecentFilesService(), launcher, _ => roamer);
    }

    private sealed class BlockingProcessLauncher : INavisworksProcessLauncher, IDisposable
    {
        private readonly object _lock = new();
        private int _current;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new(false);
        public int StartCount { get; private set; }
        public int MaxConcurrent { get; private set; }

        public INavisworksProcess Start(ProcessStartInfo startInfo)
        {
            lock (_lock)
            {
                StartCount++;
                MaxConcurrent = Math.Max(MaxConcurrent, ++_current);
            }

            Entered.TrySetResult();
            Release.Wait(TimeSpan.FromSeconds(20));
            lock (_lock)
                _current--;
            return new ExitedProcess();
        }

        public void Dispose() => Release.Dispose();
    }

    private sealed class ExitedProcess : INavisworksProcess
    {
        public int Id => 90001;
        public bool HasExited => true;
        public int? TryGetExitCode() => 0;
        public void Dispose() { }
    }
}
