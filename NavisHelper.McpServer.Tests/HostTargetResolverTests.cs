using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class HostTargetResolverTests
{
    [Fact]
    public void Resolve_UsesExplicitInstanceBeforeVersion()
    {
        var selected = HostTargetResolver.Resolve(
            new[]
            {
                Record("nw-2026", "2026"),
                Record("nw-2027", "2027"),
            },
            new HostTargetOptions { InstanceId = "NW-2026", NavisworksVersion = "2027" },
            string.Empty,
            JsonOptions);

        Assert.Equal("nw-2026", selected.InstanceId);
    }

    [Fact]
    public void Resolve_RejectsAmbiguousVersionWithExistingErrorCode()
    {
        var error = Assert.Throws<HostCallException>(() => HostTargetResolver.Resolve(
            new[] { Record("nw-a", "2027"), Record("nw-b", "2027") },
            new HostTargetOptions { NavisworksVersion = "2027" },
            string.Empty,
            JsonOptions));

        Assert.Equal(ErrorCodes.MultipleHostsDetected, error.ErrorCode);
    }

    [Fact]
    public void Resolve_UsesConfiguredInstanceBeforeSingleHostFallback()
    {
        var selected = HostTargetResolver.Resolve(
            new[] { Record("nw-a", "2026"), Record("nw-b", "2027") },
            null,
            "nw-b",
            JsonOptions);

        Assert.Equal("nw-b", selected.InstanceId);
    }

    [Fact]
    public void Resolve_InstanceNotFoundIncludesAliveHostHints()
    {
        var error = Assert.Throws<HostCallException>(() => HostTargetResolver.Resolve(
            new[] { Record("nw-new-2027", "2027", "Plant.nwd", 4321) },
            new HostTargetOptions { InstanceId = "nw-old-2027" },
            string.Empty,
            JsonOptions));

        Assert.Equal(ErrorCodes.InstanceNotFound, error.ErrorCode);
        Assert.Contains("nw-old-2027", error.Message, StringComparison.Ordinal);
        Assert.Contains("nw-new-2027", error.Message, StringComparison.Ordinal);
        Assert.Contains("Plant.nwd", error.Message, StringComparison.Ordinal);
        Assert.Contains("4321", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_MissingVersionIncludesAliveHostHints()
    {
        var error = Assert.Throws<HostCallException>(() => HostTargetResolver.Resolve(
            new[] { Record("nw-2027", "2027", "Plant.nwd", 999) },
            new HostTargetOptions { NavisworksVersion = "2026" },
            string.Empty,
            JsonOptions));

        Assert.Equal(ErrorCodes.InstanceNotFound, error.ErrorCode);
        Assert.Contains("nw-2027", error.Message, StringComparison.Ordinal);
        Assert.Contains("Plant.nwd", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveWithRecovery_AutoRebindsSingleMatchingDocumentWhenAllowed()
    {
        var result = HostTargetResolver.ResolveWithRecovery(
            new[] { Record("nw-restarted", "2027", "Plant.nwd", 2002) },
            new HostTargetOptions { InstanceId = "nw-old" },
            string.Empty,
            JsonOptions,
            allowAutoRebind: true,
            rememberedDocumentTitle: "plant.nwd");

        Assert.Equal("nw-restarted", result.Record.InstanceId);
        Assert.Equal("nw-old", result.AutoReboundFromInstanceId);
        Assert.Contains("nw-old", result.AutoRebindWarning, StringComparison.Ordinal);
        Assert.Contains("nw-restarted", result.AutoRebindWarning, StringComparison.Ordinal);
        Assert.Contains("Plant.nwd", result.AutoRebindWarning, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveWithRecovery_RefusesAutoRebindOnMismatchMultipleHostsOrEnvPin()
    {
        // Different document title
        var mismatch = Assert.Throws<HostCallException>(() => HostTargetResolver.ResolveWithRecovery(
            new[] { Record("nw-new", "2027", "Other.nwd", 10) },
            new HostTargetOptions { InstanceId = "nw-old" },
            string.Empty,
            JsonOptions,
            allowAutoRebind: true,
            rememberedDocumentTitle: "Plant.nwd"));
        Assert.Equal(ErrorCodes.InstanceNotFound, mismatch.ErrorCode);
        Assert.Contains("nw-new", mismatch.Message, StringComparison.Ordinal);

        // Multiple running hosts
        var multi = Assert.Throws<HostCallException>(() => HostTargetResolver.ResolveWithRecovery(
            new[] { Record("nw-1", "2027", "Plant.nwd", 10), Record("nw-2", "2027", "Plant.nwd", 11) },
            new HostTargetOptions { InstanceId = "nw-old" },
            string.Empty,
            JsonOptions,
            allowAutoRebind: true,
            rememberedDocumentTitle: "Plant.nwd"));
        Assert.Equal(ErrorCodes.InstanceNotFound, multi.ErrorCode);
        Assert.Contains("nw-1", multi.Message, StringComparison.Ordinal);
        Assert.Contains("nw-2", multi.Message, StringComparison.Ordinal);

        // Strict NAVISHELPER_INSTANCE_ID pin
        var envPinned = Assert.Throws<HostCallException>(() => HostTargetResolver.ResolveWithRecovery(
            new[] { Record("nw-new", "2027", "Plant.nwd", 10) },
            new HostTargetOptions { InstanceId = "nw-old" },
            configuredInstanceId: "nw-old",
            JsonOptions,
            allowAutoRebind: true,
            rememberedDocumentTitle: "Plant.nwd"));
        Assert.Equal(ErrorCodes.InstanceNotFound, envPinned.ErrorCode);
        Assert.Contains("nw-new", envPinned.Message, StringComparison.Ordinal);

        // Disallowed (mutating / handle-bearing)
        var disallowed = Assert.Throws<HostCallException>(() => HostTargetResolver.ResolveWithRecovery(
            new[] { Record("nw-new", "2027", "Plant.nwd", 10) },
            new HostTargetOptions { InstanceId = "nw-old" },
            string.Empty,
            JsonOptions,
            allowAutoRebind: false,
            rememberedDocumentTitle: "Plant.nwd"));
        Assert.Equal(ErrorCodes.InstanceNotFound, disallowed.ErrorCode);
    }

    [Fact]
    public void IsSafeReadOnlyRebindCommand_AllowsPureReadsAndBlocksMutationsAndStatusPolls()
    {
        Assert.True(HostTargetResolver.IsSafeReadOnlyRebindCommand(HostCommandNames.ListRootItems));
        Assert.True(HostTargetResolver.IsSafeReadOnlyRebindCommand(HostCommandNames.FindItems));
        Assert.True(HostTargetResolver.IsSafeReadOnlyRebindCommand(HostCommandNames.ClashListResults));
        Assert.True(HostTargetResolver.IsSafeReadOnlyRebindCommand(HostCommandNames.MeasureMinDistance));

        Assert.False(HostTargetResolver.IsSafeReadOnlyRebindCommand(HostCommandNames.SelectItems));
        Assert.False(HostTargetResolver.IsSafeReadOnlyRebindCommand(HostCommandNames.ClashManageTests));
        Assert.False(HostTargetResolver.IsSafeReadOnlyRebindCommand(HostCommandNames.SaveDocument));
        Assert.False(HostTargetResolver.IsSafeReadOnlyRebindCommand(HostCommandNames.LastOperationStatus));
        Assert.False(HostTargetResolver.IsSafeReadOnlyRebindCommand(HostCommandNames.FindItemsStatus));
        Assert.False(HostTargetResolver.IsSafeReadOnlyRebindCommand(HostCommandNames.ClashRunStatus));
    }

    [Fact]
    public void PayloadCarriesRuntimeHandle_DetectsHandlesAndOperationIds()
    {
        Assert.False(HostTargetResolver.PayloadCarriesRuntimeHandle(null));
        Assert.False(HostTargetResolver.PayloadCarriesRuntimeHandle(new ListRootItemsRequest { Limit = 50 }));
        Assert.False(HostTargetResolver.PayloadCarriesRuntimeHandle(new FindItemsRequest { Query = "Pump" }));
        Assert.False(HostTargetResolver.PayloadCarriesRuntimeHandle(new MeasureMinDistanceRequest { PathA = "A", PathB = "B" }));

        Assert.True(HostTargetResolver.PayloadCarriesRuntimeHandle(new FindItemsRequest { ScopeHandle = "mh_001" }));
        Assert.True(HostTargetResolver.PayloadCarriesRuntimeHandle(new MeasureMinDistanceRequest { MatchHandleA = "mh_001", PathB = "B" }));
        Assert.True(HostTargetResolver.PayloadCarriesRuntimeHandle(new ClashManageTestsRequest { TestHandles = { "clash-test:1" } }));
        Assert.True(HostTargetResolver.PayloadCarriesRuntimeHandle(new FindItemsJobStatusRequest { OperationId = "op-1" }));
        Assert.True(HostTargetResolver.PayloadCarriesRuntimeHandle(new LastOperationStatusRequest { RequestId = "req-1" }));
    }

    [Fact]
    public void TryAppendWarning_AddsWarningOnce()
    {
        var response = new FindItemsResponse();
        HostTargetResolver.TryAppendWarning(response, "rebound warning");
        HostTargetResolver.TryAppendWarning(response, "rebound warning");
        Assert.Single(response.Warnings);
        Assert.Equal("rebound warning", response.Warnings[0]);
    }

    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower,
    };

    private static InstanceDiscoveryRecord Record(string instanceId, string version, string documentTitle = "", int pid = 1000)
    {
        return new InstanceDiscoveryRecord
        {
            InstanceId = instanceId,
            NavisworksVersion = version,
            DocumentTitle = documentTitle,
            Pid = pid,
        };
    }
}
