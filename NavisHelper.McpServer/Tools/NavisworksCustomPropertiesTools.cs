#nullable enable
using System.ComponentModel;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class NavisworksCustomPropertiesTools : NavisworksToolBase
{
    public NavisworksCustomPropertiesTools(NavisworksToolContext context) : base(context) { }

    [McpServerTool]
    [Description("Sets custom text properties by exact item key and tab/property display names. " +
        "Preview by default; apply=true writes. Inspect partial failures and read-back counters before treating a call as successful.")]
    [ToolCapabilities(ToolEffects.Document, RequiresHost = true, RequiresDocument = true)]
    public Task<CustomPropertiesSetResponse> CustomPropertiesSet(
        [Description("1-10000 rows with required text key, tab, property and value. " +
            "Key/tab/property must be nonblank; value may be empty. Text and leading zeros are preserved.")] List<CustomPropertiesInputRow> rows,
        [Description("Exact key category display name; supply with keyProperty, or omit both to match item.DisplayName.")] string keyCategory = "",
        [Description("Exact key property display name; keys match its text value exactly, without numeric conversion.")] string keyProperty = "",
        [Description("False previews without changing the document; true applies valid changes. Default false.")] bool apply = false,
        [Description("Optional explicit Navisworks host instance_id.")] string instanceId = "",
        [Description("Optional Navisworks version, when exactly one host of that version is running.")] string navisworksVersion = "",
        CancellationToken cancellationToken = default) =>
        _hostBridgeClient.CustomPropertiesSetAsync(CreateRequest(rows, keyCategory, keyProperty, apply),
            cancellationToken, CreateTarget(instanceId, navisworksVersion));

    internal static CustomPropertiesSetRequest CreateRequest(
        List<CustomPropertiesInputRow> rows, string keyCategory, string keyProperty, bool apply)
    {
        if (rows == null || rows.Count < 1 || rows.Count > 10000)
            throw Invalid("rows must contain 1-10000 objects.");
        var hasCategory = !string.IsNullOrEmpty(keyCategory);
        var hasProperty = !string.IsNullOrEmpty(keyProperty);
        if (hasCategory != hasProperty || (hasCategory &&
            (string.IsNullOrWhiteSpace(keyCategory) || string.IsNullOrWhiteSpace(keyProperty))))
            throw Invalid("keyCategory and keyProperty must both be nonblank display names, or both omitted.");
        var request = new CustomPropertiesSetRequest
        {
            Rows = new List<CustomPropertiesSetRow>(rows.Count),
            KeyCategory = hasCategory ? keyCategory : null,
            KeyProperty = hasProperty ? keyProperty : null,
            Apply = apply,
        };
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            if (row == null || string.IsNullOrWhiteSpace(row.Key) || string.IsNullOrWhiteSpace(row.Tab) ||
                string.IsNullOrWhiteSpace(row.Property) || row.Value == null)
                throw Invalid($"rows[{index}] requires nonblank text key, tab, property and a text value (empty allowed).");
            request.Rows.Add(new CustomPropertiesSetRow
            { Key = row.Key, Tab = row.Tab, Property = row.Property, Value = row.Value });
        }
        return request;
    }

    private static HostCallException Invalid(string message) => new(ErrorCodes.SchemaViolation, message);
}

// MCP input is separate from the host DTO: missing text must never become a DTO's default empty value.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class CustomPropertiesInputRow
{
    [JsonPropertyName("key")]
    public required string Key { get; set; }

    [JsonPropertyName("tab")]
    public required string Tab { get; set; }

    [JsonPropertyName("property")]
    public required string Property { get; set; }

    [JsonPropertyName("value")]
    public required string Value { get; set; }
}
