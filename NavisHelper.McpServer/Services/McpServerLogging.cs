using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;

namespace NavisHelper.McpServer.Services;

internal static class McpServerLogging
{
    internal static void Configure(ILoggingBuilder logging)
    {
        logging.ClearProviders();
        // Explicit Logging:LogLevel rules still override this default.
        logging.SetMinimumLevel(LogLevel.Warning);
        logging.AddConsole(options =>
        {
            options.LogToStandardErrorThreshold = LogLevel.Trace;
            // Some stdio clients never drain stderr. Do not block the RPC thread
            // behind the console writer even with verbose diagnostics enabled.
            options.QueueFullMode = ConsoleLoggerQueueFullMode.DropWrite;
        });
    }
}
