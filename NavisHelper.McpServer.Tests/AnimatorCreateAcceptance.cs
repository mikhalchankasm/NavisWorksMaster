using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public class AnimatorCreateAcceptance
{
    [Fact]
    public void PreviewIsDefaultAndHostRecognisesTheWrite()
    {
        Assert.False(new AnimatorCreateRequest().Apply);
        Assert.True(HostCommandEffects.IsKnown("animator_create_scene"));
        Assert.True(HostCommandEffects.RequiresApproval("animator_create_scene"));
    }
}
