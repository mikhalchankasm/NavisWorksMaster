using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashManageOperationHelperTests
{
    [Theory]
    [InlineData("run", "run")]
    [InlineData(" execute ", "run")]
    [InlineData("выполнить", "run")]
    [InlineData("запуск", "run")]
    [InlineData("reset", "reset")]
    [InlineData("clear", "reset")]
    [InlineData("сброс", "reset")]
    [InlineData("очистить", "reset")]
    [InlineData("compact", "compact")]
    [InlineData("compress", "compact")]
    [InlineData("сжать", "compact")]
    [InlineData("rename", "rename")]
    [InlineData("переименовать", "rename")]
    [InlineData("rename_batch", "rename_batch")]
    [InlineData("batch_rename", "rename_batch")]
    [InlineData("delete", "delete")]
    [InlineData("remove", "delete")]
    [InlineData("удалить", "delete")]
    [InlineData("move", "move")]
    [InlineData("reorder", "move")]
    [InlineData("переместить", "move")]
    [InlineData("порядок", "move")]
    [InlineData("sort", "sort")]
    [InlineData("sort_by_name", "sort")]
    [InlineData("sort_name", "sort")]
    [InlineData("сортировать", "sort")]
    [InlineData("set_settings", "set_settings")]
    [InlineData("settings", "set_settings")]
    [InlineData("configure", "set_settings")]
    [InlineData("config", "set_settings")]
    [InlineData("настройки", "set_settings")]
    [InlineData("настроить", "set_settings")]
    public void NormalizeOperation_ReturnsCanonicalOperationForAliases(string value, string expected)
    {
        Assert.Equal(expected, ClashManageOperationHelper.NormalizeOperation(value));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("unknown")]
    [InlineData("run_tests")]
    public void NormalizeOperation_ReturnsNullForInvalidOperation(string value)
    {
        Assert.Null(ClashManageOperationHelper.NormalizeOperation(value));
    }

    [Fact]
    public void ValidateDeleteAll_AllowsDeleteWithoutScopeFilters()
    {
        Assert.Null(ClashManageOperationHelper.ValidateDeleteAll(new ClashManageTestsRequest { DeleteAll = true }, ClashManageOperationHelper.Delete));
        Assert.Null(ClashManageOperationHelper.ValidateDeleteAll(new ClashManageTestsRequest { DeleteAll = false, TestName = "A" }, ClashManageOperationHelper.Delete));
        Assert.Null(ClashManageOperationHelper.ValidateDeleteAll(new ClashManageTestsRequest { DeleteAll = null, NamePrefix = "P" }, ClashManageOperationHelper.Run));
    }

    [Theory]
    [InlineData("run")]
    [InlineData("reset")]
    [InlineData("compact")]
    [InlineData("rename")]
    [InlineData("sort")]
    [InlineData("set_settings")]
    public void ValidateDeleteAll_RejectsNonDeleteOperations(string operation)
    {
        var error = ClashManageOperationHelper.ValidateDeleteAll(new ClashManageTestsRequest { DeleteAll = true }, operation);
        Assert.NotNull(error);
        Assert.Contains("delete", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateDeleteAll_RejectsCombiningWithAnyScopeFilter()
    {
        var cases = new[]
        {
            new ClashManageTestsRequest { DeleteAll = true, TestName = "A" },
            new ClashManageTestsRequest { DeleteAll = true, TestNames = { "A" } },
            new ClashManageTestsRequest { DeleteAll = true, TestHandles = { "clash-test:1" } },
            new ClashManageTestsRequest { DeleteAll = true, NamePrefix = "NH-" },
            new ClashManageTestsRequest { DeleteAll = true, FirstN = 5 },
            new ClashManageTestsRequest { DeleteAll = true, OnlyWithTotal = 0 },
        };

        foreach (var request in cases)
        {
            var error = ClashManageOperationHelper.ValidateDeleteAll(request, ClashManageOperationHelper.Delete);
            Assert.NotNull(error);
            Assert.Contains("cannot be combined", error, StringComparison.OrdinalIgnoreCase);
        }
    }
}
