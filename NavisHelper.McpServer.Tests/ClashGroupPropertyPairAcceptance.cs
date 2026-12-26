using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashGroupPropertyPairAcceptance
{
    [Fact]
    public void SidesAreIndependentAndPreviewIsDefault()
    {
        var request = new ClashGroupCustomRequest
        {
            PropertyPair = new ClashPropertyPair
            {
                CategoryA = "AR", PropertyA = "Model group", CategoryB = "KR", PropertyB = "Description"
            }
        };
        Assert.Equal("Model group", request.PropertyPair.PropertyA);
        Assert.Equal("Description", request.PropertyPair.PropertyB);
        Assert.NotEqual(true, request.Apply);
        Assert.NotNull(typeof(ClashGroupCustomResponse).GetProperty("PlanSha256"));
    }
}
