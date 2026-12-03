using System.Collections;
using System.Text;
using Tomlyn;
using Tomlyn.Model;
using Tomlyn.Parsing;
using Tomlyn.Syntax;

namespace NavisHelper.McpConfigurator;

internal static class CodexTomlConfig
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static string ReadFile(string path) => File.Exists(path)
        ? StrictUtf8.GetString(File.ReadAllBytes(path)) : string.Empty;

    internal static TomlTable? ReadServer(string text) => Server(Parse(Body(text)));

    internal static string Remove(string text)
    {
        var body = Body(text);
        var before = Parse(body);
        if (Server(before) == null)
            return text;

        var document = SyntaxParser.Parse(body);
        if (document.HasErrors || document.ToString() != body)
            throw UnsafeLayout();

        var removals = new List<(int Start, int End)>();
        CollectKeys(document.KeyValues, Array.Empty<string>(), removals);
        foreach (var table in document.Tables)
        {
            var path = KeyPath(table.Name ?? throw UnsafeLayout());
            if (IsOwned(path))
                CollectRange(table.OpenBracket, table.EndOfLineToken ?? table.CloseBracket, removals);
            CollectKeys(table.Items, path, removals);
        }

        var edited = new StringBuilder(body);
        foreach (var range in removals.OrderByDescending(range => range.Start))
            edited.Remove(range.Start, range.End - range.Start);
        var result = edited.ToString();
        var after = Parse(result);
        if (Server(after) != null)
            throw UnsafeLayout(); // Inline ancestor tables cannot be edited independently.
        RemoveServer(before);
        RemoveServer(after);
        if (!Equivalent(before, after))
            throw UnsafeLayout();
        return Prefix(text) + result;
    }

    internal static string Configure(string text, string command)
    {
        var body = Body(text);
        var before = Parse(body);
        var server = Server(before);
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        if (server != null)
        {
            if (server.ContainsKey("url") || (server.TryGetValue("type", out var t) && !Equals(t, "stdio")) ||
                (server.TryGetValue("args", out var existingArgs) && existingArgs is not TomlArray))
                throw UnsafeLayout();
            if (server.TryGetValue("command", out var curCmd) && Equals(curCmd, command) && server.ContainsKey("args"))
                return text;
            return UpdateExisting(text, body, newline, before, server, command);
        }

        var replacement = new TomlTable { ["command"] = command, ["args"] = new TomlArray() };
        var addition = "[mcp_servers.navishelper]" + newline +
            TomlSerializer.Serialize(replacement).Replace("\r\n", "\n").Replace("\n", newline);
        var separator = body.Length == 0 || body.EndsWith('\n') ? "" : newline;
        var created = text + separator + addition;
        VerifyConfigured(before, Parse(Body(created)), replacement);
        return created;
    }

    private static string UpdateExisting(
        string text, string body, string newline, TomlTable before, TomlTable server, string command)
    {
        var document = SyntaxParser.Parse(body);
        if (document.HasErrors || document.ToString() != body) throw UnsafeLayout();

        ValueSyntax? commandValue = null;
        TableSyntax? navisTable = null;
        InlineTableSyntax? navisInline = null;
        (KeyValueSyntax Item, string Prefix)? dottedAnchor = null;

        void Scan(SyntaxList<KeyValueSyntax> items, string[] parent, string dottedPrefix)
        {
            foreach (var item in items)
            {
                var path = parent.Concat(KeyPath(item.Key ?? throw UnsafeLayout())).ToArray();
                if (path is ["mcp_servers"] && item.Value is InlineTableSyntax) throw UnsafeLayout();
                if (!IsOwned(path)) continue;
                if (dottedPrefix.Length > 0) dottedAnchor = (item, dottedPrefix);
                if (path.Length == 2 && item.Value is InlineTableSyntax inline)
                {
                    navisInline = inline;
                    commandValue = inline.Items.Select(e => e.KeyValue)
                        .FirstOrDefault(kv => kv?.Key != null && KeyPath(kv.Key) is ["command"])?.Value ?? commandValue;
                }
                else if (path is ["mcp_servers", "navishelper", "command"]) commandValue = item.Value;
            }
        }

        Scan(document.KeyValues, Array.Empty<string>(), "mcp_servers.navishelper.");
        foreach (var table in document.Tables.OfType<TableSyntax>())
        {
            var path = KeyPath(table.Name ?? throw UnsafeLayout());
            if (path is ["mcp_servers", "navishelper"]) { navisTable = table; Scan(table.Items, path, string.Empty); }
            else if (path is ["mcp_servers"]) Scan(table.Items, path, "navishelper.");
        }

        var edits = new List<(int Start, int End, string Text)>();
        var needCmd = !server.TryGetValue("command", out var curCmd) || !Equals(curCmd, command);
        var serializedCmd = needCmd ? FormatTomlValue(command) : string.Empty;
        if (needCmd && commandValue != null)
            edits.Add((commandValue.Span.Offset, commandValue.Span.Offset + commandValue.Span.Length, serializedCmd));

        var missing = new List<string>();
        if (needCmd && commandValue == null) missing.Add("command = " + serializedCmd);
        if (!server.ContainsKey("args")) missing.Add("args = []");
        if (missing.Count > 0)
        {
            if (navisInline != null)
            {
                var joined = string.Join(", ", missing);
                var last = navisInline.Items.LastOrDefault();
                var anchor = last?.Comma ?? (SyntaxNode?)last?.KeyValue?.Value;
                var start = anchor != null ? anchor.Span.Offset + anchor.Span.Length : (navisInline.OpenBrace ?? throw UnsafeLayout()).Span.Offset + 1;
                var end = anchor != null ? start : (navisInline.CloseBrace ?? throw UnsafeLayout()).Span.Offset;
                edits.Add((start, end, anchor != null ? (last!.Comma != null ? " " : ", ") + joined : " " + joined + " "));
            }
            else if (navisTable != null || dottedAnchor != null)
            {
                var prefix = navisTable == null ? dottedAnchor!.Value.Prefix : string.Empty;
                var eol = navisTable == null ? dottedAnchor!.Value.Item.EndOfLineToken : navisTable.Items.LastOrDefault()?.EndOfLineToken ?? navisTable.EndOfLineToken;
                var pos = eol != null ? eol.Span.Offset + eol.Span.Length : body.Length;
                edits.Add((pos, pos, (eol == null ? newline : string.Empty) + string.Join(newline, missing.Select(e => prefix + e)) + newline));
            }
            else
            {
                var sep = body.Length == 0 || body.EndsWith('\n') ? "" : newline;
                edits.Add((body.Length, body.Length, sep + "[mcp_servers.navishelper]" + newline + string.Join(newline, missing) + newline));
            }
        }
        var edited = new StringBuilder(body);
        foreach (var edit in edits.OrderByDescending(e => e.Start).ThenByDescending(e => e.End))
            edited.Remove(edit.Start, edit.End - edit.Start).Insert(edit.Start, edit.Text);
        var expectedServer = new TomlTable();
        foreach (var pair in server) expectedServer[pair.Key] = pair.Value;
        expectedServer["command"] = command;
        if (!expectedServer.ContainsKey("args")) expectedServer["args"] = new TomlArray();
        var result = Prefix(text) + edited;
        VerifyConfigured(before, Parse(Body(result)), expectedServer);
        return result;
    }

    private static void VerifyConfigured(TomlTable before, TomlTable after, TomlTable expectedServer)
    {
        if (!Equivalent(Server(after), expectedServer)) throw UnsafeLayout();
        RemoveServer(before); RemoveServer(after);
        if (!Equivalent(before, after)) throw UnsafeLayout();
    }

    private static string FormatTomlValue(object value)
    {
        var serialized = TomlSerializer.Serialize(new TomlTable { ["v"] = value }).TrimEnd('\r', '\n');
        return serialized.StartsWith("v = ", StringComparison.Ordinal) ? serialized.Substring(4) : throw UnsafeLayout();
    }

    private static TomlTable Parse(string text)
    {
        try
        {
            SyntaxParser.ParseStrict(text);
            return TomlSerializer.Deserialize<TomlTable>(text) ?? new TomlTable();
        }
        catch (TomlException) { throw UnsafeLayout(); }
    }

    private static TomlTable? Server(TomlTable root)
    {
        if (!root.TryGetValue("mcp_servers", out var value))
            return null;
        if (value is not TomlTable servers)
            throw UnsafeLayout();
        if (!servers.TryGetValue("navishelper", out value))
            return null;
        return value as TomlTable ?? throw UnsafeLayout();
    }

    private static void RemoveServer(TomlTable root)
    {
        if (root.TryGetValue("mcp_servers", out var value) && value is TomlTable servers)
        {
            servers.Remove("navishelper");
            if (servers.Count == 0)
                root.Remove("mcp_servers");
        }
    }

    private static bool Equivalent(object? left, object? right)
    {
        if (left is TomlTable a && right is TomlTable b)
            return a.Count == b.Count && a.All(pair =>
                b.TryGetValue(pair.Key, out var value) && Equivalent(pair.Value, value));
        if (left is IEnumerable x && right is IEnumerable y && left is not string && right is not string)
        {
            var aItems = x.Cast<object>().ToArray();
            var bItems = y.Cast<object>().ToArray();
            return aItems.Length == bItems.Length && aItems.Zip(bItems).All(pair =>
                Equivalent(pair.First, pair.Second));
        }
        return Equals(left, right);
    }

    private static void CollectKeys(SyntaxList<KeyValueSyntax> items, string[] parent,
        List<(int Start, int End)> removals)
    {
        foreach (var item in items)
            if (IsOwned(parent.Concat(KeyPath(item.Key ?? throw UnsafeLayout())).ToArray()))
                CollectRange(item.Key, (SyntaxNode?)item.EndOfLineToken ?? item.Value, removals);
    }

    private static void CollectRange(SyntaxNode? first, SyntaxNode? last,
        List<(int Start, int End)> removals)
    {
        if (first == null || last == null)
            throw UnsafeLayout();
        removals.Add((first.Span.Offset, last.Span.Offset + last.Span.Length));
    }

    private static string[] KeyPath(KeySyntax key) => new[] { KeyText(key.Key) }
        .Concat(key.DotKeys.Select(item => KeyText(item.Key))).ToArray();

    private static string KeyText(BareKeyOrStringValueSyntax? key) => key switch
    {
        BareKeySyntax bare => bare.Key?.Text ?? throw UnsafeLayout(),
        StringValueSyntax quoted => quoted.Value!,
        _ => throw UnsafeLayout()
    };

    private static bool IsOwned(string[] path) => path.Length >= 2 &&
        path[0] == "mcp_servers" && path[1] == "navishelper";

    private static string Prefix(string text) => text.StartsWith('\uFEFF') ? "\uFEFF" : "";
    private static string Body(string text) => text.StartsWith('\uFEFF') ? text[1..] : text;
    private static InvalidDataException UnsafeLayout() => new(
        "Codex TOML configuration is invalid or cannot be edited without changing unrelated settings.");
}
