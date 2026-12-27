using System.Reflection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class McpReadOnlyModeTests
{
    [Theory]
    [InlineData(false, null, false)]
    [InlineData(false, "0", false)]
    [InlineData(false, "false", false)]
    [InlineData(false, "", false)]
    [InlineData(false, "  ", false)]
    [InlineData(false, "Off", false)]
    [InlineData(false, "yes", true)]
    [InlineData(false, " on ", true)]
    [InlineData(false, "1", true)]
    [InlineData(false, "TRUE", true)]
    [InlineData(true, null, true)]
    [InlineData(true, "false", true)]
    public void ParseCombinesSwitchAndEnvironment(bool hasSwitch, string value, bool expected)
    {
        Assert.Equal(expected, McpReadOnlyMode.Parse(hasSwitch ? new[] { "--read-only" } : Array.Empty<string>(), value));
    }

    [Theory]
    [InlineData("--read-only=true", true)]
    [InlineData("--read-only=1", true)]
    [InlineData("--READ-ONLY", true)]
    [InlineData("--read-only ", true)]
    [InlineData(" --read-only = true", true)]
    [InlineData("--read-only:true", true)]
    [InlineData("--read-only true", true)]
    [InlineData("--read-only false", false)]
    [InlineData("--read-only\t=true", true)]
    [InlineData("--read-only\n", true)]
    [InlineData("--read-only=no", false)]
    [InlineData("--tools=core", false)]
    public void TheSwitchAcceptsAValue(string argument, bool expected) =>
        Assert.Equal(expected, McpReadOnlyMode.Parse(new[] { argument }, null));

    [Theory]
    [InlineData("--read-only=false")]
    [InlineData("--read-only", "false")]
    public void ASwitchTurnedOffDoesNotOverrideTheVariable(params string[] args) =>
        Assert.True(McpReadOnlyMode.Parse(args, "1"));

    // #1220: a shell passes "--read-only false" as two arguments; the second one used to be ignored.
    [Theory]
    [InlineData(false, "--read-only", "false")]
    [InlineData(false, "--read-only", " Off ")]
    [InlineData(false, "--tools=core", "--read-only", "0", "--urls=x")]
    [InlineData(true, "--read-only", "true")]
    [InlineData(true, "--read-only", "--tools=core")]
    [InlineData(true, "--read-only", "/urls=x")]
    [InlineData(true, "--read-only", "--read-only", "false")]
    [InlineData(true, "--read-only=true", "--read-only", "false")]
    public void TheValueMayBeASeparateArgument(bool expected, params string[] args) =>
        Assert.Equal(expected, McpReadOnlyMode.Parse(args, null));

    [Fact]
    public void TheHostGetsNeitherTheSwitchNorItsValue()
    {
        McpReadOnlyMode.Parse(new[] { "--a=1", "--read-only", "false", "--tools=core", "--read-only", "--b", "2" }, null, out var others);
        Assert.Equal(new[] { "--a=1", "--tools=core", "--b", "2" }, others);
    }

    [Theory]
    [InlineData("ture")]
    [InlineData("")]
    [InlineData("=false")]
    [InlineData("core")]
    public void AnUnclearSeparateValueStopsTheServer(string value) =>
        Assert.Contains("--read-only", Assert.Throws<InvalidOperationException>(
            () => McpReadOnlyMode.Parse(new[] { "--read-only", value }, null)).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("--read-only=ture", null, "--read-only")]
    [InlineData("--read-only=", null, "--read-only")]
    [InlineData("--read-only==false", null, "--read-only")]
    [InlineData("--readonly", null, "--read-only")]
    [InlineData("--read_only=true", null, "--read-only")]
    [InlineData("--tools=core", "garbage", "NAVISHELPER_MCP_READ_ONLY")]
    public void AnUnclearValueStopsTheServerAndNamesTheSetting(string argument, string value, string setting) =>
        Assert.Contains(setting, Assert.Throws<InvalidOperationException>(
            () => McpReadOnlyMode.Parse(new[] { argument }, value)).Message, StringComparison.Ordinal);

    [Fact]
    public void ReadOnlyKeepsExactlyEffectFreeRegisteredTools()
    {
        var methods = McpReadOnlyMode.RegisteredToolMethods().ToList();
        var mode = new McpReadOnlyMode(true, methods);
        Assert.Equal(169, methods.Count);
        Assert.Equal(53, methods.Count(method => method.GetCustomAttribute<ToolCapabilitiesAttribute>().Effects == ToolEffects.None));
        foreach (var method in methods)
        {
            var name = System.Text.RegularExpressions.Regex.Replace(
                System.Text.RegularExpressions.Regex.Replace(method.Name, "(.)([A-Z][a-z]+)", "$1_$2"),
                "([a-z0-9])([A-Z])", "$1_$2").ToLowerInvariant();
            var expected = method.GetCustomAttribute<ToolCapabilitiesAttribute>().Effects == ToolEffects.None;
            Assert.Equal(expected, mode.IsAllowed(name));
        }
        Assert.False(mode.IsAllowed("unknown_tool"));
        var normal = new McpReadOnlyMode(false, methods);
        Assert.All(methods, method => Assert.True(normal.IsAllowed(method.Name)));
    }

    [Fact]
    public void RefusalCarriesStableCodeAndNamesTool()
    {
        var mode = new McpReadOnlyMode(true, McpReadOnlyMode.RegisteredToolMethods());
        Assert.False(mode.IsAllowed("create_viewpoint"));
        var refusal = McpReadOnlyMode.Refuse("create_viewpoint");
        Assert.True(refusal.IsError);
        var message = Assert.Single(refusal.Content.OfType<TextContentBlock>()).Text;
        Assert.Contains(ErrorCodes.ReadOnlyMode, message);
        Assert.Contains("create_viewpoint", message);
        Assert.Contains("started read-only", message);
    }

    [Fact]
    public void ErrorContractIncludesNonRetryableRefusal()
    {
        var item = Assert.Single(HostBridgeClient.GetErrorContract().Errors, item => item.ErrorCode == ErrorCodes.ReadOnlyMode);
        Assert.False(item.Retryable);
    }
}
