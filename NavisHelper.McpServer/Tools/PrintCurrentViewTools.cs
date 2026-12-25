using System.ComponentModel;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class PrintCurrentViewTools : NavisworksToolBase
{
    public PrintCurrentViewTools(NavisworksToolContext context) : base(context) { }

    [McpServerTool]
    [Description("Previews or submits the current view to an exact installed printer. Protected; dry-run by default. " +
        "Returns submission state only, never printed pages. Never retry an unknown outcome.")]
    [ToolCapabilities(ToolEffects.Host, RequiresHost = true, RequiresDocument = true)]
    public Task<PrintCurrentViewResponse> PrintCurrentView(
        [Description("Exact installed printer name; no default or partial matching.")] string printerName,
        [Description("Required explicit Navisworks instance ID; no document aliases or automatic selection.")] string instanceId,
        [Description("False previews; true submits once with matching confirmedPrinterName.")] bool apply = false,
        [Description("Explicit confirmation: repeat the exact printerName when apply=true.")] string confirmedPrinterName = "",
        CancellationToken cancellationToken = default)
    {
        return _hostBridgeClient.PrintCurrentViewAsync(new PrintCurrentViewRequest
        {
            PrinterName = printerName, Apply = apply, ConfirmedPrinterName = confirmedPrinterName,
        }, cancellationToken, new HostTargetOptions { InstanceId = instanceId });
    }
}
