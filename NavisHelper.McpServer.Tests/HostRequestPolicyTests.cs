using ModelContextProtocol.Server;
using NavisHelper.McpServer.Services;
using NavisHelper.Agent.Contracts;
using System.Reflection;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class TimelinerSimulationTests
{
    private static readonly DateTime Start = new DateTime(2030, 2, 3);
    private static TimelinerSimulationRequest Request(int steps = 2, string path = "0/1") =>
        new TimelinerSimulationRequest { IndexPath = path, SceneId = "REF:" + new string('A', 64), Steps = steps };
    private static TimelinerSimulationSample Sample(DateTime date, DateTime start, bool active = true, double motion = 10) =>
        new TimelinerSimulationSample { ObservedDate = date, TaskActive = active && date >= start && date <= start.AddSeconds(4),
            Displacement = new AnimatorPlaySample { XMm = date == start.AddSeconds(2) ? motion : 0 } };
    private static Tuple<DateTime, DateTime> Range() => Tuple.Create(Start.AddDays(-2), Start.AddDays(10));

    private static TimelinerSimulationSample Stationary(DateTime requested) => new()
    {
        ObservedDate = Range().Item1,
        TaskActive = requested >= Start && requested < Start.AddSeconds(4),
        Displacement = new AnimatorPlaySample { XMm = Math.Max(0, Math.Min(2000, (requested - Start).TotalSeconds * 500)) }
    };

    [Fact]
    public void ColdNativeActivationInitializesClockWhileSeeksDriveOnlyActivityAndGeometry()
    {
        var clock = new DateTime(1970, 1, 1); var stopped = false;
        var result = TimelinerSimulation.Run(Request(), Start, Start.AddSeconds(4),
            () => { clock = Range().Item1; return Range(); }, date =>
            {
                var sample = Stationary(date); sample.ObservedDate = clock; return sample;
            }, () => stopped = true, () => stopped, () => clock);
        Assert.Equal("success", result.Status); Assert.True(result.Restored); Assert.True(result.ClockInitialized);
        Assert.Equal(new DateTime(1970, 1, 1), result.ClockBefore); Assert.Equal(Range().Item1, result.ClockAfter);
        Assert.False(result.DatesVerified); Assert.Equal("stationary_range_start", result.ClockMode);
    }

    [Fact]
    public void NativeStationaryUiClockKeepsRawDatesAndRequiresIndependentEvidence()
    {
        var result = TimelinerSimulation.Run(Request(24), Start, Start.AddSeconds(4), Range, Stationary, () => { }, () => true);
        Assert.Equal("success", result.Status); Assert.True(result.Restored);
        Assert.Equal("stationary_range_start", result.ClockMode); Assert.False(result.DatesVerified);
        Assert.All(result.Samples, sample => Assert.Equal(Range().Item1, sample.ObservedDate));
        Assert.False(result.Samples[0].TaskActive); Assert.True(result.Samples[1].TaskActive);
        Assert.True(result.Samples[13].TaskActive); Assert.Equal(1000, result.Samples[13].Displacement.XMm);
        Assert.False(result.Samples[25].TaskActive); Assert.False(result.Samples[26].TaskActive);
        var exact = TimelinerSimulation.Run(Request(), Start, Start.AddSeconds(4), Range,
            date => Sample(date, Start), () => { }, () => true);
        Assert.Equal("exact", exact.ClockMode); Assert.True(exact.DatesVerified);
    }

    [Theory]
    [InlineData("zero")] [InlineData("constant")] [InlineData("start")] [InlineData("interior")] [InlineData("end")]
    public void StationaryClockCannotSucceedWithoutMotionAndCompleteActivityTransitions(string missing)
    {
        var result = TimelinerSimulation.Run(Request(4), Start, Start.AddSeconds(4), Range, date =>
        {
            var sample = Stationary(date);
            if (missing == "zero" || missing == "constant") sample.Displacement.XMm = missing == "zero" ? 0 : 10;
            if ((missing == "start" && date == Start) || (missing == "interior" && date == Start.AddSeconds(1))) sample.TaskActive = false;
            if (missing == "end" && date == Start.AddSeconds(4)) sample.TaskActive = true;
            return sample;
        }, () => { }, () => true);
        Assert.Equal("unobserved_motion", result.Status); Assert.True(result.Restored); Assert.False(result.DatesVerified);
    }

    [Theory]
    [InlineData("exact_then_stationary")] [InlineData("stationary_then_exact")] [InlineData("drift")]
    [InlineData("unexpected_constant")] [InlineData("active_before")] [InlineData("active_after")]
    public void NativeClockMismatchOrOutsideActivityFailsAndRestores(string fault)
    {
        var calls = 0; var stopped = false; var verified = false;
        Assert.Throws<InvalidOperationException>(() => TimelinerSimulation.Run(Request(), Start, Start.AddSeconds(4), Range, date =>
        {
            var sample = Stationary(date); calls++;
            if (fault == "exact_then_stationary" && calls == 1 || fault == "stationary_then_exact" && calls > 1) sample.ObservedDate = date;
            if (fault == "drift") sample.ObservedDate = Range().Item1.AddTicks(calls);
            if (fault == "unexpected_constant") sample.ObservedDate = Start;
            if (fault == "active_before" && date < Start || fault == "active_after" && date > Start.AddSeconds(4)) sample.TaskActive = true;
            return sample;
        }, () => stopped = true, () => { verified = true; return true; }));
        Assert.True(stopped); Assert.True(verified);
    }

    [Theory]
    [InlineData("cold", "range", true, true)] [InlineData("warm", "same", true, false)]
    [InlineData("warm", "range", false, false)] [InlineData("cold", "unexpected", false, false)]
    [InlineData("near_epoch", "range", false, false)] [InlineData("cold", "same", true, false)]
    public void OnlyExactWarmRestorationOrVerifiedColdInitializationIsAccepted(string initial, string final, bool accepted, bool initialized)
    {
        var before = initial == "cold" ? new DateTime(1970, 1, 1) : initial == "near_epoch" ? new DateTime(1970, 1, 1).AddTicks(1) : Start;
        var clock = before;
        TimelinerSimulationResponse Run() => TimelinerSimulation.Run(Request(), Start, Start.AddSeconds(4), Range, Stationary,
            () => clock = final == "range" ? Range().Item1 : final == "same" ? before : Start.AddDays(20), () => true, () => clock);
        if (!accepted) { Assert.Throws<InvalidOperationException>(Run); return; }
        var result = Run();
        Assert.True(result.Restored); Assert.Equal(initialized, result.ClockInitialized);
        Assert.Equal(before, result.ClockBefore); Assert.Equal(clock, result.ClockAfter);
    }

    [Theory]
    [InlineData("unknown_range")] [InlineData("geometry")] [InlineData("busy")]
    public void ColdClockExceptionRequiresKnownRangeAndStoppedInactiveRestoredGeometry(string fault)
    {
        var clock = new DateTime(1970, 1, 1); var stopped = false; var verified = false; var reads = 0;
        var error = Assert.Throws<InvalidOperationException>(() => TimelinerSimulation.Run(Request(), Start, Start.AddSeconds(4),
            () => fault == "unknown_range" ? throw new InvalidOperationException("begin") : Range(), Stationary,
            () => { stopped = true; clock = Range().Item1; }, () => {
                verified = true;
                if (fault == "geometry") throw new InvalidOperationException("Geometry not restored");
                return fault == "unknown_range";
            }, () => { reads++; return clock; }));
        Assert.Equal(2, reads);
        Assert.Contains("not restored", error.Message); Assert.True(stopped); Assert.True(verified);
    }

    [Theory]
    [InlineData("sample")] [InlineData("mismatch")] [InlineData("stop")] [InlineData("cancellation")]
    public void ColdStationaryClockFailuresAndCancellationAlwaysStopAndVerifyGeometryAndClock(string fault)
    {
        using var cancellation = new CancellationTokenSource();
        using var deadline = HostRequestDeadline.Begin(1000, () => 0, cancellation.Token);
        var clock = new DateTime(1970, 1, 1); var stopped = false; var verified = false; var reads = 0;
        var error = Assert.ThrowsAny<Exception>(() => TimelinerSimulation.Run(Request(), Start, Start.AddSeconds(4), Range, date =>
        {
            if (fault == "sample") throw new InvalidOperationException("sample");
            if (fault == "cancellation") cancellation.Cancel();
            var sample = Stationary(date);
            if (fault == "mismatch") sample.ObservedDate = date.AddDays(1);
            return sample;
        }, () => { stopped = true; clock = Range().Item1; if (fault == "stop") throw new InvalidOperationException("stop"); },
            () => { verified = true; return true; }, () => { reads++; return clock; }));
        Assert.Equal(fault == "cancellation" ? typeof(OperationCanceledException) : typeof(InvalidOperationException), error.GetType());
        Assert.DoesNotContain("not restored", error.Message);
        Assert.True(stopped); Assert.True(verified); Assert.Equal(2, reads);
    }

    [Fact]
    public void DatesFollowScheduleShiftAndIncludeBeforeInteriorAfterEvidence()
    {
        TimelinerSimulationResponse Run(DateTime start) => TimelinerSimulation.Run(Request(), start, start.AddSeconds(4),
            Range, date => Sample(date, start), () => { }, () => true);
        var original = Run(Start); var shifted = Run(Start.AddDays(3));
        Assert.Equal("success", original.Status); Assert.Equal("success", shifted.Status); Assert.True(shifted.Restored);
        Assert.Equal(5, shifted.Samples.Count);
        for (var i = 0; i < original.Samples.Count; i++)
        {
            Assert.Equal(original.Samples[i].RequestedDate.AddDays(3), shifted.Samples[i].RequestedDate);
            Assert.Equal(shifted.Samples[i].RequestedDate, shifted.Samples[i].ObservedDate);
        }
        Assert.Equal(Start.AddDays(3).AddSeconds(-1), shifted.Samples[0].RequestedDate);
        Assert.Equal(Start.AddDays(3).AddSeconds(5), shifted.Samples[4].RequestedDate);
        Assert.False(shifted.Samples[0].TaskActive); Assert.True(shifted.Samples[2].TaskActive);
        Assert.Equal(10, shifted.Samples[2].Displacement.XMm); Assert.False(shifted.Samples[4].TaskActive);
        Assert.False(HostCommandEffects.RequiresApproval(HostCommandNames.TimelinerSimulateAnimation));
        Assert.False(HostRequestPolicy.IsRequestGateBypassCommand(HostCommandNames.TimelinerSimulateAnimation));
    }

    [Fact]
    public void DefaultIntervalsPreserveExactMidpointAndConstantOffsetsDoNotProveMotion()
    {
        var exact = TimelinerSimulation.Run(Request(24), Start, Start.AddSeconds(4), Range,
            date => Sample(date, Start), () => { }, () => true);
        Assert.Equal("success", exact.Status);
        Assert.Equal(Start.AddSeconds(2), exact.Samples[13].ObservedDate);
        var flat = TimelinerSimulation.Run(Request(), Start, Start.AddSeconds(4), Range,
            date => { var s = Sample(date, Start); s.Displacement.XMm = 10; return s; }, () => { }, () => true);
        Assert.Equal("unobserved_motion", flat.Status);
    }

    [Theory]
    [InlineData(false, 10)] [InlineData(true, 0)]
    public void SuccessRequiresMotionAndActiveTaskAtTheSameInteriorDate(bool active, double motion)
    {
        var result = TimelinerSimulation.Run(Request(), Start, Start.AddSeconds(4), Range,
            date => Sample(date, Start, active, motion), () => { }, () => true);
        Assert.Equal("unobserved_motion", result.Status); Assert.True(result.Restored);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)]
    public void FailureAtBeginSampleObservedDateRangeOrStopStillCleansUpAndVerifies(int failure)
    {
        var stopped = false; var verified = false;
        var error = Assert.ThrowsAny<Exception>(() => TimelinerSimulation.Run(Request(), Start, Start.AddSeconds(4),
            () => failure == 0 ? throw new InvalidOperationException("begin") : failure == 3 ? Tuple.Create(Start, Start) : Range(),
            date => failure == 1 ? throw new InvalidOperationException("sample") : Sample(failure == 2 ? date.AddTicks(1) : date, Start),
            () => { stopped = true; if (failure == 4) throw new InvalidOperationException("stop"); },
            () => { verified = true; return true; }));
        Assert.Equal(failure == 3 ? typeof(ArgumentException) : typeof(InvalidOperationException), error.GetType());
        Assert.True(stopped); Assert.True(verified);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void CancellationBeforeOrDuringSimulationCleansUpOnlyOwnedWork(bool before)
    {
        using var cancellation = new CancellationTokenSource();
        using var deadline = HostRequestDeadline.Begin(1000, () => 0, cancellation.Token);
        var began = false; var stopped = false; var verified = false;
        if (before) cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => TimelinerSimulation.Run(Request(), Start, Start.AddSeconds(4),
            () => { began = true; return Range(); },
            date => { cancellation.Cancel(); return Sample(date, Start); },
            () => stopped = true, () => { verified = true; return true; }));
        Assert.Equal(!before, began); Assert.Equal(!before, stopped); Assert.Equal(!before, verified);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void InvalidDatesDoNotStartSimulation(int invalid)
    {
        DateTime? start = invalid == 0 ? null : invalid == 1 ? DateTime.MinValue : Start;
        var end = invalid == 2 ? DateTime.MaxValue : invalid == 3 ? Start : Start.AddSeconds(4);
        var began = false;
        Assert.Throws<ArgumentException>(() => TimelinerSimulation.Run(Request(), start, end,
            () => { began = true; return Range(); }, date => Sample(date, Start), () => { }, () => true));
        Assert.False(began);
    }

    [Theory]
    [InlineData(1, "0")] [InlineData(51, "0")] [InlineData(2, "00")] [InlineData(2, "0//1")] [InlineData(2, "2147483648")]
    public void RejectsUnboundedIntervalsAndNoncanonicalTaskPaths(int steps, string path) =>
        Assert.Throws<ArgumentException>(() => TimelinerSimulation.Validate(Request(steps, path)));

    [Fact]
    public void FailedRestorationCannotReturnSuccess()
    {
        Assert.Throws<InvalidOperationException>(() => TimelinerSimulation.Run(Request(), Start, Start.AddSeconds(4), Range,
            date => Sample(date, Start), () => { }, () => false));
    }

    [Theory]
    [InlineData(2)] [InlineData(50)]
    public void BoundedSamplingIncludesEndpointsButEndpointMotionCannotProveSuccess(int steps)
    {
        var result = TimelinerSimulation.Run(Request(steps), Start, Start.AddSeconds(4), Range,
            date => { var sample = Sample(date, Start, true, 0);
                if (date == Start || date == Start.AddSeconds(4)) sample.Displacement.XMm = 10;
                return sample; }, () => { }, () => true);
        Assert.Equal(steps + 3, result.Samples.Count); Assert.Equal("unobserved_motion", result.Status);
        Assert.Equal(Start, result.Samples[1].RequestedDate); Assert.Equal(Start.AddSeconds(4), result.Samples[steps + 1].RequestedDate);
    }
}

public sealed class RequiredItemsTests
{
    private readonly List<string> _writes = new();

    private RequiredItemsResponse Run(string operation, int selected, bool apply = false, bool stop = false)
    {
        return RequiredItemsCommand.Execute(new RequiredItemsRequest { Operation = operation, Apply = apply },
            selected, () => stop, value => _writes.Add(value ? "set" : "clear"), () => _writes.Add("reset_all"));
    }

    [Theory]
    [InlineData("set", 3, "selection")]
    [InlineData("clear", 1, "selection")]
    [InlineData("reset_all", 0, "document")]
    [InlineData("reset_all", 4, "document")]
    public void PreviewAndApplyHaveTheSameScope(string operation, int count, string scope)
    {
        Assert.False(new RequiredItemsRequest().Apply);
        var preview = Run(operation, count);
        Assert.False(preview.Apply);
        Assert.Equal(scope, preview.Scope);
        Assert.Equal(count, preview.SelectedItemCount);
        Assert.Empty(_writes);

        var result = Run(" " + operation.ToUpperInvariant(), count, true);
        Assert.True(result.Apply);
        Assert.Equal(scope, result.Scope);
        Assert.Equal(operation, result.Operation);
        Assert.Equal(count, result.SelectedItemCount);
        Assert.Equal(operation, Assert.Single(_writes));
    }

    [Theory]
    [InlineData("set")]
    [InlineData("clear")]
    [InlineData("reset_all")]
    public void CancellationStopsEveryWrite(string operation)
    {
        Assert.Throws<OperationCanceledException>(() => Run(operation, 2, true, true));
        Assert.Empty(_writes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("all")]
    [InlineData("reset")]
    [InlineData("toggle")]
    public void InvalidOperationCannotWrite(string operation)
    {
        Assert.Equal(ErrorCodes.SchemaViolation, Assert.Throws<RequiredItemsValidationException>(() => Run(operation, 1, true)).Code);
        Assert.Empty(_writes);
    }

    [Theory]
    [InlineData("set")]
    [InlineData("clear")]
    public void NoSelectionCannotBecomeAGlobalReset(string operation)
    {
        Assert.Equal(ErrorCodes.NoSelection, Assert.Throws<RequiredItemsValidationException>(() => Run(operation, 0)).Code);
        Assert.Equal(ErrorCodes.NoSelection, Assert.Throws<RequiredItemsValidationException>(() => Run(operation, 0, true)).Code);
        Assert.Empty(_writes);
    }

    [Fact]
    public void SchemaRequiresOperationAndDefaultsToPreview()
    {
        var method = McpReadOnlyMode.RegisteredToolMethods().Single(m => m.Name == "RequiredItems");
        var tool = McpServerTool.Create(method, _ => throw new InvalidOperationException("not invoked"));
        var schema = tool.ProtocolTool.InputSchema;
        Assert.Equal("operation", Assert.Single(schema.GetProperty("required").EnumerateArray()).GetString());
        Assert.False(schema.GetProperty("properties").GetProperty("apply").GetProperty("default").GetBoolean());
        Assert.True(HostCommandEffects.IsKnown(HostCommandNames.RequiredItems));
        Assert.True(HostCommandEffects.RequiresApproval(HostCommandNames.RequiredItems));
    }
}

public sealed class ModelFilesTests
{
    private readonly ModelFilesCommand _command = new();
    private readonly ModelFilesRequest _request = new()
    {
        Operation = "append",
        Paths = new() { Path.GetFullPath("one.nwc"), Path.GetFullPath("two.nwc") },
    };
    private int _models = 1;
    private int _clears;
    private readonly List<string> _calls = new();

    private ModelFilesResponse Run(string version = "1", bool stop = false, bool ok = true, bool fail = false)
    {
        bool Import(string mode, string[] paths)
        {
            _calls.Add(mode);
            _models += paths.Length;
            if (fail) throw new IOException();
            return ok;
        }
        return _command.Run(_request, "document", () => _models, p => p.EndsWith("two.nwc") ? version : "first/1",
            () => stop, paths => Import("append", paths), paths => Import("merge", paths), () => ++_clears);
    }

    [Fact]
    public void CacheFailureAfterNativeWorkPreservesUncertainOutcome()
    {
        Preview();
        var response = _command.Run(_request, "document", () => 1, p => p.EndsWith("two.nwc") ? "1" : "first/1",
            () => false, _ => true, _ => false, () => throw new IOException());
        Assert.Equal("uncertain", response.Status);
        Assert.NotNull(response.Warning);
    }

    private void Preview()
    {
        var result = Run();
        Assert.Equal("preview", result.Status);
        Assert.Empty(_calls);
        _request.PreviewId = result.PreviewId;
        _request.Apply = true;
    }

    [Theory]
    [InlineData("append")]
    [InlineData("merge")]
    public void AppliesOneBatchOnce(string operation)
    {
        _request.Operation = operation;
        Preview();
        var result = Run();
        Assert.Equal("completed", result.Status);
        Assert.Equal(1, result.ModelCountBefore);
        Assert.Equal(3, result.ModelCountAfter);
        Assert.Equal(_request.Paths, result.Paths);
        Assert.Throws<ArgumentException>(() => Run());
        Assert.Equal(operation, Assert.Single(_calls));
        Assert.Equal(1, _clears);
    }

    [Fact]
    public void RejectsMissingRelativeRepeatedAndUnknownInputs()
    {
        Assert.Throws<ArgumentException>(() => Run(version: null));
        Assert.Throws<ArgumentException>(() => Run(version: "first/1"));
        _request.Operation = "other";
        Assert.Throws<ArgumentException>(() => Run());
        _request.Operation = "merge";
        _request.Paths[1] = @"\\example.invalid\share\item.nwc";
        Assert.Throws<ArgumentException>(() => Run());
        _request.Paths[1] = "relative.nwc";
        Assert.Throws<ArgumentException>(() => Run());
        _request.Paths[1] = _request.Paths[0].ToUpperInvariant();
        Assert.Throws<ArgumentException>(() => Run());
        Assert.Empty(_calls);
    }

    [Fact]
    public void BlocksStaleBatchesAndCancellation()
    {
        Preview();
        Assert.Throws<ArgumentException>(() => Run(version: "2"));
        Assert.Throws<ArgumentException>(() => Run(version: null));
        Assert.Throws<OperationCanceledException>(() => Run(stop: true));
        _request.Operation = "merge";
        Assert.Throws<ArgumentException>(() => Run());
        _request.Operation = "append";
        _command.Invalidate();
        Assert.Throws<ArgumentException>(() => Run());
        Assert.Empty(_calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NoRetriesOrRollbackClaims(bool fail)
    {
        Preview();
        var result = Run(ok: false, fail: fail);
        Assert.Equal("uncertain", result.Status);
        Assert.NotNull(result.Warning);
        Assert.Equal(3, result.ModelCountAfter);
        Assert.Equal(1, _clears);
        Assert.Throws<ArgumentException>(() => Run());
        Assert.Single(_calls);
    }
}

public sealed class ResetItemOverridesTests
{
    private readonly List<string> _writes = new();
    private bool _committed;

    private ResetItemOverridesResponse Run(string operation, string scope, bool apply, int count = 2, int stopAfter = -1)
    {
        return ResetItemOverridesCommand.Run(new() { Operation = operation, Scope = scope, Apply = apply },
            count, () => _writes.Count == stopAfter,
            write => { write(); _committed = true; },
            () => _writes.Add("all transforms"), () => _writes.Add("selected transforms"),
            () => _writes.Add("all links"), i => _writes.Add("link" + i));
    }

    [Theory]
    [InlineData("transforms", "document", "all transforms")]
    [InlineData("transforms", "selection", "selected transforms")]
    [InlineData("hyperlinks", "document", "all links")]
    [InlineData("hyperlinks", "selection", "link0,link1")]
    public void PreviewAndApplyTargetOneLayer(string operation, string scope, string expected)
    {
        var preview = Run(operation, scope, false);
        Assert.False(preview.Applied);
        Assert.Equal(scope == "selection" ? (int?)2 : null, preview.SelectionCount);
        Assert.Empty(_writes);
        Assert.False(_committed);
        Assert.True(Run(operation, scope, true).Applied);
        Assert.Equal(expected, string.Join(",", _writes));
        Assert.True(_committed);
    }

    [Theory]
    [InlineData("transforms", "", 1)]
    [InlineData("transforms", "selection", 0)]
    [InlineData("hyperlinks", "selection", 5001)]
    [InlineData("materials", "document", 10)]
    public void InvalidScopeNeverExpandsToDocument(string operation, string scope, int count)
    {
        Assert.Throws<ResetItemValidationException>(() => Run(operation, scope, true, count));
        Assert.Empty(_writes);
        Assert.False(_committed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void CancellationPreventsCommit(int limit)
    {
        Assert.Throws<OperationCanceledException>(() => Run("hyperlinks", "selection", true, stopAfter: limit));
        Assert.Equal(limit, _writes.Count);
        Assert.False(_committed);
    }
}

public sealed class DocumentActionTests
{
    private readonly DocumentActionCommand _command = new();
    private readonly DocumentActionRequest _request = new() { Operation = "undo" };
    private readonly List<string> _calls = new();

    private DocumentActionResponse Run(string doc = "first", bool modified = false, string undo = "edit",
        string redo = "move", bool stop = false, bool success = true)
    {
        bool Record(string call) { _calls.Add(call); return success; }
        return _command.Run(_request, doc, modified, undo, redo, () => stop, () => Record("undo"),
            () => Record("redo"), () => Record("new"), path => Record("open:" + path), () => _calls.Add("invalidate"));
    }

    private void Preview()
    {
        _request.Apply = false;
        _request.PreviewId = "";
        var result = Run();
        Assert.Equal("preview", result.Status);
        Assert.Empty(_calls);
        _request.PreviewId = result.PreviewId;
        _request.Apply = true;
    }

    [Theory]
    [InlineData("undo")]
    [InlineData("redo")]
    [InlineData("new")]
    [InlineData("open")]
    public void SingleUsePreviewTargetsExactlyOneOperation(string operation)
    {
        _request.Operation = operation;
        if (operation == "open") _request.Path = typeof(DocumentActionTests).Assembly.Location;
        Preview();
        Assert.Equal("completed", Run().Status);
        Assert.Throws<ArgumentException>(() => Run());
        Assert.Equal(new[] { operation == "open" ? "open:" + _request.Path : operation, "invalidate" }, _calls);
    }

    [Theory]
    [InlineData("new")]
    [InlineData("open")]
    public void NeverDiscardUnsavedWork(string operation)
    {
        _request.Operation = operation;
        if (operation == "open") _request.Path = typeof(DocumentActionTests).Assembly.Location;
        Preview();
        Assert.Throws<ArgumentException>(() => Run(modified: true));
        Assert.Empty(_calls);
    }

    [Fact]
    public void RejectsStaleHistoryAndDocument()
    {
        Preview();
        Assert.Throws<ArgumentException>(() => Run(doc: "second"));
        Assert.Throws<ArgumentException>(() => Run());
        Preview();
        Assert.Throws<ArgumentException>(() => Run(undo: "move"));
        Assert.Throws<ArgumentException>(() => Run());
        Preview();
        Assert.Throws<ArgumentException>(() => Run(undo: ""));
        Preview();
        Assert.Throws<OperationCanceledException>(() => Run(stop: true));
        Preview();
        _request.Operation = "redo";
        Assert.Throws<ArgumentException>(() => Run());
        _request.Operation = "undo";
        Preview();
        _command.Invalidate();
        Assert.Throws<ArgumentException>(() => Run());
        Assert.Empty(_calls);
    }

    [Fact]
    public void RejectsInvalidArgumentsAndUnknownOperations()
    {
        _request.Path = "missing.nwd";
        Assert.Throws<ArgumentException>(() => Run());
        _request.Operation = "open";
        Assert.Throws<ArgumentException>(() => Run());
        _request.Operation = "discard";
        Assert.Throws<ArgumentException>(() => Run());
        Assert.Empty(_calls);
    }

    [Fact]
    public void FailedNativeActionCannotBeReplayed()
    {
        Preview();
        Assert.Equal("uncertain", Run(success: false).Status);
        Assert.Throws<ArgumentException>(() => Run());
        Assert.Equal(new[] { "undo", "invalidate" }, _calls);
    }
}

public sealed class SelectionResolutionTests
{
    [Theory]
    [InlineData("file", "Model")]
    [InlineData("layer", "Layer")]
    [InlineData("first_object", "FirstObject")]
    [InlineData("last_unique", "LastUnique")]
    [InlineData("last_object", "LastComposite")]
    [InlineData("geometry", "Geometry")]
    public void ConfirmsSettingByNativeReadback(string mode, string native)
    {
        string current = "Custom";
        var request = new SelectionResolutionRequest { Mode = mode };
        SelectionResolutionResponse Run() => SelectionResolutionCommand.Run(request, () => current, v => current = v, () => false);
        Assert.Equal("preview", Run().Status);
        Assert.Equal("Custom", current);
        request.Apply = true;
        var result = Run();
        Assert.Equal("confirmed", result.Status);
        Assert.Equal("other:Custom", result.Before);
        Assert.Equal(mode, result.Effective);
        Assert.Equal(native, current);
        request.Apply = false;
        request.Mode = "get";
        Assert.Equal(mode, Run().Effective);
    }

    [Fact]
    public void RequiresReadbackAndRejectsInvalidCommands()
    {
        var request = new SelectionResolutionRequest { Mode = "layer", Apply = true };
        int calls = 0;
        SelectionResolutionResponse Run(bool stop = false) => SelectionResolutionCommand.Run(request, () => "Geometry", _ => ++calls, () => stop);
        Assert.Throws<OperationCanceledException>(() => Run(true));
        Assert.Equal("mismatch", Run().Status);
        Assert.Equal("uncertain", SelectionResolutionCommand.Run(request, () => "Geometry", _ => throw new IOException(), () => false).Status);
        request.Mode = "get";
        Assert.Throws<ArgumentException>(() => Run());
        request.Mode = "Custom";
        Assert.Throws<ArgumentException>(() => Run());
        Assert.Equal(1, calls);
    }
}

public sealed class TransformItemsTests
{
    [Theory]
    [InlineData("translate", 2, 3, 4, 2, 3, 4)]
    [InlineData("scale", 1, 1, 1, 0, 0, 0)]
    [InlineData("scale", 2, 3, 4, -10, -40, -90)]
    public void MillimetreOffsetsPreservePivot(string op, double a, double b, double c, double x, double y, double z)
    {
        var plan = TransformItemsCommand.Plan(new()
        {
            Operation = op, Values = new[] { a,b,c }, PivotMm = op == "scale" ? new double[] { 10,20,30 } : null
        });
        Assert.Equal(new[] { x,y,z }, plan.TranslationMm);
    }

    [Theory]
    [InlineData("x", 0, 50, 10)]
    [InlineData("y", -20, 0, 40)]
    [InlineData("z", 30, 10, 0)]
    public void RightHandRotationAroundWorldPivot(string axis, double x, double y, double z)
    {
        var plan = TransformItemsCommand.Plan(new() { Operation = "rotate", Axis = axis, Values = [90], PivotMm = [10,20,30] });
        Assert.Equal(x, plan.TranslationMm[0], 9);
        Assert.Equal(y, plan.TranslationMm[1], 9);
        Assert.Equal(z, plan.TranslationMm[2], 9);
    }

    [Fact]
    public void RejectsInvalidAxesAndNonfiniteInputs()
    {
        Assert.Throws<ArgumentException>(() => TransformItemsCommand.Plan(new() { Operation = "rotate", Axis = "all", Values = [1], PivotMm = [1,2,3] }));
        Assert.Throws<ArgumentException>(() => TransformItemsCommand.Plan(new() { Operation = "translate", Values = [1,2,double.NaN] }));
        Assert.Throws<ArgumentException>(() => TransformItemsCommand.Plan(new() { Operation = "scale", Values = [1,0,1], PivotMm = [0,0,0] }));
        Assert.Throws<ArgumentException>(() => TransformItemsCommand.Plan(new() { Operation = "scale", Values = [1,2,3] }));
    }

    [Fact]
    public void ParentAndChildMoveOnceAndLateCancellationDoesNotCommit()
    {
        var plan = TransformItemsCommand.Plan(new() { Operation = "translate", Values = [1000,0,0] });
        var roots = TransformItemsCommand.Roots(new[] { "root", "child", "child" }, s => s == "root" ? null! : "root", () => false, plan);
        Assert.Equal("root", Assert.Single(roots));
        bool attempted = false, committed = false;
        void Tx(Action write) { write(); committed = true; }
        void Run(bool apply) => TransformItemsCommand.Execute(plan, apply, () => attempted, Tx, () => attempted = true);
        Run(false);
        Assert.False(attempted);
        Assert.Throws<OperationCanceledException>(() => Run(true));
        Assert.False(committed);
        Assert.False(plan.Applied);
        Assert.Throws<IOException>(() => TransformItemsCommand.Execute(plan, true, () => false, _ => throw new IOException(), () => { }));
        Assert.False(plan.Applied);
    }
}

public sealed class ItemHyperlinkTests
{
    private readonly List<ItemLink> _before = new()
    {
        new() { Name = "a", Url = "https://example.invalid/a" },
        new() { Name = "b", Url = "https://example.invalid/b" }
    };
    private readonly ItemHyperlinksRequest _request = new()
    {
        Operation = "add", MatchHandle = "one", Name = "c", Url = "https://example.invalid/c"
    };

    [Fact]
    public void AddAndEditPreserveUnrelatedLinksAndVerifyReadback()
    {
        var add = ItemHyperlinksCommand.Plan(_request, _before);
        Assert.False(add.Applied);
        Assert.Equal(3, add.Proposed.Count);
        Assert.Equal(2, _before.Count);
        _request.Operation = "edit";
        _request.Index = 0;
        _request.ExpectedName = "a";
        _request.ExpectedUrl = _before[0].Url;
        var edit = ItemHyperlinksCommand.Plan(_request, _before);
        Assert.Equal("c", edit.Proposed[0].Name);
        Assert.Equal("a", _before[0].Name);
        Assert.Equal("b", edit.Proposed[1].Name);
        ItemHyperlinksCommand.Verify(edit.Proposed, edit.Proposed);
        Assert.Throws<InvalidOperationException>(() => ItemHyperlinksCommand.Verify(edit.Proposed, _before));
        _request.Index = 1;
        Assert.Throws<ArgumentException>(() => ItemHyperlinksCommand.Plan(_request, _before));
    }

    [Theory]
    [InlineData("javascript:void(0)")]
    [InlineData("https://EXAMPLE.invalid:443/a")]
    [InlineData("https://example.invalid/a")]
    [InlineData("relative")]
    public void InvalidOrDuplicateUrlsFail(string url)
    {
        _request.Url = url;
        Assert.Throws<ArgumentException>(() => ItemHyperlinksCommand.Plan(_request, _before));
    }

    [Theory]
    [InlineData("https://person@example.invalid/")]
    [InlineData("https://person:secret@example.invalid:bad/a")]
    [InlineData("https://example.invalid/a?access%5ftoken=person")]
    [InlineData("https://example.invalid/a#api_key=person")]
    public void WithholdsSensitiveLinks(string address)
    {
        _request.Url = address;
        Assert.Throws<ArgumentException>(() => ItemHyperlinksCommand.Plan(_request, _before));
        _before[0].Url = address;
        _request.Operation = "list";
        _request.Name = _request.Url = "";
        var error = Assert.Throws<ArgumentException>(() => ItemHyperlinksCommand.Plan(_request, _before));
        Assert.DoesNotContain("person", error.Message);
    }

    [Fact]
    public void RejectsCancellation()
    {
        ItemHyperlinksCommand.CheckDeadline(false);
        Assert.Throws<OperationCanceledException>(() => ItemHyperlinksCommand.CheckDeadline(true));
    }

    [Fact]
    public void RejectsMissingOrAmbiguousTargets()
    {
        Assert.False(ItemHyperlinksCommand.IsSingleTarget(Array.Empty<object>()));
        Assert.False(ItemHyperlinksCommand.IsSingleTarget(new object[] { new(), new() }));
        Assert.True(ItemHyperlinksCommand.IsSingleTarget(new object[] { new() }));
        _request.Name = "A";
        Assert.Throws<ArgumentException>(() => ItemHyperlinksCommand.Plan(_request, _before));
        _request.MatchHandle = "";
        _request.Name = "other";
        Assert.Throws<ArgumentException>(() => ItemHyperlinksCommand.Plan(_request, _before));
    }
}

public sealed class CompareItemsTests
{
    private readonly CompareItemsRequest _request = new() { LeftHandle = "a", RightHandle = "b", MatchBy = "name", Select = "none" };

    [Fact]
    public void RejectsAmbiguousOrStaleScopesAndOptions()
    {
        Assert.False(HostCommandEffects.RequiresApproval(HostCommandNames.CompareItems));
        Assert.Equal(new[] { "geometry", "properties" }, CompareItemsCommand.Validate(_request));
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Resolve<string>(null!));
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Resolve(new[] { "a", "b" }));
        _request.Compare = ["geometry", "geometry"];
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(_request));
        _request.Compare = ["transform"];
        _request.Apply = true;
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(_request));
        _request.Select = "different";
        Assert.Single(CompareItemsCommand.Validate(_request));
        _request.RightHandle = "a";
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Validate(_request));
    }

    [Fact]
    public void NoImplicitSelectionForEqualResultsPreviewOverflowOrCancellation()
    {
        int calls = 0;
        int Select() { calls++; return 4; }
        Assert.Null(CompareItemsCommand.Select(false, 4, () => false, Select));
        Assert.Null(CompareItemsCommand.Select(false, 2L * int.MaxValue, () => false, Select));
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Select(true, 2L * int.MaxValue, () => false, Select));
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Select(true, 0, () => false, Select));
        Assert.Throws<ArgumentException>(() => CompareItemsCommand.Select(true, 5001, () => false, Select));
        Assert.Throws<OperationCanceledException>(() => CompareItemsCommand.Select(true, 4, () => true, Select));
        Assert.Equal(4, CompareItemsCommand.Select(true, 4, () => false, Select));
        Assert.Equal(1, calls);
    }
}

public sealed class HostRequestPolicyTests
{
    public static TheoryData<string, HostRequestGateBypassKind, bool> KnownCommands => new()
    {
        { HostCommandNames.ClashReportStatus, HostRequestGateBypassKind.ClashReportStatus, true },
        { HostCommandNames.LastOperationStatus, HostRequestGateBypassKind.LastOperationStatus, true },
        { HostCommandNames.CancelClashReport, HostRequestGateBypassKind.CancelClashReport, false },
        { HostCommandNames.CancelSubtreeNamesDump, HostRequestGateBypassKind.CancelSubtreeNamesDump, false },
        { HostCommandNames.ClashRunStatus, HostRequestGateBypassKind.ClashRunStatus, true },
        { HostCommandNames.CancelClashRun, HostRequestGateBypassKind.CancelClashRun, false },
        { HostCommandNames.SaveDocumentStatus, HostRequestGateBypassKind.SaveDocumentStatus, true },
        { HostCommandNames.FbxLevelExportStatus, HostRequestGateBypassKind.FbxLevelExportStatus, true },
        { HostCommandNames.CancelFbxLevelExport, HostRequestGateBypassKind.CancelFbxLevelExport, false },
        { HostCommandNames.FindItemsStatus, HostRequestGateBypassKind.FindItemsJobStatus, true },
        { HostCommandNames.CancelFindItems, HostRequestGateBypassKind.CancelFindItemsJob, false },
    };

    [Theory]
    [MemberData(nameof(KnownCommands))]
    public void KnownBypassCommands_HaveSingleClassification(string command, HostRequestGateBypassKind expectedKind, bool statusPoll)
    {
        Assert.Equal(expectedKind, HostRequestPolicy.GetRequestGateBypassKind(command));
        Assert.True(HostRequestPolicy.IsRequestGateBypassCommand(command));
        Assert.Equal(statusPoll, HostRequestPolicy.IsOperationStatusPollCommand(command));
    }

    [Theory]
    [MemberData(nameof(KnownCommands))]
    public void Classification_IsOrdinalIgnoreCase(string command, HostRequestGateBypassKind expectedKind, bool statusPoll)
    {
        var upper = command.ToUpperInvariant();

        Assert.Equal(expectedKind, HostRequestPolicy.GetRequestGateBypassKind(upper));
        Assert.True(HostRequestPolicy.IsRequestGateBypassCommand(upper));
        Assert.Equal(statusPoll, HostRequestPolicy.IsOperationStatusPollCommand(upper));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData(HostCommandNames.HostStatus)]
    [InlineData(HostCommandNames.QuantificationListItems)]
    [InlineData(HostCommandNames.AnimatorListScenes)]
    public void NonBypassCommands_AreNotClassified(string command)
    {
        Assert.Equal(HostRequestGateBypassKind.None, HostRequestPolicy.GetRequestGateBypassKind(command));
        Assert.False(HostRequestPolicy.IsRequestGateBypassCommand(command));
        Assert.False(HostRequestPolicy.IsOperationStatusPollCommand(command));
    }

    [Fact]
    public void CompleteHostCommandSurface_HasExactBypassAndStatusPollSets()
    {
        var commands = typeof(HostCommandNames)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToArray();

        Assert.Equal(149, commands.Length);
        Assert.Equal(
            new[]
            {
                HostCommandNames.CancelClashReport,
                HostCommandNames.CancelClashRun,
                HostCommandNames.CancelCurrentOperation,
                HostCommandNames.CancelFbxLevelExport,
                HostCommandNames.CancelFindItems,
                HostCommandNames.CancelSubtreeNamesDump,
                HostCommandNames.ClashReportStatus,
                HostCommandNames.ClashRunStatus,
                HostCommandNames.FbxLevelExportStatus,
                HostCommandNames.FindItemsStatus,
                HostCommandNames.LastOperationStatus,
                HostCommandNames.SaveDocumentStatus,
            },
            commands.Where(HostRequestPolicy.IsRequestGateBypassCommand).OrderBy(command => command));
        Assert.Equal(
            new[]
            {
                HostCommandNames.ClashReportStatus,
                HostCommandNames.ClashRunStatus,
                HostCommandNames.FbxLevelExportStatus,
                HostCommandNames.FindItemsStatus,
                HostCommandNames.LastOperationStatus,
                HostCommandNames.SaveDocumentStatus,
            },
            commands.Where(HostRequestPolicy.IsOperationStatusPollCommand).OrderBy(command => command));
    }

    [Theory]
    [InlineData("completed", true, true)]
    [InlineData("COMPLETED", true, true)]
    [InlineData("completed", false, false)]
    [InlineData("failed", true, false)]
    [InlineData("running", null, false)]
    public void OperationHistory_SuccessfulCompletionIsAuthoritative(
        string state,
        bool? ok,
        bool expected)
    {
        Assert.Equal(expected, OperationHistoryPolicy.IsAuthoritativeSuccessfulCompletion(state, ok));
    }

    /// <summary>
    /// `last_operation_status` answers "what did I just lose?", so it must never be
    /// the answer. It is a status poll and is therefore never recorded in the first
    /// place, which is what makes repeated asks idempotent: the second ask still
    /// names the lost call.
    ///
    /// Observed live: a find_items call timed out at the MCP client while the host log
    /// recorded that same call completing ok in 118 ms. The reply was produced and lost
    /// in transport, and the caller had no request_id to ask about, because a request_id
    /// arrives with the reply that never came.
    /// </summary>
    [Fact]
    public void AskingAboutTheAnswerIsNotItselfAnOperation()
    {
        Assert.False(OperationHistoryPolicy.CountsAsLastOperation(HostCommandNames.LastOperationStatus));
    }

    [Theory]
    [InlineData("find_items")]
    [InlineData("select_items")]
    // A cancel is not a poll: it changes something, it is recorded, and it can be
    // the lost call.
    [InlineData("cancel_subtree_names_dump")]
    [InlineData("cancel_clash_report")]
    public void ARecordedCommandCanBeTheOneThatWasLost(string command)
    {
        Assert.True(OperationHistoryPolicy.CountsAsLastOperation(command));
    }

    [Theory]
    [InlineData("clash_report_status")]
    [InlineData("clash_run_status")]
    [InlineData("save_document_status")]
    public void TheOtherStatusPollsAreExcludedToo_BecauseTheyAreNeverRecorded(string command)
    {
        // An earlier version of CountsAsLastOperation excluded only
        // last_operation_status and asserted here that clash_report_status "can be
        // the one that was lost". It cannot: RecordOperationStarted,
        // RecordOperationCompleted and RecordOperationFailed all return early for
        // every status poll, so the history never holds one. An external review
        // caught the contradiction.
        Assert.False(OperationHistoryPolicy.CountsAsLastOperation(command));
    }

    [Fact]
    public void TheExclusionIsTheStatusPollRuleInverted_NotASecondList()
    {
        // Two lists would drift. If a fourth status poll is added to
        // IsOperationStatusPollCommand, this predicate has to follow it without
        // being edited.
        var commands = new[]
        {
            HostCommandNames.LastOperationStatus,
            HostCommandNames.ClashReportStatus,
            HostCommandNames.ClashRunStatus,
            HostCommandNames.CancelClashReport,
            "find_items",
            "select_items",
        };

        foreach (var command in commands)
        {
            Assert.Equal(
                !HostRequestPolicy.IsOperationStatusPollCommand(command),
                OperationHistoryPolicy.CountsAsLastOperation(command));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AnUnnamedCommandIsNotAnAnswer(string command)
    {
        Assert.False(OperationHistoryPolicy.CountsAsLastOperation(command));
    }

    [Fact]
    public void TheExclusionIgnoresCase()
    {
        Assert.False(OperationHistoryPolicy.CountsAsLastOperation("Last_Operation_Status"));
    }

    [Fact]
    public void ThePaddedNameIsNotSpecialCasedHere()
    {
        // A first draft of this file asserted that "  Last_Operation_Status  " is
        // excluded, which would have required trimming in this one predicate while
        // GetRequestGateBypassKind -- the rule that actually dispatches a command --
        // does not trim. A padded name is not a bypass command anywhere else, so
        // tolerating it only here would be an inconsistency dressed as robustness.
        // Command names arrive from the protocol, not from a text box.
        Assert.False(HostRequestPolicy.IsOperationStatusPollCommand("  last_operation_status  "));
        Assert.True(OperationHistoryPolicy.CountsAsLastOperation("  last_operation_status  "));
    }
}

public sealed class CustomPropertiesSetTests
{
    [Theory]
    [InlineData("{}")]
    [InlineData("{rows:[]}")]
    [InlineData("{rows:[{key:'a',tab:'T',property:'P',value:'v',keyCategory:'C',keyProperty:'P'}],apply:true}")]
    [InlineData("{rows:{}}")]
    [InlineData("{rows:[null]}")]
    [InlineData("{rows:[{key:'a',tab:'T',property:'P'}]}")]
    [InlineData("{rows:[{key:'a',tab:'T',property:'P',value:1}]}")]
    [InlineData("{rows:[{key:'a',tab:'T',property:'P',value:null}]}")]
    [InlineData("{rows:[{key:' ',tab:'T',property:'P',value:'v'}]}")]
    [InlineData("{rows:[{key:'a',tab:'T',property:'P',value:'v'}],keyCategory:'C'}")]
    [InlineData("{rows:[{key:'a',tab:'T',property:'P',value:'v'}],apply:'true'}")]
    [InlineData("{rows:[{key:'a',tab:'T',property:'P',value:'v'}],apply:null}")]
    [InlineData("{rows:[{key:'a',tab:' ',property:'P',value:'v'}]}")]
    [InlineData("{rows:[{key:'a',tab:'T',property:'',value:'v'}]}")]
    [InlineData("{rows:[{key:'a',tab:'T',property:'P',value:'\\u0000'}]}")]
    [InlineData("{rows:[{key:'a',tab:'T',property:'P',value:'v'}],key_category:'C'}")]
    [InlineData("{rows:[{key:'a',tab:'T',property:'P',value:'v'}],keyCategory:'',keyProperty:'P'}")]
    [InlineData("{rows:[{key:'a',tab:'T',property:'P',value:'v'}],keyCategory:'C',key_category:'C',keyProperty:'P'}")]
    public void InvalidInputIsRejected(string json)
    {
        Assert.Throws<Newtonsoft.Json.JsonSerializationException>(() => Parse(json));
    }

    [Fact]
    public void BoundsAndDefaultsAreEnforced()
    {
        var row = new CustomPropertiesSetRow { Key = "a", Tab = "T", Property = "P", Value = "" };
        Assert.False(Parse("{rows:[{key:'a',tab:'T',property:'P',value:''}]}").Apply);
        Assert.Throws<Newtonsoft.Json.JsonSerializationException>(() => Run(new() { Rows = Enumerable.Repeat(row, 10001).ToList() }, new Store()));
        var result = Run(new() { Rows = Enumerable.Repeat(row, 10000).ToList() }, new Store());
        Assert.True(result.CanApply);
        Assert.Equal(1, result.UniqueTargets);
    }

    [Fact]
    public void ExactKeysSinglePassAndLateAmbiguityBlockAllWrites()
    {
        var store = new Store();
        var visits = 0;
        IEnumerable<string> Items() { foreach (var item in new[] { "a", "b", "A", "b" }) { visits++; yield return item; } }
        var result = NavisHelper.Agent.Services.CustomPropertiesSetBatch.Execute(
            Parse("{rows:[{key:'a',tab:'T',property:'P',value:'x'},{key:'b',tab:'T',property:'P',value:'x'}],apply:true}"),
            Items(), (item, request) => item, store);
        Assert.Equal(4, visits);
        Assert.False(result.CanApply);
        Assert.Equal(1, result.UniqueTargets);
        Assert.Equal(new[] { 2 }, Assert.Single(result.Diagnostics).RecordNumbers);
        Assert.Equal(0, store.Writes);
    }

    [Fact]
    public void PreviewTwoTabsApplyAndRepeatReportRealCounts()
    {
        var store = new Store();
        var request = Parse("{rows:[{key:'a',tab:'T',property:'P',value:' 001 '},{key:'a',tab:'U',property:'P',value:''}]}");
        var preview = Run(request, store);
        Assert.Equal((true, false, 1, 2, 0), (preview.CanApply, preview.Applied, preview.UniqueTargets, preview.CreatedTabs, store.Writes));
        request.Apply = true;
        var applied = Run(request, store);
        Assert.Equal((true, 2, 2, 2), (applied.Applied, applied.AttemptedTabs, applied.WrittenTabs, applied.VerifiedTabs));
        var repeat = Run(request, store);
        Assert.Equal((2, 0, 2), (repeat.UnchangedTabs, repeat.AttemptedTabs, store.Writes));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationOrDeadlineBeforeMutationCannotWrite(bool cancel)
    {
        using var cancellation = new System.Threading.CancellationTokenSource();
        long elapsed = 0;
        using var deadline = HostRequestDeadline.Begin(100, () => elapsed, cancellation.Token);
        var store = new Store { OnRead = () => { if (cancel) cancellation.Cancel(); else elapsed = 100; } };
        var result = Run(Parse("{rows:[{key:'a',tab:'T',property:'P',value:'v'}],apply:true}"), store);
        Assert.False(result.CanApply);
        Assert.False(result.Applied);
        Assert.Equal(0, store.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationOrDeadlineAfterPreparationStillCannotCommit(bool cancel)
    {
        using var cancellation = new System.Threading.CancellationTokenSource();
        long elapsed = 0;
        using var deadline = HostRequestDeadline.Begin(100, () => elapsed, cancellation.Token);
        var store = new Store { OnPrepare = () => { if (cancel) cancellation.Cancel(); else elapsed = 100; } };
        var result = Run(Parse("{rows:[{key:'a',tab:'T',property:'P',value:'v'}],apply:true}"), store);
        Assert.False(result.CanApply);
        Assert.False(result.Applied);
        Assert.Equal((1, 0, 0, 0), (result.AttemptedTabs, result.WrittenTabs, result.VerifiedTabs, store.Writes));
    }

    [Fact]
    public void DiagnosticsAndRecordNumbersAreBoundedWithoutUnblockingBatch()
    {
        var request = new CustomPropertiesSetRequest { Apply = true, Rows = Enumerable.Range(0, 10000)
            .Select(i => new CustomPropertiesSetRow { Key = "missing" + i / 50, Tab = "T", Property = "P", Value = "v" }).ToList() };
        var store = new Store();
        var result = Run(request, store);
        Assert.Equal(200, result.DiagnosticCount);
        Assert.Equal(100, result.Diagnostics.Count);
        Assert.All(result.Diagnostics, d => { Assert.Equal(50, d.RecordCount); Assert.Equal(20, d.RecordNumbers.Count); });
        Assert.InRange(Newtonsoft.Json.JsonConvert.SerializeObject(result).Length, 1, 32768);
        Assert.False(result.CanApply);
        Assert.Equal(0, store.Writes);
        Assert.False(HostRequestPolicy.IsRequestGateBypassCommand(HostCommandNames.CustomPropertiesSet));
    }

    [Theory]
    [InlineData("keyCategory", "keyProperty")]
    [InlineData("key_category", "key_property")]
    public void PropertyKeySelectorsReachTheSinglePassReader(string category, string property)
    {
        var request = Parse("{rows:[{key:'id',tab:'T',property:'P',value:'v'}]," + category + ":'C'," + property + ":'Id'}");
        var result = NavisHelper.Agent.Services.CustomPropertiesSetBatch.Execute(request, new[] { "same name", "same name" },
            (item, r) => { Assert.Equal(("C", "Id"), (r.KeyCategory, r.KeyProperty)); return "id"; }, new Store());
        Assert.False(result.CanApply);
        Assert.Equal("AmbiguousMatch", Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData("T", "other")]
    [InlineData("t", "v")]
    public void PlannerAndWriterConflictsCannotWriteAndIdentifyBothRecords(string tab, string value)
    {
        var request = Parse("{rows:[{key:'a',tab:'T',property:'P',value:'v'},"
            + "{key:'a',tab:'" + tab + "',property:'P',value:'" + value + "'}],apply:true}");
        var store = new Store();
        var result = Run(request, store);
        Assert.False(result.CanApply);
        Assert.Equal(new[] { 1, 2 }, Assert.Single(result.Diagnostics).RecordNumbers);
        Assert.Equal((0, 0), (result.AttemptedTabs, store.Writes));
    }

    [Fact]
    public void PartialFailureReportsWritesWithoutClaimingSuccess()
    {
        var store = new Store { FailTab = "U" };
        var result = Run(Parse("{rows:[{key:'a',tab:'T',property:'P',value:'v'},{key:'a',tab:'U',property:'P',value:'v'}],apply:true}"), store);
        Assert.False(result.Applied);
        Assert.Equal((2, 1, 1, 2), (result.AttemptedTabs, result.WrittenTabs, result.VerifiedTabs, store.Writes));
        Assert.Equal(new[] { 2 }, Assert.Single(result.Diagnostics).RecordNumbers);
    }

    [Theory]
    [InlineData(" 001 ")]
    [InlineData("2026-12-17T12:00:00Z")]
    public void TextValuesArePreserved(string value)
    {
        Assert.Equal(value, Parse("{rows:[{key:'a',tab:'T',property:'P',value:'" + value + "'}]}").Rows[0].Value);
    }
    private static CustomPropertiesSetRequest Parse(string json) =>
        NavisHelper.Agent.Services.CustomPropertiesSetBatch.Parse(NavisHelper.Agent.Host.HostRequestJsonParser.ParseRequestObject(json));
    private static CustomPropertiesSetResponse Run(CustomPropertiesSetRequest request, Store store) =>
        NavisHelper.Agent.Services.CustomPropertiesSetBatch.Execute(request, new[] { "a" }, (item, r) => item, store);
    private sealed class Store : NavisHelper.Core.Import.ICustomPropertyStore<string>
    {
        private readonly Dictionary<string, IReadOnlyList<NavisHelper.Core.Import.CustomPropertyValue>> values = new();
        public int Writes;
        public Action? OnRead;
        public Action? OnPrepare;
        public string? FailTab;
        public IReadOnlyList<NavisHelper.Core.Import.CustomPropertyTab> ReadTabs(string item)
        {
            OnRead?.Invoke();
            return values.Keys.Select((name, i) => new NavisHelper.Core.Import.CustomPropertyTab(true, i + 1, name, name)).ToArray();
        }
        public IReadOnlyList<NavisHelper.Core.Import.CustomPropertyValue> ReadProperties(string item, NavisHelper.Core.Import.CustomPropertyTab tab)
            => values[tab.DisplayName];
        public Action PrepareWrite(string item, NavisHelper.Core.Import.CustomPropertyTab tab,
            IReadOnlyList<NavisHelper.Core.Import.CustomPropertyValue> before, IReadOnlyList<NavisHelper.Core.Import.CustomPropertyValue> after)
        {
            OnPrepare?.Invoke();
            return () => { Writes++; values[tab.DisplayName] = after; if (tab.DisplayName == FailTab) throw new InvalidOperationException(); };
        }
    }
}

public class AnimatorCreateAcceptance
{
    [Fact]
    public void PreviewIsDefaultAndHostRecognisesTheWrite()
    {
        Assert.False(new AnimatorCreateRequest().Apply);
        Assert.True(HostCommandEffects.IsKnown("animator_create_scene"));
        Assert.True(HostCommandEffects.RequiresApproval("animator_create_scene"));
    }

    private static AnimatorCreateRequest Plan() => new() { Name = "Translation", Keyframes =
        [new() { TimeSeconds = 0, XMm = 0, YMm = 0, ZMm = 0 }, new() { TimeSeconds = 2, XMm = 10, YMm = -20, ZMm = 30 }] };

    public static IEnumerable<object[]> InvalidPlans()
    {
        foreach (var edit in new Action<AnimatorCreateRequest>[] {
            r => r.Name = null!, r => r.Name = " ", r => r.Name = "a\nb", r => r.Name = new string('a', 129),
            r => r.Keyframes = null!, r => r.Keyframes.Clear(), r => r.Keyframes.RemoveAt(1), r => r.Keyframes.Add(null!),
            r => r.Keyframes = Enumerable.Repeat(r.Keyframes[1], 101).ToList(),
            r => r.Keyframes[1].TimeSeconds = null, r => r.Keyframes[1].XMm = null,
            r => r.Keyframes[1].YMm = null, r => r.Keyframes[1].ZMm = null,
            r => r.Keyframes[1].TimeSeconds = double.NaN, r => r.Keyframes[1].XMm = double.PositiveInfinity,
            r => r.Keyframes[1].YMm = double.NegativeInfinity, r => r.Keyframes[1].ZMm = double.NaN,
            r => r.Keyframes[1].TimeSeconds = 0, r => r.Keyframes[1].TimeSeconds = -1, r => r.Keyframes[1].TimeSeconds = 3601,
            r => r.Keyframes[0].TimeSeconds = 1, r => r.Keyframes[0].XMm = 1,
            r => r.Keyframes[1].XMm = 1000001, r => r.Keyframes[1].YMm = -1000001, r => r.Keyframes[1].ZMm = 1000001,
            r => r.Keyframes[1].XMm = r.Keyframes[1].YMm = r.Keyframes[1].ZMm = 0 })
        { var request = Plan(); edit(request); yield return new object[] { request }; }
    }
    [Theory, MemberData(nameof(InvalidPlans))]
    public void InvalidPlansCannotReachWrites(AnimatorCreateRequest request)
    {
        Assert.Throws<ArgumentException>(() => AnimatorCreateValidation.Validate(request));
        var slot = new AnimatorCreatePreview(); var good = Plan(); request.Apply = true; request.PreviewToken = slot.Issue(good, () => true);
        Assert.Throws<ArgumentException>(() => slot.Consume(request, () => throw new Exception("Unexpected write")));
    }
    [Theory]
    [InlineData(0, false, false)] [InlineData(101, false, false)] [InlineData(1, true, false)] [InlineData(1, false, true)]
    public void SelectionAndDuplicateGuards(int count, bool root, bool duplicate)
        => Assert.Throws<ArgumentException>(() => AnimatorCreateValidation.Validate(Plan(), count, root, duplicate));

    [Fact]
    public void InclusiveLimitsAndExactWireComponents()
    {
        var request = Plan(); request.Name = new string('a', 128);
        request.Keyframes = Enumerable.Range(0, 100).Select(i => new AnimatorKeyframe
            { TimeSeconds = i * 3600.0 / 99, XMm = i == 0 ? 0 : 1e6, YMm = i == 0 ? 0 : -1e6, ZMm = 0 }).ToList();
        AnimatorCreateValidation.Validate(request, 100);
        var options = NavisHelper.McpServer.Services.HostBridgeClient.RequestJsonOptions;
        var wire = System.Text.Json.JsonSerializer.Serialize(request, options);
        using var json = System.Text.Json.JsonDocument.Parse(wire);
        var first = json.RootElement.GetProperty("keyframes")[0];
        foreach (var key in new[] { "time_seconds", "x_mm", "y_mm", "z_mm" })
            Assert.True(first.TryGetProperty(key, out _), key);
        var client = System.Text.Json.JsonSerializer.SerializeToElement(request.Keyframes[0], System.Text.Json.JsonSerializerOptions.Web);
        foreach (var key in new[] { "timeSeconds", "xMm", "yMm", "zMm" })
            Assert.True(client.TryGetProperty(key, out _), key);
        var restored = Newtonsoft.Json.JsonConvert.DeserializeObject<AnimatorCreateRequest>(wire,
            NavisHelper.Agent.Host.HostRequestJsonParser.CreateJsonSettings())!;
        Assert.Equal(request.Keyframes[99].YMm, restored.Keyframes[99].YMm);
        Assert.Null(System.Text.Json.JsonSerializer.Deserialize<AnimatorKeyframe>("{}", options)!.XMm);
    }
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    [InlineData(6)] [InlineData(7)] [InlineData(8)] [InlineData(9)] [InlineData(10)] [InlineData(11)]
    public void ChangedExpiredReplacedOrStalePreviewsNeverWrite(int change)
    {
        var now = DateTime.UtcNow; bool unchanged = true; var slot = new AnimatorCreatePreview(() => now); var request = Plan();
        request.PreviewToken = slot.Issue(request, () => unchanged); request.Apply = true;
        switch (change) {
            case 0: unchanged = false; break; case 1: now = now.AddMinutes(2); break; case 2: request.Name += " changed"; break;
            case 3: request.Keyframes[1].TimeSeconds = 3; break; case 4: request.Keyframes[1].XMm = 11; break;
            case 5: request.Keyframes[1].YMm = 11; break; case 6: request.Keyframes[1].ZMm = 11; break;
            case 7: request.PreviewToken = "forged"; break; case 8: slot.Issue(Plan(), () => true); break;
            case 9: slot.Clear(); break; case 10: request.Apply = false; break; case 11: request.Keyframes.Reverse(); break;
        }
        Assert.Throws<ArgumentException>(() => slot.Consume(request, () => throw new Exception("Unexpected write")));
        Assert.Throws<ArgumentException>(() => slot.Consume(request, () => throw new Exception("Unexpected retry")));
    }
    [Fact]
    public void UnchangedPlanWritesOnceAndFailedWritesConsumeToken()
    {
        var slot = new AnimatorCreatePreview(); var request = Plan(); int writes = 0;
        request.PreviewToken = slot.Issue(request, () => true); Assert.Equal(0, writes); request.Apply = true;
        slot.Consume(request, () => writes++); Assert.Equal(1, writes);
        Assert.Throws<ArgumentException>(() => slot.Consume(request, () => writes++)); Assert.Equal(1, writes);
        request.PreviewToken = slot.Issue(request, () => true);
        Assert.Throws<InvalidOperationException>(() => slot.Consume(request, () => throw new InvalidOperationException()));
        Assert.Throws<ArgumentException>(() => slot.Consume(request, () => writes++)); Assert.Equal(1, writes);
    }
    [Fact]
    public void NativeWriteIsTransactionalAndVerificationPrecedesCommit()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper/Agent/Host/AnimatorCreateHandler.cs"));
        var operations = new[] { "BeginTransaction(", "InsertItemCopy(", "selection.GetSelectedItems(document)", "key.GetTime()", "key.GetTranslation()", "transaction.Commit()" };
        var positions = operations.Select(s => source.IndexOf(s, StringComparison.Ordinal)).ToArray();
        Assert.All(positions, p => Assert.True(p >= 0)); Assert.Equal(positions.OrderBy(p => p), positions);
        foreach (var forbidden in new[] { "OverridePermanentTransform", "OverrideTemporaryTransform", "CopyFrom(", "SaveFile(", "Play(" })
            Assert.DoesNotContain(forbidden, source);
        Assert.False(HostRequestPolicy.IsRequestGateBypassCommand(HostCommandNames.AnimatorCreateScene));
        var router = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper/Agent/Host/AgentHostService.CommandRouter.cs"));
        Assert.Contains("Register<AnimatorCreateRequest>(HostCommandNames.AnimatorCreateScene, true,", router);
    }
}

public sealed class AnimatorPlaybackAcceptance
{
    [Fact]
    public void SamplingFailureStillStopsThenVerifiesRestoration()
    {
        var events = new List<string>();
        var request = new AnimatorPlayRequest { SceneId = "REF:" + new string('A', 64), Steps = 2 };
        Assert.Throws<OperationCanceledException>(() => AnimatorPlayback.Run(request, 3,
            () => events.Add("start"), t => throw new OperationCanceledException(),
            () => events.Add("stop"), () => { events.Add("check"); return true; }));
        Assert.Equal(new[] { "start", "stop", "check" }, events);
    }
}

public sealed class AnimatorPlaybackCoverage
{
    private static AnimatorPlayRequest Request(int steps = 2) => new() { SceneId = "REF:" + new string('A', 64), Steps = steps };
    [Fact]
    public void OutAndBackReportsMeasuredXyzPeakAndZeroResidual()
    {
        var result = AnimatorPlayback.Run(Request(), 4, () => { },
            t => new AnimatorPlaySample { TimeSeconds = t, XMm = t == 2 ? 3 : 0, YMm = t == 2 ? -4 : 0, ZMm = t == 2 ? 12 : 0 },
            () => { }, () => true);
        Assert.Equal(new[] { 0d, 2d, 4d }, result.Samples.Select(s => s.TimeSeconds));
        Assert.Equal(3, result.Samples[1].XMm); Assert.Equal(-4, result.Samples[1].YMm); Assert.Equal(12, result.Samples[1].ZMm);
        Assert.Equal(13, result.PeakMm); Assert.Equal(0, result.EndMm); Assert.True(result.MovementObserved); Assert.True(result.Restored);
        Assert.Equal(Request().SceneId, result.SceneId); Assert.Equal(4, result.DurationSeconds); Assert.Equal(2, result.Steps);
        Assert.Equal(24, new AnimatorPlayRequest().Steps);
        Assert.True(HostCommandEffects.IsKnown(HostCommandNames.AnimatorPlayScene));
        Assert.False(HostCommandEffects.RequiresApproval(HostCommandNames.AnimatorPlayScene));
        Assert.False(HostRequestPolicy.IsRequestGateBypassCommand(HostCommandNames.AnimatorPlayScene));
    }
    [Theory]
    [InlineData(2)] [InlineData(24)] [InlineData(100)]
    public void EqualIntervalsIncludeBothEndpointsAndAreBounded(int steps)
    {
        var sample = new AnimatorPlaySample(); var request = Request(steps);
        var result = AnimatorPlayback.Run(request, 3600, () => request.Steps = int.MaxValue,
            t => { sample.TimeSeconds = t; return sample; }, () => { }, () => true);
        Assert.Equal(steps + 1, result.Samples.Count); Assert.Equal(steps, result.Steps);
        Assert.Equal(Enumerable.Range(0, steps + 1).Select(i => 3600d * i / steps), result.Samples.Select(s => s.TimeSeconds));
        Assert.False(result.MovementObserved); Assert.Equal(0, result.PeakMm);
    }
    [Theory]
    [InlineData(1)] [InlineData(101)] [InlineData(int.MaxValue)]
    public void InvalidStepBoundsCannotStart(int steps)
    {
        Assert.Throws<ArgumentException>(() => AnimatorPlayback.Run(Request(steps), 1,
            () => throw new Exception("Unexpected start"), t => throw new Exception(), () => throw new Exception(), () => throw new Exception()));
    }
    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("scene name")] [InlineData("0")]
    [InlineData("REF:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\n")]
    public void InvalidSceneIdentifiersCannotStart(string sceneId)
    {
        var request = Request(); request.SceneId = sceneId;
        Assert.Throws<ArgumentException>(() => AnimatorPlayback.Validate(request));
        Assert.Throws<ArgumentException>(() => AnimatorPlayback.Validate(null!));
    }
    [Theory]
    [InlineData(0)] [InlineData(-1)] [InlineData(3601)] [InlineData(double.NaN)] [InlineData(double.PositiveInfinity)]
    public void InvalidDurationCannotStart(double duration)
    {
        Assert.Throws<ArgumentException>(() => AnimatorPlayback.Run(Request(), duration,
            () => throw new Exception("Unexpected start"), t => throw new Exception(), () => throw new Exception(), () => throw new Exception()));
    }
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)]
    public void StartupSamplingStopAndRestorationFailuresNeverSucceed(int failure)
    {
        var events = new List<string>();
        Assert.Throws<InvalidOperationException>(() => AnimatorPlayback.Run(Request(), 1,
            () => { events.Add("start"); if (failure == 0) throw new InvalidOperationException(); },
            t => { if (failure == 1) throw new InvalidOperationException(); return new AnimatorPlaySample { TimeSeconds = t }; },
            () => { events.Add("stop"); if (failure == 2) throw new InvalidOperationException(); },
            () => { events.Add("check"); if (failure == 3) throw new InvalidOperationException(); return failure != 4; }));
        Assert.Equal(new[] { "start", "stop", "check" }, events);
    }
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void InvalidMeasurementsStillCleanUp(int invalid)
    {
        bool stopped = false, checkedRestoration = false;
        Assert.Throws<InvalidOperationException>(() => AnimatorPlayback.Run(Request(), 1, () => { }, t => invalid == 0 ? null! :
            new AnimatorPlaySample { TimeSeconds = invalid == 1 ? double.NaN : t, XMm = invalid == 2 ? double.PositiveInfinity : double.MaxValue },
            () => stopped = true, () => checkedRestoration = true));
        Assert.True(stopped); Assert.True(checkedRestoration);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void CancellationAndExpiredDeadlineCannotInterruptCleanup(bool cancel)
    {
        using var cancellation = new System.Threading.CancellationTokenSource();
        long elapsed = 0;
        using var deadline = HostRequestDeadline.Begin(100, () => elapsed, cancellation.Token);
        var events = new List<string>();
        Assert.Throws<OperationCanceledException>(() => AnimatorPlayback.Run(Request(), 1, () => { },
            t => { if (cancel) cancellation.Cancel(); else elapsed = 100; return new AnimatorPlaySample { TimeSeconds = t }; },
            () => events.Add("stop"), () => { events.Add("check"); return true; }));
        Assert.Equal(new[] { "stop", "check" }, events);
    }
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)]
    public void AllGeometryIsMeasuredInMillimetersAndRestorationIncludesLinearComponents(int change)
    {
        var initial = new[] { new double[] { 2, 3, 4, 1, 0, 0, 0, 1, 0, 0, 0, 1 },
            new double[] { -2, -3, -4, 1, 0, 0, 0, 1, 0, 0, 0, 1 } };
        var current = initial.Select(p => p.ToArray()).ToArray();
        foreach (var pose in current) { pose[0] += 0.003; pose[1] -= 0.004; pose[2] += 0.012; }
        var sample = AnimatorPlayback.Measure(initial, current, 1000);
        Assert.Equal(3, sample.XMm, 8); Assert.Equal(-4, sample.YMm, 8); Assert.Equal(12, sample.ZMm, 8);
        Assert.Throws<InvalidOperationException>(() => AnimatorPlayback.Measure(initial, current, 1000, true));
        current = initial.Select(p => p.ToArray()).ToArray();
        if (change == 0) { AnimatorPlayback.Measure(initial, current, 1000, true); return; }
        if (change == 1) current[1][0] += 0.01;
        if (change == 2) current[1][3] = 2;
        if (change == 3) current[1][0] = double.NaN;
        if (change == 4) current[1] = new double[11];
        Assert.Throws<InvalidOperationException>(() => AnimatorPlayback.Measure(initial, current, 1000));
        Assert.Throws<InvalidOperationException>(() => AnimatorPlayback.Measure(initial, current, 1000, true));
    }
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(1000)] [InlineData(1001)]
    public void GeometryMeasurementBoundsAreInclusive(int count)
    {
        var poses = Enumerable.Range(0, count).Select(_ => new double[12]).ToArray();
        if (count == 0 || count == 1001) Assert.Throws<InvalidOperationException>(() => AnimatorPlayback.Measure(poses, poses, 1));
        else Assert.Equal(0, AnimatorPlayback.Measure(poses, poses, 1, true).XMm);
        foreach (var scale in new[] { 0d, -1d, double.NaN, double.PositiveInfinity })
            Assert.Throws<InvalidOperationException>(() => AnimatorPlayback.Measure(poses, poses, scale));
    }
}

public sealed class TimelinerAnimationTests
{
    [Theory]
    [InlineData("task")]
    [InlineData("scene")]
    [InlineData("token")]
    [InlineData("expired")]
    [InlineData("native binding invalidated")]
    [InlineData("preview only")]
    public void ChangedPreviewCannotWriteAndIsConsumed(string change)
    {
        var now = DateTime.UtcNow;
        var preview = new TimelinerAnimationPreview(() => now);
        var request = Request();
        var unchanged = true;
        request.PreviewToken = preview.Issue(request, () => unchanged);
        request.Apply = true;
        if (change == "task") request.IndexPath = "0/1";
        else if (change == "scene") request.SceneId = "REF:other";
        else if (change == "token") request.PreviewToken = "wrong";
        else if (change == "expired") now = now.AddMinutes(2);
        else if (change == "preview only") request.Apply = false;
        else unchanged = false;
        var writes = 0;
        Assert.Throws<ArgumentException>(() => preview.Consume(request, () => writes++));
        unchanged = true; request.Apply = true;
        Assert.Throws<ArgumentException>(() => preview.Consume(request, () => writes++));
        Assert.Equal(0, writes);
    }
    [Fact]
    public void PreviewDoesNotWriteAndApplyIsSingleUseEvenAfterFailure()
    {
        var preview = new TimelinerAnimationPreview();
        var request = Request();
        var writes = 0;
        request.PreviewToken = preview.Issue(request, () => true);
        Assert.Equal(0, writes);
        request.Apply = true;
        preview.Consume(request, () => writes++);
        Assert.Throws<ArgumentException>(() => preview.Consume(request, () => writes++));
        request.PreviewToken = preview.Issue(request, () => true);
        Assert.Throws<InvalidOperationException>(() => preview.Consume(request, () => throw new InvalidOperationException()));
        Assert.Throws<ArgumentException>(() => preview.Consume(request, () => writes++));
        Assert.Equal(1, writes);
        request.PreviewToken = preview.Issue(request, () => true);
        preview.Issue(request, () => true);
        Assert.Throws<ArgumentException>(() => preview.Consume(request, () => writes++));
        request.PreviewToken = preview.Issue(request, () => true);
        preview.Clear();
        Assert.Throws<ArgumentException>(() => preview.Consume(request, () => writes++));
    }
    [Theory]
    [InlineData("", "REF:scene")]
    [InlineData("00", "REF:scene")]
    [InlineData("0//1", "REF:scene")]
    [InlineData("0", "")]
    public void InvalidAddressCannotIssuePreview(string path, string scene)
        => Assert.Throws<ArgumentException>(() => new TimelinerAnimationPreview().Issue(
            new() { IndexPath = path, SceneId = scene }, () => true));
    [Fact]
    public void DifferentOrUnresolvedLinkIsRejectedButSameSceneIsAllowed()
    {
        TimelinerAnimationPreview.GuardLink(false, false);
        TimelinerAnimationPreview.GuardLink(true, true);
        Assert.Throws<ArgumentException>(() => TimelinerAnimationPreview.GuardLink(true, false));
    }
    [Theory]
    [InlineData("ok")]
    [InlineData("wrong reference")]
    [InlineData("wrong item")]
    [InlineData("unresolved")]
    [InlineData("wrong behavior")]
    [InlineData("unrelated edit")]
    [InlineData("read failure")]
    [InlineData("write failure")]
    public void CommitRequiresSuccessfulWriteAndNativeReadback(string outcome)
    {
        var calls = new List<string>();
        void Run() => TimelinerAnimationPreview.WriteVerified(
            () => { calls.Add("write"); if (outcome == "write failure") throw new InvalidOperationException(); },
            () =>
            {
                calls.Add("read");
                if (outcome == "read failure") throw new InvalidOperationException();
                return TimelinerAnimationPreview.ReadbackMatches("part", "scene", outcome == "wrong reference" ? "other" : "part",
                    outcome == "wrong item" ? "other" : "scene", outcome != "unresolved", outcome == "wrong behavior" ? "Start" : "Scale") &&
                    outcome != "unrelated edit";
            },
            () => calls.Add("commit"));
        if (outcome == "ok") { Run(); Assert.Equal(new[] { "write", "read", "commit" }, calls); }
        else { Assert.Throws<InvalidOperationException>(Run); Assert.DoesNotContain("commit", calls); }
    }
    [Fact]
    public void HostRouteUsesApprovalAndDocumentGateAndConditionalNativeHandler()
    {
        Assert.Equal("timeliner_bind_animation", HostCommandNames.TimelinerBindAnimation);
        Assert.True(HostCommandEffects.IsKnown(HostCommandNames.TimelinerBindAnimation));
        Assert.True(HostCommandEffects.RequiresApproval(HostCommandNames.TimelinerBindAnimation));
        Assert.False(HostRequestPolicy.IsRequestGateBypassCommand(HostCommandNames.TimelinerBindAnimation));
        var router = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper/Agent/Host/AgentHostService.CommandRouter.cs"));
        Assert.Contains("Register<TimelinerAnimationRequest>(HostCommandNames.TimelinerBindAnimation, true,", router);
        Assert.Contains("DeserializePayload<TimelinerAnimationRequest>, TimelinerAnimationHandler.Execute", router);
        var project = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper/NavisHelper.csproj"));
        Assert.Contains("TimelinerAnimationHandler.cs\" Condition=\"'$(AnimatorSdkYear)' != ''\"", project);
    }
    private static TimelinerAnimationRequest Request() => new() { IndexPath = "0", SceneId = "REF:scene" };
}
