using System.Diagnostics;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class DesktopLaunchTests
{
    private static readonly string Executable = Path.GetFullPath(Path.Combine("desktop-test", "Roamer.exe"));
    private static readonly string Model = Path.GetFullPath(Path.Combine("desktop-test", "Порт & Бухта %PATH% (1).nwd"));
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void DefaultsRemainDirect()
    {
        Assert.False(NavisworksDesktopLaunch.ValidateMode("direct", "", false));
        foreach (var method in new[]
        {
            typeof(NavisworksStartupTools).GetMethod("StartNavisworks"),
            typeof(NavisworksLaunchService).GetMethod("StartAsync"),
        })
            Assert.Equal("direct", method!.GetParameters().Single(p => p.Name == "launchMode").DefaultValue);
    }

    [Theory]
    [InlineData(null, "", true)]
    [InlineData("", "", true)]
    [InlineData("shell", "", true)]
    [InlineData("desktop", "", true)]
    [InlineData("desktop", "model.nwd", false)]
    public void InvalidModeOrMissingDesktopRequirementsFail(string mode, string path, bool wait) =>
        Assert.Throws<ArgumentException>(() => NavisworksDesktopLaunch.ValidateMode(mode, path, wait));

    [Fact]
    public void ArgumentIsOneQuotedLiteralWithUnicodeAndMetacharacters() =>
        Assert.Equal("\"" + Model + "\"", NavisworksDesktopLaunch.FileArgument(Model));

    [Theory]
    [InlineData("model.nwd")]
    [InlineData("/other.nwd\" /switch")]
    [InlineData("bad\".nwd")]
    [InlineData("bad\0.nwd")]
    [InlineData("bad\r\n.nwd")]
    [InlineData("bad\t.nwd")]
    [InlineData("model.nwd\\")]
    [InlineData("model.exe")]
    public void UnsafeArgumentRejected(string path)
    {
        if (path != "model.nwd" && path != "model.nwd\\")
            path = Path.Combine(Path.GetDirectoryName(Model)!, path);
        Assert.Throws<ArgumentException>(() => NavisworksDesktopLaunch.FileArgument(path));
    }

    [Fact]
    public void BindingRequiresNewPidExactExecutableSessionAndLaunchTime()
    {
        var now = DateTime.UtcNow;
        var correct = new DesktopRoamer(42, Executable, 7, now);
        var rejected = new[]
        {
            correct with { Pid = 41 },
            correct with { Executable = Executable + ".other" },
            correct with { SessionId = 8 },
            correct with { StartedUtc = now.AddSeconds(-1) },
        };
        Assert.Null(NavisworksDesktopLaunch.SelectNew(rejected, new() { 41 }, Executable, 7, now));
        Assert.Same(correct, NavisworksDesktopLaunch.SelectNew(rejected.Append(correct).ToArray(), new() { 41 }, Executable, 7, now));
        Assert.Throws<InvalidOperationException>(() => NavisworksDesktopLaunch.SelectNew(
            new[] { correct, correct with { Pid = 43 } }, new(), Executable, 7, now));
    }

    [Fact]
    public async Task SuccessBindsPidAndProvesFullDocument()
    {
        var shell = new FakeShell();
        var response = Response();
        await Run(shell, response);
        Assert.True(response.Started);
        Assert.True(response.ProcessCreated);
        Assert.Equal(42, response.ProcessId);
        Assert.Equal(response.ProcessId, response.Host!.Pid);
        Assert.Equal(StartNavisworksOutcomes.HostReady, response.Outcome);
        Assert.Equal((Executable, "\"" + Model + "\"", Path.GetDirectoryName(Executable)), shell.Invocation);
        Assert.True(shell.Process.Disposed);
    }

    [Theory]
    [InlineData("pid")]
    [InlineData("hostPid")]
    [InlineData("path")]
    [InlineData("relativePath")]
    [InlineData("instance")]
    [InlineData("version")]
    [InlineData("inactive")]
    public async Task DiscoveryOrStatusMismatchCannotSucceed(string mismatch)
    {
        var response = Response();
        var host = Host();
        var status = Status();
        switch (mismatch)
        {
            case "pid": status.Pid++; break;
            case "hostPid": host.Pid++; break;
            case "path": status.DocumentFileName = Path.Combine(Path.GetDirectoryName(Model)!, "other", Path.GetFileName(Model)); break;
            case "relativePath": status.DocumentFileName = Path.GetFileName(Model); break;
            case "instance": status.InstanceId = "other"; break;
            case "version": host.NavisworksVersion = "2025"; break;
            case "inactive": status.HasActiveDocument = false; break;
        }
        await Run(new FakeShell(), response, () => new[] { host }, (_, _) => Task.FromResult(status), TimeSpan.FromMilliseconds(30));
        Assert.False(response.Started);
        Assert.False(response.HostReady);
        Assert.Null(response.Host);
        Assert.Equal(StartNavisworksOutcomes.HostTimeout, response.Outcome);
    }

    [Theory]
    [InlineData("session")]
    [InlineData("executable")]
    [InlineData("oldPid")]
    public async Task ProcessMismatchCannotBind(string mismatch)
    {
        var shell = new FakeShell
        {
            SnapshotOverride = (self, _) => new[] { mismatch switch
            {
                "session" => self.Identity with { SessionId = 8 },
                "executable" => self.Identity with { Executable = Executable + ".other" },
                _ => self.Identity,
            } },
            IncludeBefore = mismatch == "oldPid",
        };
        var response = Response();
        await Run(shell, response, timeout: TimeSpan.FromMilliseconds(30));
        Assert.Null(response.ProcessId);
        Assert.False(response.ProcessCreated);
        Assert.False(response.Started);
    }

    [Fact]
    public void AttachCandidatesMustBeInSameSessionAndExecutable()
    {
        var shell = new FakeShell { IncludeBefore = true };
        var helper = new NavisworksDesktopLaunch(shell);
        Assert.Single(helper.SameSessionHosts(new[] { Host() }, Executable));
        shell.Identity = shell.Identity with { SessionId = 8 };
        Assert.Empty(helper.SameSessionHosts(new[] { Host() }, Executable));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AmbiguityBeforeBindingOrDuringProofFailsClosed(bool duringProof)
    {
        var shell = new FakeShell
        {
            SnapshotOverride = (self, poll) => poll >= (duringProof ? 2 : 1)
                ? new[] { self.Identity, self.Identity with { Pid = 43 } } : new[] { self.Identity },
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(shell, Response()));
    }

    [Fact]
    public async Task ExitDuringRecheckKeepsBoundProcessDiagnostics()
    {
        var shell = new FakeShell
        {
            SnapshotOverride = (self, poll) =>
            {
                if (poll == 1) return new[] { self.Identity };
                self.Process.Exited = true;
                self.Process.ExitCode = 2;
                return new[] { self.Identity with { Pid = 43 } };
            },
        };
        var response = Response();
        await Run(shell, response);
        Assert.Equal(42, response.ProcessId);
        Assert.Equal(2, response.ExitCode);
        Assert.Equal(StartNavisworksOutcomes.ProcessExited, response.Outcome);
    }

    [Fact]
    public async Task LateFinalSnapshotCannotReportSuccess()
    {
        var shell = new FakeShell
        {
            SnapshotOverride = (self, poll) =>
            {
                if (poll > 1) Thread.Sleep(300);
                return new[] { self.Identity };
            },
        };
        var response = Response();
        await Run(shell, response, timeout: TimeSpan.FromMilliseconds(100));
        Assert.Equal(StartNavisworksOutcomes.HostTimeout, response.Outcome);
        Assert.False(response.HostReady);
    }

    [Fact]
    public async Task MissingShellFailsWithoutFallback()
    {
        var shell = new FakeShell { Execute = _ => throw new InvalidOperationException("No desktop shell") };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(shell, Response()));
        Assert.False(shell.Process.Disposed); // No process was opened.
    }

    [Fact]
    public async Task CallerCancellationBeforeLaunchAndDuringProofPropagates()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var shell = new FakeShell();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new NavisworksDesktopLaunch(shell)
            .StartAsync(Response(), () => new[] { Host() }, (_, _) => Task.FromResult(Status()), TimeSpan.FromSeconds(1), cancellation.Token));
        Assert.Null(shell.Invocation);
        using var during = CancellationTokenSource.CreateLinkedTokenSource(Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new NavisworksDesktopLaunch(shell)
            .StartAsync(Response(), () => new[] { Host() }, (_, _) =>
            {
                during.Cancel();
                return Task.FromResult(Status());
            }, TimeSpan.FromSeconds(1), during.Token));
        Assert.True(shell.Process.Disposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnresponsiveShellOrProbeIsBoundedEvenWhenItIgnoresToken(bool blockShell)
    {
        var never = new TaskCompletionSource<HostStatusResponse>();
        var shell = new FakeShell { Execute = _ => blockShell ? never.Task : Task.CompletedTask };
        var response = Response();
        var elapsed = Stopwatch.StartNew();
        await Run(shell, response, probe: (_, _) => never.Task, timeout: TimeSpan.FromMilliseconds(40));
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(2));
        Assert.False(response.Started);
        Assert.Equal(StartNavisworksOutcomes.HostTimeout, response.Outcome);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task ExitedDesktopProcessCannotHandoffToAnotherPid(int exitCode)
    {
        var shell = new FakeShell();
        shell.Process.Exited = true;
        shell.Process.ExitCode = exitCode;
        var response = Response();
        await Run(shell, response, () => new[] { new NavisworksHostInfo { Pid = 43 } });
        Assert.False(response.HostReady);
        Assert.True(response.ProcessExited);
        Assert.Equal(exitCode, response.ExitCode);
        Assert.Equal(StartNavisworksOutcomes.ProcessExited, response.Outcome);
    }

    [Theory]
    [InlineData(2, 24999, false)]
    [InlineData(2, 25000, true)]
    [InlineData(2, 30000, true)]
    [InlineData(2, 35000, true)]
    [InlineData(2, 35001, false)]
    [InlineData(0, 30000, false)]
    [InlineData(1, 30000, false)]
    [InlineData(null, 30000, false)]
    public void LicensingHintIsOnlyAPossibilityWithinDefinedBoundaries(int? code, long ms, bool expected)
    {
        var response = new StartNavisworksResponse { ProcessExited = true, ExitCode = code, StartupElapsedMs = ms };
        NavisworksDesktopLaunch.AddLicensingHint(response);
        Assert.Equal(expected, response.Warnings.Count == 1);
        if (expected)
        {
            Assert.Contains("may indicate", response.Warnings[0]);
            Assert.Contains("logs", response.Warnings[0]);
            Assert.Contains("do not prove", response.Warnings[0]);
        }
    }

    [Fact]
    public async Task ServiceRejectsMissingRelativeOrNonexistentDesktopFileBeforeAnyLaunch()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "desktop-input-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var logger = new McpCallLogger(root);
            var service = new NavisworksLaunchService(new HostBridgeClient(logger), logger, new NavisworksRecentFilesService(),
                new ForbiddenDirectLauncher(), _ => throw new InvalidOperationException("Version resolution must not be reached."));
            await Assert.ThrowsAsync<ArgumentException>(() => service.StartAsync("2026", "", true, true, 1, Token, "desktop"));
            await Assert.ThrowsAsync<ArgumentException>(() => service.StartAsync("2026", "model.nwd", false, true, 1, Token, "desktop"));
            await Assert.ThrowsAsync<FileNotFoundException>(() => service.StartAsync(
                "2026", Path.Combine(root, "missing.nwd"), false, true, 1, Token, "desktop"));
        }
        finally { Directory.Delete(root, true); }
    }

    private static StartNavisworksResponse Response() => new()
        { RoamerPath = Executable, FilePath = Model, NavisworksVersion = "2026", WaitedForHost = true };
    private static NavisworksHostInfo Host() => new() { Pid = 42, InstanceId = "desktop", NavisworksVersion = "2026" };
    private static HostStatusResponse Status() => new()
        { Pid = 42, InstanceId = "desktop", HasActiveDocument = true, DocumentFileName = Model };
    private static Task Run(FakeShell shell, StartNavisworksResponse response,
        Func<IReadOnlyList<NavisworksHostInfo>>? hosts = null,
        Func<NavisworksHostInfo, CancellationToken, Task<HostStatusResponse>>? probe = null, TimeSpan? timeout = null) =>
        new NavisworksDesktopLaunch(shell).StartAsync(response, hosts ?? (() => new[] { Host() }),
            probe ?? ((_, _) => Task.FromResult(Status())), timeout ?? TimeSpan.FromSeconds(1), Token);

    private sealed class FakeShell : IDesktopShell
    {
        private int _poll;
        public int SessionId => 7;
        public bool IncludeBefore { get; init; }
        public DesktopRoamer Identity { get; set; } = new(42, Executable, 7, DateTime.UtcNow);
        public FakeProcess Process { get; } = new();
        public Func<CancellationToken, Task>? Execute { get; init; }
        public Func<FakeShell, int, IReadOnlyList<DesktopRoamer>>? SnapshotOverride { get; init; }
        public (string, string, string?)? Invocation { get; private set; }
        public IReadOnlyList<DesktopRoamer> Snapshot() => Invocation == null
            ? IncludeBefore ? new[] { Identity } : Array.Empty<DesktopRoamer>()
            : SnapshotOverride?.Invoke(this, ++_poll) ?? new[] { Identity };
        public Task ExecuteAsync(string executable, string argument, string directory, CancellationToken token)
        {
            Invocation = (executable, argument, directory);
            Identity = Identity with { StartedUtc = DateTime.UtcNow };
            return Execute?.Invoke(token) ?? Task.CompletedTask;
        }
        public INavisworksProcess Open(DesktopRoamer identity) => Process;
    }

    private sealed class FakeProcess : INavisworksProcess
    {
        public int Id => 42;
        public bool Exited { get; set; }
        public bool HasExited => Exited;
        public int ExitCode { get; set; }
        public bool Disposed { get; private set; }
        public int? TryGetExitCode() => ExitCode;
        public void Dispose() => Disposed = true;
    }

    private sealed class ForbiddenDirectLauncher : INavisworksProcessLauncher
    {
        public INavisworksProcess Start(ProcessStartInfo info) => throw new InvalidOperationException("Direct launch is forbidden in this test.");
    }
}
