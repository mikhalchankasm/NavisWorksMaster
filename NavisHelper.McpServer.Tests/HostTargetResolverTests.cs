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

    // #1256: a caller that always names its target gets the way out too, not only one that names nothing.
    [Theory]
    [InlineData("nw-old", "", "")]
    [InlineData("", "2027", "")]
    [InlineData("", "", "Plant")]
    [InlineData("", "", "")]
    public void Resolve_WithoutAnyHost_NamesStartNavisworks(string instanceId, string version, string title)
    {
        var error = Assert.Throws<HostCallException>(() => HostTargetResolver.Resolve(
            Array.Empty<InstanceDiscoveryRecord>(),
            new HostTargetOptions { InstanceId = instanceId, NavisworksVersion = version, DocumentTitle = title },
            string.Empty,
            JsonOptions));

        Assert.Equal(ErrorCodes.InstanceNotFound, error.ErrorCode);
        Assert.Contains("Call start_navisworks", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LostConnection_IsNotOfferedAsSafeToRetry()
    {
        var item = Assert.Single(HostBridgeClient.GetErrorContract().Errors, item => item.ErrorCode == ErrorCodes.TransportConnectFailed);

        Assert.False(item.Retryable);
        Assert.Contains("Check the document", item.RecommendedAction, StringComparison.Ordinal);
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

    [Fact]
    public void Resolve_SelectsHostByDocumentTitleSubstringCaseInsensitively()
    {
        var selected = HostTargetResolver.Resolve(
            new[]
            {
                Record("nw-a", "2027", "Unit1_Plant.nwf", 101),
                Record("nw-b", "2027", "ГП4_Генплан.nwd", 102),
            },
            new HostTargetOptions { DocumentTitle = "гп4" },
            string.Empty,
            JsonOptions);

        Assert.Equal("nw-b", selected.InstanceId);
    }

    [Fact]
    public void Resolve_DocumentTitleNarrowsByVersionAndRejectsAmbiguousOrMissing()
    {
        var records = new[]
        {
            Record("nw-26", "2026", "Plant_Master.nwf", 201),
            Record("nw-27", "2027", "Plant_Master.nwf", 202),
        };

        var narrowed = HostTargetResolver.Resolve(
            records,
            new HostTargetOptions { DocumentTitle = "Plant_Master", NavisworksVersion = "2027" },
            string.Empty,
            JsonOptions);
        Assert.Equal("nw-27", narrowed.InstanceId);

        var ambiguous = Assert.Throws<HostCallException>(() => HostTargetResolver.Resolve(
            records,
            new HostTargetOptions { DocumentTitle = "Plant" },
            string.Empty,
            JsonOptions));
        Assert.Equal(ErrorCodes.MultipleHostsDetected, ambiguous.ErrorCode);

        var missing = Assert.Throws<HostCallException>(() => HostTargetResolver.Resolve(
            records,
            new HostTargetOptions { DocumentTitle = "MissingDoc" },
            string.Empty,
            JsonOptions));
        Assert.Equal(ErrorCodes.InstanceNotFound, missing.ErrorCode);
        Assert.Contains("Plant_Master.nwf", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveWithRecovery_UsesConfiguredDocumentTitleEnvFallback()
    {
        var result = HostTargetResolver.ResolveWithRecovery(
            new[]
            {
                Record("nw-1", "2027", "SiteA.nwf", 301),
                Record("nw-2", "2027", "SiteB.nwf", 302),
            },
            null,
            string.Empty,
            JsonOptions,
            allowAutoRebind: false,
            rememberedDocumentTitle: string.Empty,
            configuredDocumentTitle: "SiteB");

        Assert.Equal("nw-2", result.Record.InstanceId);
    }

    [Theory]
    [InlineData("doc:ГП4", "", "", "ГП4")]
    [InlineData("TITLE: Plant.nwf ", "", "", "Plant.nwf")]
    [InlineData("", "2027", "Master", "Master")]
    public void CreateTarget_ParsesDocAndTitlePrefixInInstanceId(string instanceId, string version, string documentTitle, string expectedDocTitle)
    {
        var target = NavisHelper.McpServer.Tools.NavisworksToolBase.CreateTarget(instanceId, version, documentTitle);
        Assert.NotNull(target);
        Assert.Equal(string.Empty, target!.InstanceId);
        Assert.Equal(expectedDocTitle, target.DocumentTitle);
    }

    [Theory]
    [InlineData("doc:")]
    [InlineData("doc:   ")]
    [InlineData("title:")]
    [InlineData("TITLE:  ")]
    public void CreateTarget_RejectsEmptyDocOrTitlePrefix(string instanceId)
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            NavisHelper.McpServer.Tools.NavisworksToolBase.CreateTarget(instanceId, string.Empty, string.Empty));
        Assert.Contains(ErrorCodes.SchemaViolation, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReliabilityGuards_AreWiredInPluginAndBridgeSources()
    {
        var services = Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services");
        var sectionCapture = File.ReadAllText(Path.Combine(services, "SectionBoxCaptureService.cs"));
        Assert.Contains("ErrorCodes.SectionBoxNotEnabled", sectionCapture, StringComparison.Ordinal);
        Assert.Contains("Enabled = false", sectionCapture, StringComparison.Ordinal);

        var appearance = File.ReadAllText(Path.Combine(services, "ItemAppearanceService.cs"));
        Assert.Contains("out reason", appearance, StringComparison.Ordinal);
        Assert.Contains("useSelection=true", appearance, StringComparison.Ordinal);

        var measure = File.ReadAllText(Path.Combine(services, "MeasureMinDistanceService.cs"));
        Assert.Contains("MaxGeometryDescendantsPerSide", measure, StringComparison.Ordinal);

        var bridge = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper.McpServer", "Services", "HostBridgeClient.Commands.cs"));
        Assert.Contains("HostCommandNames.AppearanceProfileApply, request, cancellationToken, target, 300000", bridge, StringComparison.Ordinal);
        Assert.Contains("HostCommandNames.ClashListResults, request, cancellationToken, target, 180000", bridge, StringComparison.Ordinal);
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
