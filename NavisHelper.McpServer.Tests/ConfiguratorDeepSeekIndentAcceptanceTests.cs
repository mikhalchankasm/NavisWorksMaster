using System;
using System.IO;
using NavisHelper.McpConfigurator;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #794: the editor only edits the indentation layout it writes itself.
public sealed class ConfiguratorDeepSeekIndentAcceptanceTests
{
    private const string ServerPath = @"C:\Users\Me\AppData\Local\NavisHelper\McpServer\NavisHelper.McpServer.exe";

    [Theory]
    [InlineData("- id: mcp\n  config:\n      servers:\n          github:\n              command: npx\n")]
    [InlineData("- id: mcp\n  config:\n    servers:\n        github:\n            command: npx\n")]
    [InlineData("- id: mcp\n  config:\n   servers:\n      github:\n         command: npx\n")]
    [InlineData("- id: mcp\n  config:\n    servers:\n      github:\n          command: npx\n")]
    public void OtherIndentationLayoutsAreRefused(string patch)
    {
        Assert.Throws<InvalidDataException>(() => DeepSeekPatchConfig.SetServer(patch, ServerPath, out _));
        Assert.Throws<InvalidDataException>(() => DeepSeekPatchConfig.RemoveServer(patch, out _));
    }

    [Fact]
    public void TheTwoSpaceLayoutStillWorks()
    {
        var patch = "- id: mcp\n  config:\n    servers:\n      github:\n        command: npx\n        args:\n          - -y\n";

        var text = DeepSeekPatchConfig.SetServer(patch, ServerPath, out var changed);

        Assert.True(changed);
        Assert.Equal(ServerPath, DeepSeekPatchConfig.ReadCommand(text));
        Assert.Equal(patch, DeepSeekPatchConfig.RemoveServer(text, out _));
    }
}
