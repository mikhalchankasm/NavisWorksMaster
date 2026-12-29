using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;
using NavisHelper.McpServer.Resources;
using NavisHelper.McpServer.Prompts;
using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;

var readOnlyMode = new McpReadOnlyMode(
    McpReadOnlyMode.Parse(args, Environment.GetEnvironmentVariable(McpReadOnlyMode.EnvironmentVariableName), out var hostArguments),
    McpReadOnlyMode.RegisteredToolMethods());
var builder = Host.CreateApplicationBuilder(hostArguments);

McpServerLogging.Configure(builder.Logging);

builder.Services.AddSingleton<McpCallLogger>();
builder.Services.AddSingleton(readOnlyMode);
builder.Services.AddSingleton<HostBridgeClient>();
builder.Services.AddSingleton<NavisworksRecentFilesService>();
builder.Services.AddSingleton<NavisworksLaunchService>();
builder.Services.AddSingleton<DatasmithExportJobService>();
builder.Services.AddSingleton<HostBackgroundJobStore>();
builder.Services.AddSingleton<McpTaskTimerService>();
builder.Services.AddSingleton<ScenarioLibraryService>();
builder.Services.AddSingleton<NavisworksToolContext>();
builder.Services
    .AddMcpServer(options => options.ServerInstructions = McpServerInstructions.Text)
    .WithMessageFilters(filters => filters.AddIncomingFilter(McpClientIdentityFilter.Create))
    .WithRequestFilters(filters =>
    {
        filters.AddListToolsFilter(readOnlyMode.FilterList);
        filters.AddCallToolFilter(readOnlyMode.FilterCall);
        filters.AddCallToolFilter(McpToolArgumentValidationFilter.Create);
        filters.AddCallToolFilter(McpToolTimingFilter.Create);
    })
    .WithStdioServerTransport()
    .WithResources<McpToolCatalogResources>()
    .WithPrompts<NavisworksWorkflowPrompts>()
    .WithTools<NavisworksDocumentTools>()
    .WithTools<NavisworksSaveJobTools>()
    .WithTools<NavisworksFbxLevelExportTools>()
    .WithTools<NativeActionTools>()
    .WithTools<NavisworksHostTools>()
    .WithTools<NavisworksMarkupTools>()
    .WithTools<NavisworksMatchHandleTools>()
    .WithTools<NavisworksModelTools>()
    .WithTools<NavisworksFindItemsJobTools>()
    .WithTools<NavisworksSelectionSetTools>()
    .WithTools<CompareItemsTools>()
    .WithTools<NavisworksPathSelectionTools>()
    .WithTools<ItemHyperlinksTools>()
    .WithTools<NavisworksSelectionTools>()
    .WithTools<TransformItemsTools>()
    .WithTools<PrintCurrentViewTools>()
    .WithTools<TimelinerTools>()
    .WithTools<QuantificationTools>()
    .WithTools<AnimatorTools>()
    .WithTools<AnimatorPathTools>()
    .WithTools<NavisworksSubtreeDumpTools>()
    .WithTools<NavisworksViewNavigationTools>()
    .WithTools<NavisworksViewpointCameraTools>()
    .WithTools<NavisworksViewDisplaySettingsTools>()
    .WithTools<NavisworksViewpointTools>()
    .WithTools<NavisworksVisibilityTools>()
    .WithTools<NavisworksWorldMarkerTools>()
    .WithTools<NavisworksSectionBoxTools>()
    .WithTools<NavisworksSectionPlanesTools>()
    .WithTools<NavisworksSectionBoxWriteTools>()
    .WithTools<NavisworksItemViewpointTools>()
    .WithTools<NavisworksViewpointBatchTools>()
    .WithTools<NavisworksViewpointAnimationTools>()
    .WithTools<NavisworksViewpointAnimationExportTools>()
    .WithTools<NavisworksStartupTools>()
    .WithTools<NavisworksDatasmithExportTools>()
    .WithTools<NavisworksBackgroundJobTools>()
    .WithTools<NavisworksSelectionReportTools>()
    .WithTools<NavisworksSubtreeBoundingBoxTools>()
    .WithTools<NavisworksModelColorSchemeTools>()
    .WithTools<NavisworksAppearanceProfileTools>()
    .WithTools<NavisworksTextureMappingTools>()
    .WithTools<NavisworksItemAppearanceTools>()
    .WithTools<NavisworksSetAppearanceTools>()
    .WithTools<NavisworksCustomPropertiesTools>()
    .WithTools<NavisworksDuplicateGeometryTools>()
    .WithTools<MeasurePointsTools>()
    .WithTools<NavisworksMeasureTools>()
    .WithTools<NavisworksScenarioWorkflowTools>()
    .WithTools<NavisworksClashListingTools>()
    .WithTools<NavisworksClashResultTools>()
    .WithTools<NavisworksClashRuleGroupingTools>()
    .WithTools<NavisworksClashGroupRenameTools>()
    .WithTools<NavisworksClashZoneTools>()
    .WithTools<NavisworksClashTestTools>()
    .WithTools<NavisworksClashReportTools>()
    .WithTools<NavisworksClashIsolationTools>()
    .WithTools<NavisworksClashRootMatrixTools>()
    .WithTools<NavisworksClashSetTools>()
    .WithTools<NavisworksClashOneVsRestTools>()
    .WithTools<NavisworksClashTransferTools>()
    .WithTools<NavisworksTransferTools>()
    .WithTools<NavisworksScenarioTools>();

var host = builder.Build();
var resolvedTools = host.Services.GetServices<McpServerTool>().ToList();
readOnlyMode.VerifyRegisteredTools(resolvedTools);
McpToolAnnotations.Apply(resolvedTools);
var normalization = McpToolSchemaCompatibility.Normalize(resolvedTools);
McpToolSchemaCompaction.Apply(resolvedTools);
McpToolArgumentValidationFilter.Initialize(resolvedTools);
var loggerFactory = host.Services.GetRequiredService<ILoggerFactory>();
loggerFactory
    .CreateLogger("McpToolSchemaCompatibility")
    .LogInformation(
        "Normalized {RewriteCount} JSON Schema nodes across {ToolCount} MCP tools.",
        normalization.RewriteCount,
        normalization.ToolCount);

var toolCollection = host.Services.GetRequiredService<IOptions<McpServerOptions>>().Value.ToolCollection
    ?? throw new InvalidOperationException("MCP server options do not expose a tool collection.");
var profileLogger = loggerFactory.CreateLogger("McpToolProfile");
var profile = McpToolProfile.Resolve(
    McpToolProfile.ReadSpec(args),
    toolCollection.Select(tool => tool.ProtocolTool?.Name).Where(name => !string.IsNullOrEmpty(name)));
if (profile.IsFullSurface)
{
    profileLogger.LogInformation(
        "Advertising the full surface of {ToolCount} MCP tools. Narrow it with {Variable} or {Prefix}<sets> to cut the per-request manifest.",
        toolCollection.Count,
        McpToolProfile.EnvironmentVariableName,
        McpToolProfile.CommandLinePrefix);
}
else
{
    var advertisedBefore = toolCollection.Count;
    var removed = McpToolProfile.Apply(toolCollection, profile);
    profileLogger.LogInformation(
        "Tool profile '{Profile}' advertises {Advertised} of {Total} MCP tools; {Removed} withheld.",
        profile.Description,
        toolCollection.Count,
        advertisedBefore,
        removed.Count);
}

await host.RunAsync();
