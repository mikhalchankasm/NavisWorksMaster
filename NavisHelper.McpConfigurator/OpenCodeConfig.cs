using System.Text.Json.Nodes;

namespace NavisHelper.McpConfigurator;

internal static class OpenCodeConfig
{
    internal static JsonObject? NativeServers(JsonObject mcp) =>
        mcp["servers"] is JsonObject servers && ServerType(servers) is not ("local" or "remote") ? servers : null;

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

    private static bool IsUsableNativeServer(JsonNode? candidate) =>
        candidate is JsonObject server &&
        (!server.ContainsKey("disabled") || server["disabled"] is JsonValue disabled && disabled.TryGetValue<bool>(out _)) &&
        (ServerType(server) switch
        {
            "local" => server["command"] is JsonArray command &&
                command.All(arg => arg is JsonValue part && part.TryGetValue<string>(out _)),
            "remote" => server["url"] is JsonValue url && url.TryGetValue<string>(out _),
            _ => false,
        });
}
