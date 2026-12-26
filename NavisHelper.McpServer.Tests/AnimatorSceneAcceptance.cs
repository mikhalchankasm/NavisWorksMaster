using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class AnimatorSceneAcceptance
{
    [Fact]
    public void ObjectIdentityNeedsASelectionTrack()
    {
        Assert.Equal("object", AnimatorSceneClassifier.Classify(1, 0, 0, 0));
        Assert.Equal("camera", AnimatorSceneClassifier.Classify(0, 1, 0, 0));
        Assert.Equal("unknown", AnimatorSceneClassifier.Classify(0, 0, 0, 1));
        Assert.Equal("animator_list_scenes", HostCommandNames.AnimatorListScenes);
    }
}
