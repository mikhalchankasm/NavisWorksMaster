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
        if (server >= 0)
        {
            var serverEnd = BlockEnd(lines, server, end, 6);
            var commandLine = Find(lines, server + 1, serverEnd, "        command:");
            if (commandLine >= 0 && IsTrivia(Value(lines[commandLine])) &&
                HasKeys(lines, commandLine + 1, BlockEnd(lines, commandLine, serverEnd, 8)))
                throw new InvalidDataException("Unsupported block-valued MCP command.");
        }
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
        else if (server >= 0)
        {
            var serverEnd = BlockEnd(lines, server, end, 6);
            if (Find(lines, server + 1, serverEnd, "        url:") >= 0 ||
                Find(lines, server + 1, serverEnd, "        httpUrl:") >= 0 ||
                ReadField(text, "transport") is { } transport && transport != "stdio")
                throw new InvalidDataException("Remote MCP entry; edit cordis.patch.yml by hand before retrying.");
            var commandLine = Find(lines, server + 1, serverEnd, "        command:");
            if (commandLine < 0)
                Insert(lines, serverEnd, new[] { block[2] }, newline);
            else
                lines[commandLine] = block[2] + lines[commandLine][Body(lines[commandLine]).Length..];
            if (Find(lines, server + 1, serverEnd, "        transport:") < 0)
                Insert(lines, server + 1, new[] { block[1] }, newline);
        }
        else
        {
            Insert(lines, BlockEnd(lines, servers, end, 4), block, newline);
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
        => ReadField(text, "command");

    internal static bool? ReadEnabled(string text)
    {
        var value = ReadRawField(text, "enabled");
        if (value != null && (value.StartsWith('\'') || value.StartsWith('"')))
            throw new InvalidDataException("Unsupported MCP enabled value.");
        if (value != null) value = Unquote(value);
        return value == null ? null : bool.TryParse(value, out var enabled) ? enabled :
            throw new InvalidDataException("Unsupported MCP enabled value.");
    }

    internal static string? ReadField(string text, string key)
        => ReadRawField(text, key) is { } value ? Unquote(value) : null;

    private static string? ReadRawField(string text, string key)
    {
        var lines = Lines(text);
        var (_, end, _, _, server) = Locate(lines);
        if (server < 0) return null;
        var field = Find(lines, server + 1, BlockEnd(lines, server, end, 6), "        " + key + ":");
        return field < 0 ? null : Value(lines[field]);
    }

    internal static string? ReadFirstArgument(string text, bool skipExec = false)
    {
        var lines = Lines(text);
        var (_, end, _, _, server) = Locate(lines);
        if (server < 0) return null;
        var serverEnd = BlockEnd(lines, server, end, 6);
        var args = Find(lines, server + 1, serverEnd, "        args:");
        if (args < 0) return null;
        var value = Value(lines[args]);
        if (IsTrivia(value))
        {
            var items = lines.Skip(args + 1).Take(BlockEnd(lines, args, serverEnd, 8) - args - 1)
                .Where(line => !IsTrivia(line)).Select(line => line.Trim())
                .Select(line => line.StartsWith("- ", StringComparison.Ordinal) ? Unquote(line[2..].Trim()) : null);
            using var iterator = items.GetEnumerator();
            var first = iterator.MoveNext() ? iterator.Current : null;
            return skipExec && first == "exec" ? (iterator.MoveNext() ? iterator.Current : null) : first;
        }
        if (!value.StartsWith('[')) return null;
        value = value[1..].TrimStart();
        for (var index = 0; index < 2; index++)
        {
            if (value.Length == 0 || value[0] == ']') return null;
            var length = value[0] is '\'' or '"' ? QuotedEnd(value, 0) + 1 : value.IndexOfAny([',', ']']);
            if (length <= 0) return null;
            var argument = Unquote(value[..length].TrimEnd());
            if (!skipExec || index > 0 || argument != "exec") return argument;
            value = value[length..].TrimStart();
            if (!value.StartsWith(',')) return null;
            value = value[1..].TrimStart();
        }
        return null;
    }

    private static (int Item, int End, int Config, int Servers, int Server) Locate(List<string> lines)
    {
        CheckRootLayout(lines);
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
            CheckIndentation(lines, item, end, 2);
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

    private static void CheckRootLayout(List<string> lines)
    {
        var seenItem = false;
        foreach (var line in lines)
        {
            if (IsTrivia(line)) continue;
            var body = Body(line);
            if (body.StartsWith("- ", StringComparison.Ordinal))
            {
                seenItem = true;
                if (body[2..].TrimStart().StartsWith('{') ||
                    Regex.IsMatch(body, """^- +["']id["']\s*:"""))
                    throw new InvalidDataException("Unsupported top-level YAML item.");
            }
            else if (!seenItem || !char.IsWhiteSpace(body[0]) ||
                (body.TrimStart().StartsWith("- ", StringComparison.Ordinal) && body.TakeWhile(char.IsWhiteSpace).Count() <= 2) ||
                Regex.IsMatch(body, """^  ["']id["']\s*:"""))
            {
                throw new InvalidDataException("Unsupported top-level YAML layout.");
            }
        }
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
            if (rest.Length > 0 && rest[0] != ' ' && rest[0] != '\t') continue;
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

    private static void CheckIndentation(List<string> lines, int start, int end, int indent)
    {
        var first = true;
        for (var index = start; index < end; index++)
        {
            if (IsTrivia(lines[index])) continue;
            var body = Body(lines[index]);
            var actual = body.TakeWhile(c => c == ' ').Count();
            if (indent == 2 && index == start && body.StartsWith("- ", StringComparison.Ordinal))
                actual = 2;
            var sequence = body.TrimStart().StartsWith("- ", StringComparison.Ordinal);
            if (((first || indent < 8) ? actual != indent : actual < indent) || (indent == 6 && sequence))
                throw new InvalidDataException("Unsupported MCP layout; edit cordis.patch.yml by hand before retrying.");
            first = false;
            if (indent == 8) continue;

            var blockEnd = BlockEnd(lines, index, end, indent);
            if (HasKeys(lines, index + 1, blockEnd))
            {
                var pair = Regex.Match(body.TrimStart(), @"^(?:- )?(?<key>[A-Za-z0-9_.@/:-]+):(?:[ \t]+(?<value>.*)|$)");
                if (!pair.Success || !IsTrivia(pair.Groups["value"].Value))
                    throw new InvalidDataException("Unsupported MCP layout; edit cordis.patch.yml by hand before retrying.");
                var key = pair.Groups["key"].Value;
                if ((indent == 2 && key == "config") || (indent == 4 && key == "servers") || indent == 6)
                    CheckIndentation(lines, index + 1, blockEnd, indent + 2);
            }
            index = blockEnd - 1;
        }
    }

    private static void CheckLayout(string line)
    {
        if (IsTrivia(line)) return;
        if (line.TakeWhile(char.IsWhiteSpace).Any(c => c != ' '))
            throw new InvalidDataException("Unsupported MCP layout; edit cordis.patch.yml by hand before retrying.");
        var value = Body(line).TrimStart();
        var sequence = value.StartsWith("- ", StringComparison.Ordinal);
        if (sequence) value = value[2..].TrimStart();
        // The greedy key includes internal colons, but its final colon must delimit a value.
        var pair = Regex.Match(value, @"^(?<key>[A-Za-z0-9_.@/:-]+):(?:[ \t]+(?<value>.*)|$)");
        if (pair.Success)
        {
            value = pair.Groups["value"].Value.Trim();
            if (pair.Groups["key"].Value is "config" or "servers" or "navishelper")
            {
                if (IsTrivia(value)) return;
                throw new InvalidDataException("Unsupported MCP layout; edit cordis.patch.yml by hand before retrying.");
            }
        }
        else if (!sequence)
        {
            throw new InvalidDataException("Unsupported MCP layout; edit cordis.patch.yml by hand before retrying.");
        }
        if (!IsSupportedScalar(value))
            throw new InvalidDataException("Unsupported MCP layout; edit cordis.patch.yml by hand before retrying.");
    }

    private static bool IsSupportedScalar(string value)
    {
        if (IsTrivia(value)) return true;
        if (value[0] is '\'' or '"')
        {
            var end = QuotedEnd(value, 0);
            return end >= 0 && (end + 1 == value.Length ||
                (char.IsWhiteSpace(value[end + 1]) && IsTrivia(value[(end + 1)..])));
        }
        if (value[0] == '[') return IsSupportedFlowSequence(value);
        if ("&*!|>{%@`".Contains(value[0])) return false;
        var comment = Regex.Match(value, @"[ \t]#");
        var plain = comment.Success ? value[..comment.Index] : value;
        return !Regex.IsMatch(plain, @":[ \t]");
    }

    private static bool IsSupportedFlowSequence(string value)
    {
        var depth = 0;
        for (var index = 0; index < value.Length; index++)
        {
            var current = value[index];
            if ((current is '\'' or '"') && IsTokenStart(value, index))
            {
                index = QuotedEnd(value, index);
                if (index < 0) return false;
                if (index + 1 < value.Length && !char.IsWhiteSpace(value[index + 1]) && !",]".Contains(value[index + 1]))
                    return false;
            }
            else if (current == '#' && (index == 0 || value[index - 1] is ' ' or '\t')) return false;
            else if ("{}&*!|>".Contains(current) && IsTokenStart(value, index)) return false;
            else if (current == '[') depth++;
            else if (current == ']' && --depth == 0) return IsTrivia(value[(index + 1)..]);
        }
        return false;
    }

    private static int QuotedEnd(string value, int start)
    {
        var quote = value[start];
        for (var index = start + 1; index < value.Length; index++)
        {
            if (quote == '"' && value[index] == '\\') index++;
            else if (value[index] == quote)
            {
                if (quote == '\'' && index + 1 < value.Length && value[index + 1] == '\'') index++;
                else return index;
            }
        }
        return -1;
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
