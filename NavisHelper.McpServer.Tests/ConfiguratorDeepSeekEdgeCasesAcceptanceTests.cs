using System;
using System.IO;
using System.Linq;
using NavisHelper.McpConfigurator;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #788: DeepSeek patch layouts the editor must refuse or read exactly.
public sealed class ConfiguratorDeepSeekEdgeCasesAcceptanceTests
{
    private const string ServerPath = @"C:\Users\Me\AppData\Local\NavisHelper\McpServer\NavisHelper.McpServer.exe";

    [Fact]
    public void AServerWhoseNameOnlyStartsWithNavishelperIsLeftAlone()
    {
        var patch = "- id: mcp\n  config:\n    servers:\n      navishelper:backup:\n        transport: stdio\n        command: other.exe\n";

        Assert.Null(DeepSeekPatchConfig.ReadCommand(patch));
        var text = DeepSeekPatchConfig.SetServer(patch, ServerPath, out _);
        Assert.Contains("      navishelper:backup:\n        transport: stdio\n        command: other.exe\n", text, StringComparison.Ordinal);
        Assert.Equal(ServerPath, DeepSeekPatchConfig.ReadCommand(text));
        Assert.Equal(patch, DeepSeekPatchConfig.RemoveServer(text, out _));
    }

    [Theory]
    [InlineData("- id: mcp\n  'config':\n    servers:\n      github:\n        command: npx\n")]
    [InlineData("- id: mcp\n  config:\n    \"servers\":\n      github:\n        command: npx\n")]
    [InlineData("- id: mcp\n  config:\n    servers:\n      github: &shared\n        command: npx\n      backup: *shared\n")]
    [InlineData("- id: mcp\n  config:\n    servers:\n      navishelper: &nh\n        transport: stdio\n        command: x.exe\n")]
    [InlineData("- id: mcp\n  config:\n    servers:\n      github:\n        command: npx\n        args:\n          - &arg |\n            first\n            # second\n")]
    [InlineData("- id: mcp\n  config:\n    servers:\n      github:\n        command: npx\n        args:\n          - !!str >\n            first\n            # second\n")]
    public void LayoutsThatCannotBeEditedSafelyAreRefused(string patch)
    {
        Assert.Throws<InvalidDataException>(() => DeepSeekPatchConfig.SetServer(patch, ServerPath, out _));
    }

    [Fact]
    public void ATabBeforeTheHashStartsAComment()
    {
        var patch = "- id: mcp\n  config:\n    servers:\n      navishelper:\n        transport: stdio\n        command: C:\\Tools\\nh.exe\t# pinned\n";

        Assert.Equal(@"C:\Tools\nh.exe", DeepSeekPatchConfig.ReadCommand(patch));
    }
}
