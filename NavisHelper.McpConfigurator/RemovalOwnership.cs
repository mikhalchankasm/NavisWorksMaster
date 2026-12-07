using System.Collections;
using System.Text.Json.Nodes;

namespace NavisHelper.McpConfigurator;

internal static class RemovalOwnership
{
    internal static bool IsOwned(string client, string configPath, string root)
    {
        try
        {
            object? command;
            string? argument;
            if (client == "codex")
            {
                var server = CodexTomlConfig.ReadServer(CodexTomlConfig.ReadFile(configPath));
                command = server != null && server.TryGetValue("command", out var value) ? value : null;
                argument = server != null && server.TryGetValue("args", out var args) && args is IEnumerable items && args is not string
                    ? items.Cast<object?>().FirstOrDefault() as string : null;
            }
            else if (client == "deepseek")
            {
                var text = File.ReadAllText(configPath);
                command = DeepSeekPatchConfig.ReadCommand(text);
                argument = DeepSeekPatchConfig.ReadFirstArgument(text);
            }
            else
            {
                var json = Program.ReadJsonObject(configPath);
                var server = client switch
                {
                    "opencode" => json["mcp"]?["navishelper"],
                    "zcode" => json["mcp"]?["servers"]?["navishelper"],
                    _ => json["mcpServers"]?["navishelper"]
                };
                var parts = server?["command"] as JsonArray;
                command = (parts == null ? server?["command"] : parts.FirstOrDefault())?.GetValue<string>();
                var first = parts == null ? (server?["args"] as JsonArray)?.FirstOrDefault() : parts.Skip(1).FirstOrDefault();
                argument = first is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : null;
            }
            if (command is not string path || string.IsNullOrWhiteSpace(path)) return false;
            if (Path.GetFileName(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(path).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
                path = argument != null && argument.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? argument : "";
            if (!Path.IsPathFullyQualified(path) || string.IsNullOrWhiteSpace(root)) return false;
            var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException))
        {
            return false; // Unreadable or unsupported bindings do not establish ownership.
        }
    }
}
