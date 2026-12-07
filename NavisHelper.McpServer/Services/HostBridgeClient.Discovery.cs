using System.Text.Json;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.McpServer.Services;

internal sealed partial class HostBridgeClient
{
    private HostResolutionResult ResolveTargetHostWithRecovery(HostTargetOptions target, bool allowAutoRebind)
    {
        var directory = ResolveInstancesDirectory();
        Directory.CreateDirectory(directory);

        var records = InstanceDiscoveryStore.LoadAliveRecords(directory, JsonOptions, _probeHostProcess);
        RememberHostDocuments(records);

        var rememberedDocumentIdentity = string.Empty;
        if (target != null && !string.IsNullOrWhiteSpace(target.InstanceId))
            _knownInstanceDocuments.TryGetValue(target.InstanceId.Trim(), out rememberedDocumentIdentity);

        var configuredInstanceId = Environment.GetEnvironmentVariable("NAVISHELPER_INSTANCE_ID");
        var configuredDocumentTitle = Environment.GetEnvironmentVariable("NAVISHELPER_DOCUMENT_TITLE");
        return HostTargetResolver.ResolveWithRecovery(
            records,
            target,
            configuredInstanceId,
            JsonOptions,
            allowAutoRebind,
            rememberedDocumentIdentity,
            configuredDocumentTitle);
    }

    private void RememberHostDocuments(IEnumerable<InstanceDiscoveryRecord> records)
    {
        if (records == null)
            return;

        foreach (var record in records)
        {
            if (record == null || string.IsNullOrWhiteSpace(record.InstanceId))
                continue;

            var documentIdentity = HostTargetResolver.DocumentIdentity(record);
            if (!string.IsNullOrWhiteSpace(documentIdentity))
            {
                _knownInstanceDocuments[record.InstanceId.Trim()] = documentIdentity;
            }
        }
    }

    private static string GetInstancesDirectory()
    {
        var configuredDirectory = Environment.GetEnvironmentVariable("NAVISHELPER_INSTANCES_DIR");
        if (!string.IsNullOrWhiteSpace(configuredDirectory))
            return configuredDirectory;

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NavisHelper",
            "Mcp",
            "instances");
    }

    private static string GetRequiredString(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var property) || property.ValueKind == JsonValueKind.Null)
            throw new HostCallException(ErrorCodes.SchemaViolation, "Missing " + propertyName + ".");

        return property.GetString() ?? string.Empty;
    }

    private static string GetOptionalString(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var property) || property.ValueKind == JsonValueKind.Null)
            return null;

        return property.GetString();
    }

    private static void ValidateResponseProtocolVersion(JsonElement root)
    {
        var protocolVersion = GetOptionalString(root, "protocol_version");
        if (string.IsNullOrWhiteSpace(protocolVersion))
            return;

        if (!string.Equals(protocolVersion, ProtocolConstants.CurrentProtocolVersion, StringComparison.Ordinal))
        {
            throw new HostCallException(
                ErrorCodes.SchemaViolation,
                "protocol_version mismatch. Host sent " + protocolVersion + ", MCP server expects " + ProtocolConstants.CurrentProtocolVersion + ".");
        }
    }

    private string ResolveInstancesDirectory() =>
        string.IsNullOrWhiteSpace(_instancesDirectory) ? GetInstancesDirectory() : _instancesDirectory;

    private void TryDeleteStaleRecord(InstanceDiscoveryRecord record)
    {
        InstanceDiscoveryStore.TryDeleteIfStale(record, ResolveInstancesDirectory(), _probeHostProcess);
    }

}
