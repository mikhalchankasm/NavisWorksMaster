using System.Reflection;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class PrintCurrentViewTests
{
    private readonly FakePrinter _printer = new();
    private static PrintCurrentViewRequest Request(bool apply = false) => new()
    {
        PrinterName = "Office", Apply = apply, ConfirmedPrinterName = apply ? "Office" : "",
    };

    [Theory]
    [InlineData(false, "preview", 0)]
    [InlineData(true, "submitted", 1)]
    public void PreviewOrSubmitOnce(bool apply, string state, int submissions)
    {
        var response = _printer.Run(Request(apply));
        Assert.Equal(state, response.SubmissionState);
        Assert.Equal(apply, response.Apply);
        Assert.Equal("Office", response.PrinterName);
        Assert.Equal(submissions, _printer.Submissions);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Office ")]
    [InlineData("Office\n")]
    [InlineData("office")]
    [InlineData("Off")]
    [InlineData("Missing")]
    public void RejectsInvalidOrInexactPrinter(string name)
    {
        Assert.Throws<ArgumentException>(() => _printer.Run(new() { PrinterName = name, Apply = true, ConfirmedPrinterName = name }));
        Assert.Equal(0, _printer.Submissions);
    }

    [Theory]
    [InlineData("Office")]
    [InlineData("office")]
    public void RejectsDuplicateOrCaseAmbiguousInstalledNames(string duplicate)
    {
        _printer.Names = ["Office", duplicate];
        Assert.Throws<ArgumentException>(() => _printer.Run(Request(true)));
        Assert.Equal(0, _printer.Submissions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoInstalledPrinterNeverFallsBackToDefault(bool apply)
    {
        _printer.Names = [];
        Assert.Throws<ArgumentException>(() => _printer.Run(Request(apply)));
        Assert.Equal(0, _printer.Submissions);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("office")]
    [InlineData("Other")]
    public void ApplyRequiresConfirmationOfExactPrinter(string confirmation)
    {
        var request = Request(true);
        request.ConfirmedPrinterName = confirmation;
        Assert.Throws<ArgumentException>(() => _printer.Run(request));
        Assert.Equal(0, _printer.Submissions);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void RefusesMissingDocumentOrView(bool document, bool view)
    {
        Assert.Throws<ArgumentException>(() => _printer.Run(Request(true), document, view));
        Assert.Equal(0, _printer.Submissions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeadlineOrCancellationDuringValidationPreventsDispatch(bool cancel)
    {
        long elapsed = 0;
        using var cancellation = new CancellationTokenSource();
        using var deadline = HostRequestDeadline.Begin(100, () => elapsed, cancellation.Token);
        _printer.OnList = () => { if (cancel) cancellation.Cancel(); else elapsed = 100; };
        Assert.Throws<OperationCanceledException>(() => _printer.Run(Request(true)));
        Assert.Equal(0, _printer.Submissions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AlreadyStoppedRequestDoesNotEnumerateOrSubmit(bool cancel)
    {
        using var cancellation = new CancellationTokenSource();
        if (cancel) cancellation.Cancel();
        using var deadline = HostRequestDeadline.Begin(cancel ? 100 : 0, () => 0, cancellation.Token);
        _printer.OnList = () => throw new InvalidOperationException("must not enumerate");
        Assert.Throws<OperationCanceledException>(() => _printer.Run(Request(true)));
        Assert.Equal(0, _printer.Submissions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExceptionIncludingCancellationAfterDispatchIsUnknownAndNeverRetried(bool cancel)
    {
        _printer.Failure = cancel ? new OperationCanceledException() : new IOException("fake spooler failure");
        Assert.Equal("unknown", _printer.Run(Request(true)).SubmissionState);
        Assert.Equal(1, _printer.Submissions);
    }

    [Fact]
    public void PrinterEnumerationFailureNeverSubmits()
    {
        _printer.OnList = () => throw new IOException("fake enumeration failure");
        Assert.Throws<IOException>(() => _printer.Run(Request(true)));
        Assert.Equal(0, _printer.Submissions);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(" nw-1 ")]
    public async Task ExplicitInstanceIsRequiredBeforeAnyHostCall(string instance)
    {
        var bridge = new HostBridgeClient(null);
        var error = await Assert.ThrowsAsync<HostCallException>(() => bridge.PrintCurrentViewAsync(
            Request(true), default, new HostTargetOptions { InstanceId = instance }));
        Assert.Equal(ErrorCodes.SchemaViolation, error.ErrorCode);
    }

    [Fact]
    public void PrintViewIsProtectedInViewProfileAndExcludedFromReadOnly()
    {
        var method = typeof(PrintCurrentViewTools).GetMethod(nameof(PrintCurrentViewTools.PrintCurrentView))!;
        Assert.Equal(ToolEffects.Host, method.GetCustomAttribute<ToolCapabilitiesAttribute>()!.Effects);
        Assert.True(HostCommandEffects.RequiresApproval(HostCommandNames.PrintCurrentView));
        Assert.Contains("print_current_view", McpToolProfile.Sets["view"]);
        Assert.False(new McpReadOnlyMode(true, [method]).IsAllowed("print_current_view"));
        var schema = McpServerTool.Create(method, _ => throw new InvalidOperationException()).ProtocolTool.InputSchema;
        Assert.Equal(new[] { "printerName", "instanceId" }, schema.GetProperty("required").EnumerateArray().Select(p => p.GetString()));
    }

    private sealed class FakePrinter
    {
        internal string[] Names = ["Office"];
        internal int Submissions;
        internal Action OnList = () => { };
        internal Exception Failure;
        internal PrintCurrentViewResponse Run(PrintCurrentViewRequest request, bool document = true, bool view = true) =>
            new PrintCurrentViewService().Execute(request, document, view,
                () => { OnList(); return Names; },
                name => { Assert.Equal("Office", name); Submissions++; if (Failure != null) throw Failure; });
    }
}
