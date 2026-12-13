using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class MeasureMinDistanceAutomationTests
{
    private readonly AutomationClearanceGuard _guard = new();
    private readonly object _view = new();
    private static CaptureCurrentViewResponse Rendered => new() { Apply = true, Captured = true, ImageWidth = 640, ImageHeight = 480 };

    [Theory]
    [InlineData(21, true, false)]
    [InlineData(22, true, false)]
    [InlineData(23, true, true)]
    [InlineData(23, false, false)]
    [InlineData(24, true, false)]
    public void OnlyAutomated2026IsGuarded(int major, bool automated, bool expected)
        => Assert.Equal(expected, AutomationClearanceGuard.Applies(major, automated));

    [Fact]
    public void ColdDryRunAndFailedCapturesNeverAuthorizeClearance()
    {
        Assert.Contains("capture_current_view", _guard.TryBegin(_view, 0));
        _guard.ObserveCapture(0, _view, new CaptureCurrentViewResponse(), 1);
        _guard.ObserveCapture(0, _view, new CaptureCurrentViewResponse { Captured = true }, 2);
        _guard.ObserveCapture(0, null, Rendered, 3);
        var preview = Rendered;
        preview.Apply = false;
        _guard.ObserveCapture(0, _view, preview, 4);
        Assert.NotNull(_guard.TryBegin(_view, 9000));
        Assert.NotNull(_guard.TryBegin(null, 9000));
    }

    [Fact]
    public void FirstRenderSettlesAndCooldownStartsAfterTheNativeCall()
    {
        _guard.ObserveCapture(0, _view, Rendered, 100);
        _guard.ObserveCapture(0, _view, Rendered, 3000);
        Assert.Contains("1 ms", _guard.TryBegin(_view, 6099));
        Assert.Null(_guard.TryBegin(_view, 6100));
        Assert.NotNull(_guard.TryBegin(_view, 12000));
        _guard.Finish(15000);
        Assert.Contains("1 ms", _guard.TryBegin(_view, 17999));
        Assert.Null(_guard.TryBegin(_view, 18000));
    }

    [Fact]
    public void ReplacingViewOrModelInvalidatesTheRenderEvenWithALateCallback()
    {
        _guard.ObserveCapture(0, _view, Rendered, 0);
        Assert.NotNull(_guard.TryBegin(new object(), 7000));
        Assert.NotNull(_guard.TryBegin(_view, 7100));
        var generation = _guard.Generation;
        _guard.Reset();
        _guard.ObserveCapture(generation, _view, Rendered, 8000);
        Assert.NotNull(_guard.TryBegin(_view, 15000));
        _guard.ObserveCapture(_guard.Generation, _view, Rendered, 16000);
        Assert.Null(_guard.TryBegin(_view, 22000));
    }

    [Theory]
    [InlineData("A", true, true)]
    [InlineData("B", true, true)]
    [InlineData("A", false, false)]
    [InlineData("B", false, true)]
    public void RejectContainersAndEmptyLeavesOnEitherSide(string side, bool geometry, bool children)
    {
        Assert.Contains("side " + side, AutomationClearanceGuard.CheckItem(side, geometry, children));
        Assert.Null(AutomationClearanceGuard.CheckItem(side, true, false));
    }
}
