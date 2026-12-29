using System.Collections;
using System.Reflection;
using System.Text.Json;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Tools;

namespace NavisHelper.McpServer.Services;

internal sealed class HostTargetOptions
{
    public string InstanceId { get; set; } = string.Empty;
    public string NavisworksVersion { get; set; } = string.Empty;
    public string DocumentTitle { get; set; } = string.Empty;

    public bool HasExplicitTarget =>
        !string.IsNullOrWhiteSpace(InstanceId) ||
        !string.IsNullOrWhiteSpace(NavisworksVersion) ||
        !string.IsNullOrWhiteSpace(DocumentTitle);
}

internal sealed class HostResolutionResult
{
    public InstanceDiscoveryRecord Record { get; set; }
    public string AutoReboundFromInstanceId { get; set; } = string.Empty;
    public string AutoRebindWarning { get; set; } = string.Empty;
}

internal static class HostTargetResolver
{
    private const string StartHint = "Call start_navisworks, or open Navisworks with the NavisHelper plugin.";

    internal const string NoHostMessage = "No Navisworks MCP host is running. " + StartHint;

    private static readonly Lazy<HashSet<string>> EffectFreeToolNames = new(() =>
        McpReadOnlyMode.RegisteredToolMethods()
            .Where(method => method.GetCustomAttribute<ToolCapabilitiesAttribute>(inherit: false)?.Effects == ToolEffects.None)
            .Select(McpReadOnlyMode.ToolName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase));

    internal static InstanceDiscoveryRecord Resolve(
        IReadOnlyList<InstanceDiscoveryRecord> records,
        HostTargetOptions target,
        string configuredInstanceId,
        JsonSerializerOptions jsonOptions)
    {
        return ResolveWithRecovery(records, target, configuredInstanceId, jsonOptions, false, string.Empty).Record;
    }

    internal static HostResolutionResult ResolveWithRecovery(
        IReadOnlyList<InstanceDiscoveryRecord> records,
        HostTargetOptions target,
        string configuredInstanceId,
        JsonSerializerOptions jsonOptions,
        bool allowAutoRebind,
        string rememberedDocumentTitle,
        string configuredDocumentTitle = "")
    {
        var availableRecords = records ?? Array.Empty<InstanceDiscoveryRecord>();

        if (target != null && !string.IsNullOrWhiteSpace(target.InstanceId))
        {
            var strictEnvPin = !string.IsNullOrWhiteSpace(configuredInstanceId);
            return ResolveByInstanceId(
                availableRecords,
                target.InstanceId,
                jsonOptions,
                allowAutoRebind && !strictEnvPin,
                rememberedDocumentTitle);
        }

        if (target != null && !string.IsNullOrWhiteSpace(target.DocumentTitle))
        {
            return new HostResolutionResult
            {
                Record = ResolveByDocumentTitle(availableRecords, target.DocumentTitle, target.NavisworksVersion, jsonOptions),
            };
        }

        if (target != null && !string.IsNullOrWhiteSpace(target.NavisworksVersion))
            return new HostResolutionResult { Record = ResolveByVersion(availableRecords, target.NavisworksVersion, jsonOptions) };

        if (!string.IsNullOrWhiteSpace(configuredInstanceId))
            return ResolveByInstanceId(availableRecords, configuredInstanceId, jsonOptions, false, string.Empty);

        if (!string.IsNullOrWhiteSpace(configuredDocumentTitle))
        {
            return new HostResolutionResult
            {
                Record = ResolveByDocumentTitle(availableRecords, configuredDocumentTitle, string.Empty, jsonOptions),
            };
        }

        if (availableRecords.Count == 0)
            throw new HostCallException(ErrorCodes.InstanceNotFound, NoHostMessage);

        if (availableRecords.Count == 1)
            return new HostResolutionResult { Record = availableRecords[0] };

        throw new HostCallException(ErrorCodes.MultipleHostsDetected, SerializeHostDetails(availableRecords, jsonOptions));
    }

    internal static bool IsSafeReadOnlyRebindCommand(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return false;
        if (HostRequestPolicy.IsOperationStatusPollCommand(command))
            return false;
        return EffectFreeToolNames.Value.Contains(command.Trim());
    }

    internal static string DocumentIdentity(InstanceDiscoveryRecord record)
    {
        return !string.IsNullOrWhiteSpace(record.DocumentPath)
            ? record.DocumentPath.Trim()
            : (record.DocumentTitle ?? string.Empty).Trim();
    }

    internal static bool PayloadCarriesRuntimeHandle(object payload)
    {
        if (payload == null)
            return false;

        foreach (var property in payload.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0)
                continue;

            var name = property.Name;
            var isHandleProperty =
                name.IndexOf("Handle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                string.Equals(name, "OperationId", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "RequestId", StringComparison.OrdinalIgnoreCase);
            if (!isHandleProperty)
                continue;

            var value = property.GetValue(payload);
            if (value == null)
                continue;

            if (value is string text)
            {
                if (!string.IsNullOrWhiteSpace(text))
                    return true;
                continue;
            }

            if (value is IEnumerable enumerable)
            {
                foreach (var item in enumerable)
                {
                    if (item is string itemText)
                    {
                        if (!string.IsNullOrWhiteSpace(itemText))
                            return true;
                    }
                    else if (item != null)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    internal static void TryAppendWarning(object response, string warning)
    {
        if (response == null || string.IsNullOrWhiteSpace(warning))
            return;

        var property = response.GetType().GetProperty("Warnings", BindingFlags.Public | BindingFlags.Instance);
        if (property == null || !property.CanRead)
            return;

        var list = property.GetValue(response) as IList<string>;
        if (list == null && property.CanWrite && property.PropertyType == typeof(List<string>))
        {
            var created = new List<string>();
            property.SetValue(response, created);
            list = created;
        }

        if (list != null && !list.Contains(warning))
            list.Add(warning);
    }

    private static HostResolutionResult ResolveByInstanceId(
        IReadOnlyList<InstanceDiscoveryRecord> records,
        string instanceId,
        JsonSerializerOptions jsonOptions,
        bool allowAutoRebind,
        string rememberedDocumentTitle)
    {
        var configured = records.FirstOrDefault(record =>
            string.Equals(record.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase));
        if (configured != null)
            return new HostResolutionResult { Record = configured };

        if (allowAutoRebind &&
            records.Count == 1 &&
            !string.IsNullOrWhiteSpace(rememberedDocumentTitle) &&
            string.Equals(DocumentIdentity(records[0]), rememberedDocumentTitle.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            var rebound = records[0];
            var documentName = string.IsNullOrWhiteSpace(rebound.DocumentTitle)
                ? DocumentIdentity(rebound)
                : rebound.DocumentTitle.Trim();
            return new HostResolutionResult
            {
                Record = rebound,
                AutoReboundFromInstanceId = instanceId,
                AutoRebindWarning =
                    "Stale instanceId '" + instanceId + "' was auto-rebound to running host '" + rebound.InstanceId +
                    "' (same document '" + documentName + "'). Update instanceId for mutating or handle-based calls.",
            };
        }

        throw new HostCallException(ErrorCodes.InstanceNotFound, FormatInstanceNotFoundMessage(instanceId, records, jsonOptions));
    }

    private static InstanceDiscoveryRecord ResolveByDocumentTitle(
        IReadOnlyList<InstanceDiscoveryRecord> records,
        string documentTitle,
        string navisworksVersion,
        JsonSerializerOptions jsonOptions)
    {
        var needle = documentTitle.Trim();
        var matchingRecords = records
            .Where(record =>
                !string.IsNullOrWhiteSpace(record.DocumentTitle) &&
                record.DocumentTitle.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0 &&
                (string.IsNullOrWhiteSpace(navisworksVersion) ||
                 string.Equals(record.NavisworksVersion, navisworksVersion, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (matchingRecords.Count == 1)
            return matchingRecords[0];

        if (matchingRecords.Count > 1)
            throw new HostCallException(ErrorCodes.MultipleHostsDetected, SerializeHostDetails(matchingRecords, jsonOptions));

        var message = "No Navisworks MCP host is running with documentTitle containing '" + needle + "'" +
                      (string.IsNullOrWhiteSpace(navisworksVersion) ? "." : " (version " + navisworksVersion + ").");
        message += records.Count > 0 ? " Running host(s): " + SerializeAliveHostHints(records, jsonOptions) : " " + StartHint;
        throw new HostCallException(ErrorCodes.InstanceNotFound, message);
    }

    private static InstanceDiscoveryRecord ResolveByVersion(IReadOnlyList<InstanceDiscoveryRecord> records, string navisworksVersion, JsonSerializerOptions jsonOptions)
    {
        var matchingRecords = records
            .Where(record => string.Equals(record.NavisworksVersion, navisworksVersion, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matchingRecords.Count == 1)
            return matchingRecords[0];

        if (matchingRecords.Count > 1)
            throw new HostCallException(ErrorCodes.MultipleHostsDetected, SerializeHostDetails(matchingRecords, jsonOptions));

        var message = "No Navisworks MCP host is running for version " + navisworksVersion + ".";
        message += records.Count > 0 ? " Running host(s): " + SerializeAliveHostHints(records, jsonOptions) : " " + StartHint;
        throw new HostCallException(ErrorCodes.InstanceNotFound, message);
    }

    private static string FormatInstanceNotFoundMessage(string instanceId, IReadOnlyList<InstanceDiscoveryRecord> records, JsonSerializerOptions jsonOptions)
    {
        var message = "Navisworks host instance was not found: " + instanceId;
        if (records == null || records.Count == 0)
            return message + ". No running Navisworks MCP hosts were detected. " + StartHint;

        return message + ". Running host(s): " + SerializeAliveHostHints(records, jsonOptions);
    }

    private static string SerializeAliveHostHints(IEnumerable<InstanceDiscoveryRecord> records, JsonSerializerOptions jsonOptions)
    {
        var hints = records.Select(record => new
        {
            instance_id = record.InstanceId,
            pid = record.Pid,
            navisworks_version = record.NavisworksVersion,
            document_title = record.DocumentTitle,
        });

        return JsonSerializer.Serialize(hints, jsonOptions);
    }

    private static string SerializeHostDetails(IEnumerable<InstanceDiscoveryRecord> records, JsonSerializerOptions jsonOptions)
    {
        var details = records.Select(record => new
        {
            instance_id = record.InstanceId,
            pid = record.Pid,
            navisworks_version = record.NavisworksVersion,
            document_title = record.DocumentTitle,
            process_started_at_utc = record.ProcessStartedAtUtc,
            plugin_version = record.PluginVersion,
            plugin_assembly_path = record.PluginAssemblyPath,
            plugin_assembly_last_write_utc = record.PluginAssemblyLastWriteUtc,
            plugin_assembly_length = record.PluginAssemblyLength,
            host_log_file_path = record.HostLogFilePath,
        });

        return JsonSerializer.Serialize(details, jsonOptions);
    }
}
