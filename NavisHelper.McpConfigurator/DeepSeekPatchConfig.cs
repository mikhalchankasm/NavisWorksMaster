using System.Text.Json;
using System.Text.RegularExpressions;

namespace NavisHelper.McpConfigurator;

// Edit only the block-style MCP entry; never reserialize the user's YAML patch layer.
internal static class DeepSeekPatchConfig
{
    internal static string SetServer(string text, string command, out bool changed)
    {
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var block = new[] { "      navishelper:", "        transport: stdio",
            "        command: '" + command.Replace("'", "''") + "'" };
        var lines = Lines(text);
        var (item, end, config, servers, server) = Locate(lines);
        if (item < 0)
        {
            changed = true;
            return text + (text.Length > 0 && !text.EndsWith('\n') ? newline : "") +
                string.Join(newline, new[] { "- id: mcp", "  config:", "    servers:" }.Concat(block)) + newline;
        }
        if (config < 0)
        {
            Insert(lines, end, new[] { "  config:", "    servers:" }.Concat(block), newline);
        }
        else if (servers < 0)
        {
            Insert(lines, BlockEnd(lines, config, end, 2), new[] { "    servers:" }.Concat(block), newline);
        }
        else
        {
            var position = server < 0 ? BlockEnd(lines, servers, end, 4) : server;
            if (server >= 0 && lines.Skip(server).Take(BlockEnd(lines, server, end, 6) - server)
                .Select(Body).SequenceEqual(block))
            {
                changed = false;
                return text;
            }
            if (server >= 0)
                lines.RemoveRange(server, BlockEnd(lines, server, end, 6) - server);
            Insert(lines, position, block, newline);
        }
        var updated = string.Concat(lines);
        changed = updated != text;
        return changed ? updated : text;
    }

    internal static string RemoveServer(string text, out bool changed)
    {
        var lines = Lines(text);
        var (item, end, config, servers, server) = Locate(lines);
        changed = server >= 0;
        if (!changed) return text;
        var count = BlockEnd(lines, server, end, 6) - server;
        lines.RemoveRange(server, count);
        end -= count;
        if (!HasKeys(lines, servers + 1, BlockEnd(lines, servers, end, 4)))
        {
            lines.RemoveAt(servers);
            end--;
        }
        if (!HasKeys(lines, config + 1, BlockEnd(lines, config, end, 2)))
        {
            lines.RemoveAt(config);
            end--;
        }
        if (lines[item].StartsWith("- id:", StringComparison.Ordinal) &&
            lines.Skip(item + 1).Take(end - item - 1).All(IsTrivia))
            lines.RemoveRange(item, end - item);
        return string.Concat(lines);
    }

    internal static string? ReadCommand(string text)
    {
        var lines = Lines(text);
        var (_, end, _, _, server) = Locate(lines);
        if (server < 0) return null;
        var command = Find(lines, server + 1, BlockEnd(lines, server, end, 6), "        command:");
        return command < 0 ? null : Unquote(Value(lines[command]));
    }

    private static (int Item, int End, int Config, int Servers, int Server) Locate(List<string> lines)
    {
        if (lines.Any(line => !IsTrivia(line) && !line.StartsWith("- ", StringComparison.Ordinal) &&
            !char.IsWhiteSpace(line[0])))
            throw new InvalidDataException("Unsupported top-level YAML layout.");
        for (var item = 0; item < lines.Count; item++)
        {
            if (!lines[item].StartsWith("- ", StringComparison.Ordinal)) continue;
            var end = item + 1;
            while (end < lines.Count && !lines[end].StartsWith("- ", StringComparison.Ordinal)) end++;
            var id = Body(lines[item]).StartsWith("- id:", StringComparison.Ordinal) ? item :
                Find(lines, item + 1, end, "  id:");
            if (id < 0 || Unquote(Value(lines[id])) != "mcp") continue;
            if (!lines[item].StartsWith("- id:", StringComparison.Ordinal) &&
                !lines[item].StartsWith("- name:", StringComparison.Ordinal))
                throw new InvalidDataException("Unsupported first key in the MCP item.");
            for (var index = item; index < end; index++)
                CheckLayout(lines[index]);
            // Leave trailing top-level comments and blank lines outside the edited item.
            while (end > item + 1 && IsTrivia(lines[end - 1])) end--;
            var config = Find(lines, item + 1, end, "  config:");
            CheckBlock(lines, config);
            var servers = config < 0 ? -1 : Find(lines, config + 1, BlockEnd(lines, config, end, 2), "    servers:");
            CheckBlock(lines, servers);
            var server = servers < 0 ? -1 : Find(lines, servers + 1, BlockEnd(lines, servers, end, 4),
                "      navishelper:", blockOnly: true);
            return (item, end, config, servers, server);
        }
        return (-1, lines.Count, -1, -1, -1);
    }

    private static List<string> Lines(string text) =>
        Regex.Matches(text, @"[^\n]*\n|[^\n]+$").Select(match => match.Value).ToList();

    private static string Body(string line) => line.TrimEnd('\r', '\n');
    private static string Value(string line) => Body(line)[(line.IndexOf(':') + 1)..].Trim();
    private static bool IsTrivia(string line) => string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#');
    private static bool HasKeys(List<string> lines, int start, int end) =>
        lines.Skip(start).Take(end - start).Any(line => !IsTrivia(line));

    private static int Find(List<string> lines, int start, int end, string key, bool blockOnly = false)
    {
        for (var index = start; index < end; index++)
        {
            if (!lines[index].StartsWith(key, StringComparison.Ordinal)) continue;
            var rest = Body(lines[index])[key.Length..];
            if (!blockOnly || rest.Length == 0 || (char.IsWhiteSpace(rest[0]) && IsTrivia(rest))) return index;
        }
        return -1;
    }

    private static int BlockEnd(List<string> lines, int start, int end, int indent)
    {
        var index = start + 1;
        while (index < end && (IsTrivia(lines[index]) ||
            lines[index].TakeWhile(c => c == ' ').Count() > indent)) index++;
        while (index > start + 1 && IsTrivia(lines[index - 1])) index--;
        return index;
    }

    private static void CheckBlock(List<string> lines, int index)
    {
        if (index >= 0 && Value(lines[index]) is var value && value.Length > 0 && !value.StartsWith('#'))
            throw new InvalidDataException("Unsupported MCP layout; edit cordis.patch.yml by hand before retrying.");
    }

    private static void CheckLayout(string line)
    {
        if (IsTrivia(line)) return;
        var value = Body(line).TrimStart();
        var indent = Body(line).Length - value.Length;
        while (value.StartsWith("- ", StringComparison.Ordinal)) value = value[2..].TrimStart();
        var quote = '\0';
        var scalarStart = 0;
        for (var index = 0; index < value.Length; index++)
        {
            var current = value[index];
            if (quote != '\0')
            {
                if (quote == '"' && current == '\\') index++;
                else if (current == quote)
                {
                    if (quote == '\'' && index + 1 < value.Length && value[index + 1] == '\'') index++;
                    else
                    {
                        if ((indent == 2 || indent == 4) && (value[0] == '\'' || value[0] == '"') &&
                            value[(index + 1)..].TrimStart().StartsWith(':'))
                            throw new InvalidDataException("Quoted keys at the MCP config/servers levels are unsupported.");
                        quote = '\0';
                    }
                }
            }
            else if ((current == '\'' || current == '"') && IsTokenStart(value, index))
                quote = current;
            else if (current == '#' && (index == 0 || char.IsWhiteSpace(value[index - 1])))
                break;
            else if ((current == '&' || current == '*') && IsTokenStart(value, index) &&
                index + 1 < value.Length && !char.IsWhiteSpace(value[index + 1]) && !"[]{},".Contains(value[index + 1]))
                throw new InvalidDataException("Anchors and aliases in the MCP item are unsupported.");
            else if (current == ':' && scalarStart == 0 &&
                (index + 1 == value.Length || char.IsWhiteSpace(value[index + 1])))
                scalarStart = index + 1;
        }
        value = value[scalarStart..].TrimStart();
        // YAML properties can precede a block scalar indicator.
        value = Regex.Replace(value, @"^(?:!(?:<[^>]+>|[^\s]+)[ \t]+)+", "");
        if (Regex.IsMatch(value, @"^[|>](?:[+-][1-9]?|[1-9][+-]?)?(?:\s+#.*|\s*)$"))
            throw new InvalidDataException("Block scalars in the MCP item are unsupported.");
    }

    private static bool IsTokenStart(string value, int index) =>
        index == 0 || char.IsWhiteSpace(value[index - 1]) || "[{,:".Contains(value[index - 1]);

    private static void Insert(List<string> lines, int index, IEnumerable<string> block, string newline)
    {
        if (index > 0 && !lines[index - 1].EndsWith('\n')) lines[index - 1] += newline;
        lines.InsertRange(index, block.Select(line => line + newline));
    }

    private static string Unquote(string value)
    {
        if (!value.StartsWith('\'') && !value.StartsWith('"'))
        {
            var comment = Regex.Match(value, @"[ \t]#");
            return (comment.Success ? value[..comment.Index] : value).TrimEnd();
        }
        var quote = value[0];
        for (var index = 1; index < value.Length; index++)
        {
            if (quote == '"' && value[index] == '\\')
            {
                index++;
                continue;
            }
            if (value[index] != quote) continue;
            if (quote == '\'' && index + 1 < value.Length && value[index + 1] == '\'')
            {
                index++;
                continue;
            }
            var trailing = value[(index + 1)..];
            if (trailing.Length > 0 && (!char.IsWhiteSpace(trailing[0]) ||
                (trailing.Trim().Length > 0 && !trailing.TrimStart().StartsWith('#'))))
                throw new InvalidDataException("Unsupported text after a quoted YAML scalar.");
            if (quote == '\'') return value[1..index].Replace("''", "'");
            try
            {
                return JsonSerializer.Deserialize<string>(value[..(index + 1)]) ?? throw new InvalidDataException();
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException("Unsupported quoted YAML scalar.", exception);
            }
        }
        throw new InvalidDataException("Unterminated quoted YAML scalar.");
    }
}
