using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class AtomicScreenshotPublisherTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "screenshot-" + Guid.NewGuid().ToString("N"));
    private string Output => Path.Combine(_directory, "view.png");
    private int _captures;
    private string? _temporary;

    public AtomicScreenshotPublisherTests() => Directory.CreateDirectory(_directory);
    public void Dispose() => Directory.Delete(_directory, true);
    private bool Capture(string path)
    {
        _captures++;
        _temporary = path;
        Assert.Equal(_directory, Path.GetDirectoryName(path));
        File.WriteAllText(path, "new");
        return true;
    }
    private void AssertResult(string expected, int captures = 1)
    {
        Assert.Equal(expected, File.ReadAllText(Output));
        Assert.Equal(captures, _captures);
        Assert.Equal(new[] { Output }, Directory.GetFiles(_directory));
    }
    private static IOException Failure(int code) => new("injected", unchecked((int)0x80070000) | code);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingDestinationPublishesOnce(bool overwrite)
    {
        Assert.True(AtomicScreenshotPublisher.CaptureAndPublish(Output, overwrite, Capture));
        AssertResult("new");
    }

    [Theory]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(1175)]
    public void TransientReplaceRetriesSameCapture(int code)
    {
        File.WriteAllText(Output, "old");
        var attempts = 0;
        var waited = 0;
        Assert.True(AtomicScreenshotPublisher.CaptureAndPublish(Output, true, Capture, replace: (source, target, backup) =>
        {
            Assert.Equal(_temporary, source);
            Assert.Equal("new", File.ReadAllText(source));
            if (++attempts <= 2) throw Failure(code);
            File.Replace(source, target, backup);
        }, delay: ms => waited += ms, elapsedMilliseconds: () => 0));
        Assert.Equal(3, attempts);
        Assert.Equal(60, waited);
        AssertResult("new");
    }

    [Theory]
    [InlineData(32, 5, 260)]
    [InlineData(33, 5, 260)]
    [InlineData(1175, 5, 260)]
    [InlineData(5, 1, 0)]
    [InlineData(1176, 1, 0)]
    [InlineData(1177, 1, 0)]
    [InlineData(112, 1, 0)]
    public void PersistentOrNonTransientFailurePreservesOriginal(int code, int expectedAttempts, int expectedWait)
    {
        File.WriteAllText(Output, "old");
        var attempts = 0;
        var waited = 0;
        var error = Assert.Throws<IOException>(() => AtomicScreenshotPublisher.CaptureAndPublish(Output, true, Capture,
            replace: (_, _, _) => { attempts++; throw Failure(code); }, delay: ms => waited += ms, elapsedMilliseconds: () => 0));
        Assert.Equal(expectedAttempts, attempts);
        Assert.Equal(expectedWait, waited);
        Assert.Contains("code " + code + ", HRESULT 0x8007", AtomicScreenshotPublisher.DescribeFailure(error));
        if (code == 1175) Assert.Contains("Close applications", AtomicScreenshotPublisher.DescribeFailure(error));
        AssertResult("old");
    }

    [Fact]
    public void RestoreWhenNativeReplaceMovesOriginalBeforeFailing()
    {
        File.WriteAllText(Output, "old");
        Assert.Throws<IOException>(() => AtomicScreenshotPublisher.CaptureAndPublish(Output, true, Capture,
            replace: (_, target, backup) => { File.Move(target, backup); throw Failure(1177); }));
        AssertResult("old");
    }

    [Fact]
    public void SlowReplacementConsumesRetryBudget()
    {
        File.WriteAllText(Output, "old");
        long elapsed = 0;
        var waited = 0;
        var attempts = 0;
        Assert.Throws<IOException>(() => AtomicScreenshotPublisher.CaptureAndPublish(Output, true, Capture,
            replace: (_, _, _) => { attempts++; elapsed += 295; throw Failure(1175); },
            delay: ms => { waited += ms; elapsed += ms; }, elapsedMilliseconds: () => elapsed));
        Assert.Equal(1, attempts);
        Assert.Equal(5, waited);
        AssertResult("old");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DestinationAppearingBeforeMoveRequiresPermission(bool overwrite)
    {
        bool Publish() => AtomicScreenshotPublisher.CaptureAndPublish(Output, overwrite, Capture,
            move: (_, target) => { File.WriteAllText(target, "racer"); throw Failure(183); }, delay: _ => { }, elapsedMilliseconds: () => 0);
        if (overwrite) Assert.True(Publish());
        else Assert.Throws<IOException>(() => Publish());
        AssertResult(overwrite ? "new" : "racer");
    }

    [Fact]
    public void DestinationDisappearingBeforeReplaceMovesSameCapture()
    {
        File.WriteAllText(Output, "old");
        Assert.True(AtomicScreenshotPublisher.CaptureAndPublish(Output, true, Capture,
            replace: (_, target, _) => { File.Delete(target); throw Failure(2); }, delay: _ => { }, elapsedMilliseconds: () => 0));
        AssertResult("new");
    }

    [Fact]
    public void MoveSharingErrorIsNotRetried()
    {
        var waits = 0;
        Assert.Throws<IOException>(() => AtomicScreenshotPublisher.CaptureAndPublish(Output, true, Capture,
            move: (_, _) => throw Failure(32), delay: _ => waits++));
        Assert.Equal(0, waits);
        Assert.Equal(1, _captures);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoOverwritePreservesExistingOrCaptureRace(bool duringCapture)
    {
        if (!duringCapture) File.WriteAllText(Output, "old");
        Assert.Throws<IOException>(() => AtomicScreenshotPublisher.CaptureAndPublish(Output, false, path =>
        {
            Capture(path);
            if (duringCapture) File.WriteAllText(Output, "old");
            return true;
        }));
        AssertResult("old");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void CancellationAndDeadlineStopBeforePublishing(bool cancel, bool duringBackoff)
    {
        File.WriteAllText(Output, "old");
        using var cancellation = new CancellationTokenSource();
        long elapsed = 0;
        void Stop() { if (cancel) cancellation.Cancel(); else elapsed = 15; }
        using var scope = HostRequestDeadline.Begin(15, () => elapsed, cancellation.Token);
        if (!duringBackoff) Stop();
        var attempts = 0;
        Assert.Throws<OperationCanceledException>(() => AtomicScreenshotPublisher.CaptureAndPublish(Output, true, Capture,
            replace: (_, _, _) => { attempts++; throw Failure(1175); }, delay: ms =>
            {
                Assert.InRange(ms, 1, 10);
                elapsed += ms;
                if (cancel) Stop();
            }, elapsedMilliseconds: () => 0));
        Assert.Equal(duringBackoff ? 1 : 0, attempts);
        AssertResult("old", duringBackoff ? 1 : 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedCaptureCleansTemporaryFile(bool throws)
    {
        bool Publish() => AtomicScreenshotPublisher.CaptureAndPublish(Output, true, path =>
        {
            Capture(path);
            if (throws) throw new IOException("capture failed");
            return false;
        });
        if (throws) Assert.Throws<IOException>(() => Publish());
        else Assert.False(Publish());
        Assert.Empty(Directory.GetFiles(_directory));
        Assert.Equal(1, _captures);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WindowsRealLockPreservesOriginalOrSucceedsAfterRelease(bool release)
    {
        if (!OperatingSystem.IsWindows()) return;
        File.WriteAllText(Output, "old");
        using var held = File.Open(Output, FileMode.Open, FileAccess.Read, FileShare.Read);
        var waits = 0;
        bool Publish() => AtomicScreenshotPublisher.CaptureAndPublish(Output, true, Capture, delay: ms =>
        {
            waits++;
            Assert.Equal("old", File.ReadAllText(Output));
            if (release) held.Dispose();
            Thread.Sleep(ms);
        });
        if (release) Assert.True(Publish());
        else Assert.Throws<IOException>(() => Publish());
        Assert.True(waits > 0);
        AssertResult(release ? "new" : "old");
    }

    [Fact]
    public void WindowsReadOnlyDestinationFailsSafely()
    {
        if (!OperatingSystem.IsWindows()) return;
        File.WriteAllText(Output, "old");
        File.SetAttributes(Output, FileAttributes.ReadOnly);
        try
        {
            var error = Assert.ThrowsAny<Exception>(() => AtomicScreenshotPublisher.CaptureAndPublish(Output, true, Capture));
            Assert.True(error is UnauthorizedAccessException || error is IOException);
            Assert.Contains("code 5, HRESULT 0x80070005", AtomicScreenshotPublisher.DescribeFailure(error));
            Assert.Contains("permissions", AtomicScreenshotPublisher.DescribeFailure(error));
            AssertResult("old");
        }
        finally { File.SetAttributes(Output, FileAttributes.Normal); }
    }
}
