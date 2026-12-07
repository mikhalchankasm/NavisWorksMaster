using System.Text.Json.Nodes;

namespace NavisHelper.McpConfigurator;

internal static class OpenCodeConfig
{
    internal static JsonObject? NativeServers(JsonObject mcp) =>
        mcp["servers"] is JsonObject servers && !IsDirectServer(servers) ? servers : null;

    private static bool IsDirectServer(JsonObject candidate) =>
        ServerType(candidate) is "local" or "remote" || candidate["command"] is JsonArray ||
        candidate["url"] is JsonValue url && url.TryGetValue<string>(out _) ||
        candidate["enabled"] is JsonValue enabled && enabled.TryGetValue<bool>(out _);

    internal static JsonObject? Entries(JsonObject root, bool forMutation = false)
    {
        if (root["mcp"] is not JsonObject mcp) return null;
        var native = NativeServers(mcp);
        if (native?.ContainsKey("navishelper") == true &&
            (forMutation || IsUsableNativeServer(native["navishelper"])))
            return native;

        return mcp.ContainsKey("navishelper") ? mcp : native ?? mcp;
    }

    internal static JsonObject? Server(JsonObject root) =>
        Entries(root)?["navishelper"] as JsonObject;

    private static string? ServerType(JsonObject server) =>
        server["type"] is JsonValue value && value.TryGetValue<string>(out var name) ? name : null;

    internal static bool IsUsableNativeServer(JsonNode? candidate) =>
        candidate is JsonObject server &&
        (!server.ContainsKey("disabled") || server["disabled"] is JsonValue disabled && disabled.TryGetValue<bool>(out _)) &&
        (ServerType(server) switch
        {
            "local" => server["command"] is JsonArray command && command.Count > 0 &&
                command[0] is JsonValue executable && executable.TryGetValue<string>(out var program) &&
                !string.IsNullOrWhiteSpace(program) &&
                command.All(arg => arg is JsonValue part && part.TryGetValue<string>(out _)),
            "remote" => server["url"] is JsonValue url && url.TryGetValue<string>(out _),
            _ => false,
        });
}
