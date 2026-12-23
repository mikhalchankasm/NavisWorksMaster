using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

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
        Assert.Throws<ArgumentException>(() => Run(operation, 1, true));
        Assert.Empty(_writes);
    }

    [Theory]
    [InlineData("set")]
    [InlineData("clear")]
    public void NoSelectionCannotBecomeAGlobalReset(string operation)
    {
        Assert.Throws<InvalidOperationException>(() => Run(operation, 0));
        Assert.Throws<InvalidOperationException>(() => Run(operation, 0, true));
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
