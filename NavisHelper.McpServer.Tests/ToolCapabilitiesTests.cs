using System.Collections;
using System.Reflection;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ToolCapabilitiesTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(" nw-1 ")]
    public async Task ExplicitInstanceIsRequiredBeforeAnyHostCall(string instance)
    {
        var bridge = new HostBridgeClient(null);
        var error = await Assert.ThrowsAsync<HostCallException>(() => bridge.PrintCurrentViewAsync(
            new PrintCurrentViewRequest { Apply = true }, default, new HostTargetOptions { InstanceId = instance }));
        Assert.Equal(ErrorCodes.SchemaViolation, error.ErrorCode);
    }

    [Fact]
    public async Task PrintViewNeverRetriesAndSeparatesRefusalFromAmbiguousDispatch()
    {
        var request = new PrintCurrentViewRequest { PrinterName = "Test", Apply = true };
        Assert.False(HostBridgeClient.CanRetryBusy(HostCommandNames.PrintCurrentView, ErrorCodes.HostBusy));
        Assert.True(HostBridgeClient.CanRetryBusy(HostCommandNames.HostStatus, ErrorCodes.HostBusy));
        foreach (var failure in new Exception[] { new EndOfStreamException(), new OperationCanceledException(),
            new HostCallException(ErrorCodes.SchemaViolation, "request_id mismatch."), new HostCallException(ErrorCodes.RequestTimeout, "timeout") })
        {
            var attempts = 0;
            var state = await HostBridgeClient.SendPrintOnceAsync(request, track =>
            {
                attempts++;
                track(true);
                throw failure;
            });
            Assert.Equal(1, attempts);
            Assert.Equal("unknown", state.SubmissionState);
        }
        await Assert.ThrowsAsync<IOException>(() => HostBridgeClient.SendPrintOnceAsync(request, _ => throw new IOException()));
        await Assert.ThrowsAsync<HostCallException>(() => HostBridgeClient.SendPrintOnceAsync(request, track =>
        {
            track(true);
            track(false);
            throw new HostCallException(ErrorCodes.HostBusy, "refused");
        }));
    }

    [Fact]
    public void PrintViewIsProtectedInViewProfileAndExcludedFromReadOnly()
    {
        var method = typeof(PrintCurrentViewTools).GetMethod(nameof(PrintCurrentViewTools.PrintCurrentView))!;
        Assert.Equal(ToolEffects.Host, method.GetCustomAttribute<ToolCapabilitiesAttribute>()!.Effects);
        Assert.True(HostCommandEffects.RequiresApproval(HostCommandNames.PrintCurrentView));
        Assert.Contains("print_current_view", McpToolProfile.Sets["view"]);
        Assert.False(new McpReadOnlyMode(true, [method]).IsAllowed("print_current_view"));
        var schema = McpServerTool.Create(method, _ => throw new InvalidOperationException()).ProtocolTool.InputSchema;
        Assert.Equal(new[] { "printerName", "instanceId" }, schema.GetProperty("required").EnumerateArray().Select(p => p.GetString()));
    }

    private static IReadOnlyList<MethodInfo> ToolMethods => typeof(NavisworksHostTools).Assembly
        .GetTypes()
        .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        .Where(method => method.IsDefined(typeof(McpServerToolAttribute), inherit: false))
        .ToList();

    [Fact]
    public void EveryMcpToolHasExactlyOneCapabilityDeclaration()
    {
        var methods = ToolMethods;
        Assert.Equal(160, methods.Count);
        foreach (var method in methods)
        {
            var declarations = method.GetCustomAttributes<ToolCapabilitiesAttribute>(inherit: false).ToList();
            Assert.True(declarations.Count == 1, $"{method.DeclaringType?.Name}.{method.Name} has {declarations.Count} capability declarations");
            Assert.False(declarations[0].RequiresDocument && !declarations[0].RequiresHost);
        }
    }

    [Fact]
    public void ToolsWithApplyParameterDeclareAnEffect()
    {
        foreach (var method in ToolMethods)
        {
            if (!method.GetParameters().Any(parameter => parameter.Name == "apply"))
                continue;

            var capabilities = method.GetCustomAttribute<ToolCapabilitiesAttribute>();
            Assert.NotNull(capabilities);
            Assert.NotEqual(ToolEffects.None, capabilities.Effects);
        }
    }

    [Fact]
    public void ScenarioCatalogWritesAgreeWithToolCapabilities()
    {
        var field = typeof(ScenarioLibraryService).GetField("ToolDescriptors", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(field);
        var catalog = Assert.IsAssignableFrom<IDictionary>(field.GetValue(null));
        Assert.NotEmpty(catalog.Keys.Cast<object>());

        foreach (DictionaryEntry entry in catalog)
        {
            var descriptor = entry.Value;
            var descriptorType = descriptor.GetType();
            var method = Assert.IsAssignableFrom<MethodInfo>(descriptorType.GetProperty("Method")?.GetValue(descriptor));
            var capabilities = method.GetCustomAttribute<ToolCapabilitiesAttribute>();
            Assert.NotNull(capabilities);
            var mutatesModel = (bool)descriptorType.GetProperty("MutatesModel").GetValue(descriptor);
            var writesFiles = (bool)descriptorType.GetProperty("WritesFiles").GetValue(descriptor);
            Assert.True(!mutatesModel || (capabilities.Effects & (ToolEffects.View | ToolEffects.Document)) != 0,
                $"{entry.Key}: scenario catalog declares a model change without View or Document");
            Assert.True(!writesFiles || (capabilities.Effects & ToolEffects.Files) != 0,
                $"{entry.Key}: scenario catalog declares file output without Files");
        }
    }
}
