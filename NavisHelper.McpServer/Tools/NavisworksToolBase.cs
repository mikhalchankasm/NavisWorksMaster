using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class NavisworksToolContext
{
    public NavisworksToolContext(
        HostBridgeClient hostBridgeClient,
        NavisworksRecentFilesService recentFilesService,
        NavisworksLaunchService launchService,
        McpTaskTimerService taskTimerService,
        ScenarioLibraryService scenarioLibraryService)
    {
        HostBridgeClient = hostBridgeClient;
        RecentFilesService = recentFilesService;
        LaunchService = launchService;
        TaskTimerService = taskTimerService;
        ScenarioLibraryService = scenarioLibraryService;
    }

    public HostBridgeClient HostBridgeClient { get; }
    public NavisworksRecentFilesService RecentFilesService { get; }
    public NavisworksLaunchService LaunchService { get; }
    public McpTaskTimerService TaskTimerService { get; }
    public ScenarioLibraryService ScenarioLibraryService { get; }
}

internal abstract class NavisworksToolBase
{
    protected readonly HostBridgeClient _hostBridgeClient;
    protected readonly NavisworksRecentFilesService _recentFilesService;
    protected readonly NavisworksLaunchService _launchService;
    protected readonly McpTaskTimerService _taskTimerService;
    protected readonly ScenarioLibraryService _scenarioLibraryService;

    protected NavisworksToolBase(NavisworksToolContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _hostBridgeClient = context.HostBridgeClient;
        _recentFilesService = context.RecentFilesService;
        _launchService = context.LaunchService;
        _taskTimerService = context.TaskTimerService;
        _scenarioLibraryService = context.ScenarioLibraryService;
    }

    protected static HostTargetOptions CreateTarget(
        string instanceId,
        string navisworksVersion)
    {
        return CreateTarget(instanceId, navisworksVersion, string.Empty);
    }

    internal static HostTargetOptions CreateTarget(
        string instanceId,
        string navisworksVersion,
        string documentTitle)
    {
        var effectiveInstanceId = (instanceId ?? string.Empty).Trim();
        var effectiveDocumentTitle = (documentTitle ?? string.Empty).Trim();

        if (string.IsNullOrEmpty(effectiveDocumentTitle) && !string.IsNullOrEmpty(effectiveInstanceId))
        {
            if (effectiveInstanceId.StartsWith("doc:", StringComparison.OrdinalIgnoreCase))
            {
                effectiveDocumentTitle = effectiveInstanceId.Substring(4).Trim();
                if (string.IsNullOrEmpty(effectiveDocumentTitle))
                    throw new InvalidOperationException(NavisHelper.Agent.Contracts.ErrorCodes.SchemaViolation + ": instanceId prefix 'doc:' requires a non-empty document title substring.");
                effectiveInstanceId = string.Empty;
            }
            else if (effectiveInstanceId.StartsWith("title:", StringComparison.OrdinalIgnoreCase))
            {
                effectiveDocumentTitle = effectiveInstanceId.Substring(6).Trim();
                if (string.IsNullOrEmpty(effectiveDocumentTitle))
                    throw new InvalidOperationException(NavisHelper.Agent.Contracts.ErrorCodes.SchemaViolation + ": instanceId prefix 'title:' requires a non-empty document title substring.");
                effectiveInstanceId = string.Empty;
            }
        }

        var target = new HostTargetOptions
        {
            InstanceId = effectiveInstanceId,
            NavisworksVersion = navisworksVersion ?? string.Empty,
            DocumentTitle = effectiveDocumentTitle,
        };

        return target.HasExplicitTarget ? target : null;
    }
}
