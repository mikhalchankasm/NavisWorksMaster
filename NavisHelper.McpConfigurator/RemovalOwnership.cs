using System.Collections;
using System.Text.Json.Nodes;

namespace NavisHelper.McpConfigurator;

internal static class RemovalOwnership
{
    internal static bool IsOwned(string client, string configPath, string root)
    {
        try { return IsOwnedDocument(client, ReadDocument(client, configPath), root); }
        catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException)) { return false; }
    }

    internal static object ReadDocument(string client, string configPath) => client switch
    {
        "codex" => CodexTomlConfig.ReadFile(configPath),
        "deepseek" => Program.ReadClientText(configPath),
        _ => Program.ReadJsonObject(configPath)
    };

    internal static bool IsOwnedDocument(string client, object document, string root)
    {
        try
        {
            object? command;
            IEnumerable<string?> arguments;
            if (client == "codex")
            {
                var server = CodexTomlConfig.ReadServer((string)document);
                if (server != null && Program.HasRemoteTransport(
                    key => server.TryGetValue(key, out var field) ? field : null, "stdio"))
                    return false;
                command = server != null && server.TryGetValue("command", out var value) ? value : null;
                arguments = server != null && server.TryGetValue("args", out var args) && args is IEnumerable items && args is not string
                    ? items.Cast<object?>().Select(item => item as string) : [];
            }
            else if (client == "deepseek")
            {
                var text = (string)document;
                if (Program.HasRemoteTransport(
                    key => DeepSeekPatchConfig.ReadField(text, key == "type" ? "transport" : key), "stdio"))
                    return false;
                command = DeepSeekPatchConfig.ReadCommand(text);
                arguments = DeepSeekPatchConfig.ReadArguments(text);
            }
            else
            {
                var json = (JsonObject)document;
                var server = client switch
                {
                    "opencode" => OpenCodeConfig.Server(json),
                    "zcode" => json["mcp"]?["servers"]?["navishelper"],
                    _ => json["mcpServers"]?["navishelper"]
                };
                if (Program.HasRemoteTransport(Program.JsonField(server as JsonObject), client == "opencode" ? "local" : "stdio"))
                    return false;
                var parts = server?["command"] as JsonArray;
                command = (parts == null ? server?["command"] : parts.FirstOrDefault())?.GetValue<string>();
                var args = parts == null ? server?["args"] as JsonArray : parts;
                arguments = (args?.Skip(parts == null ? 0 : 1) ?? [])
                    .Select(item => item is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : null);
            }
            if (command is not string path || string.IsNullOrWhiteSpace(path)) return false;
            if (Path.GetFileName(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(path).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            {
                using var launchArgs = arguments.GetEnumerator();
                var argument = launchArgs.MoveNext() ? launchArgs.Current : null;
                if (argument == "exec") argument = launchArgs.MoveNext() ? launchArgs.Current : null;
                while (argument is "--runtimeconfig" or "--depsfile" or "--additionalprobingpath" or
                    "--additional-deps" or "--fx-version" or "--roll-forward")
                {
                    if (!launchArgs.MoveNext() || launchArgs.Current == null) return false;
                    argument = launchArgs.MoveNext() ? launchArgs.Current : null;
                }
                path = argument != null && argument.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? argument : "";
            }
            path = StripExtendedPrefix(path);
            root = StripExtendedPrefix(root);
            if (!Path.IsPathFullyQualified(path) || string.IsNullOrWhiteSpace(root)) return false;
            var prefix = Path.GetFullPath(root);
            if (!Path.EndsInDirectorySeparator(prefix)) prefix += Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException))
        {
            return false; // Unreadable or unsupported bindings do not establish ownership.
        }
    }

    private static string StripExtendedPrefix(string path) =>
        path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + path[8..] :
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
}
