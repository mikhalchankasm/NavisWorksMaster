using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashGroupCustomBatchTests
{
    [Fact]
    public void ValidateBatch_AcceptsValidMultiTestSpecsAndDefaultHandle()
    {
        var specs = new List<ClashCustomGroupSpec>
        {
            new()
            {
                GroupName = "0001_T1",
                ResultHandles = new List<string> { "clash-result:1:1", "clash-result:1:2" },
                Status = "Reviewed",
                Comment = "Batch note",
            },
            new()
            {
                TestName = "T2",
                GroupName = "0001_T2",
                ResultNames = new List<string> { "Clash 1" },
            },
        };

        Assert.Null(ClashGroupCustomBatchRules.ValidateBatch(specs, "clash-test:1"));
    }

    [Fact]
    public void ValidateBatch_RejectsMissingSelectorsInvalidStatusAndExcessCount()
    {
        Assert.NotNull(ClashGroupCustomBatchRules.ValidateBatch(new List<ClashCustomGroupSpec>(), "clash-test:1"));
        Assert.NotNull(ClashGroupCustomBatchRules.ValidateBatch(new List<ClashCustomGroupSpec>
        {
            new() { GroupName = "", ResultHandles = new List<string> { "clash-result:1:1" } },
        }, "clash-test:1"));
        Assert.NotNull(ClashGroupCustomBatchRules.ValidateBatch(new List<ClashCustomGroupSpec>
        {
            new() { GroupName = "G1" },
        }, "clash-test:1"));
        Assert.NotNull(ClashGroupCustomBatchRules.ValidateBatch(new List<ClashCustomGroupSpec>
        {
            new() { GroupName = "G1", ResultHandles = new List<string> { "clash-result:1:1" } },
        }, ""));
        Assert.NotNull(ClashGroupCustomBatchRules.ValidateBatch(new List<ClashCustomGroupSpec>
        {
            new() { GroupName = "G1", ResultHandles = new List<string> { "clash-result:1:1" }, Status = "Bogus" },
        }, "clash-test:1"));
    }
}
