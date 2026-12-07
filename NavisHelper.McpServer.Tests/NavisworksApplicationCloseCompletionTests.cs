using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Host;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class NavisworksApplicationCloseCompletionTests
{
    [Theory]
    [InlineData("save")]
    [InlineData("discard")]
    [InlineData("prompt")]
    public void SuccessfulClose_RemainsCommittedWhenReplyFails(string mode)
    {
        var response = new CloseNavisworksResponse { Mode = mode, Apply = true, ExitScheduled = true };
        var failure = new IOException("Reply disconnected.");
        var scheduled = 0;
        Assert.True(CloseNavisworksReplyDelivery.IsCommittedClose(response));

        var error = Record.Exception(() => CloseNavisworksReplyDelivery.Deliver(
            () => throw failure,
            () => Assert.Fail("A failed write must not be drained."),
            () => scheduled++));

        Assert.Same(failure, error);
        Assert.Equal(1, scheduled);
    }

    [Theory]
    [InlineData("save", false)]
    [InlineData("discard", false)]
    [InlineData("prompt", false)]
    [InlineData("save", true)]
    [InlineData("discard", true)]
    [InlineData("prompt", true)]
    public void PreviewOrUncommittedClose_DoesNotSchedule(string mode, bool apply)
    {
        Assert.False(CloseNavisworksReplyDelivery.IsCommittedClose(
            new CloseNavisworksResponse { Mode = mode, Apply = apply }));
    }

    [Fact]
    public void OrdinaryOrMissingPayload_IsNotACommittedClose()
    {
        Assert.False(CloseNavisworksReplyDelivery.IsCommittedClose(null));
        Assert.False(CloseNavisworksReplyDelivery.IsCommittedClose(new object()));
    }
}
