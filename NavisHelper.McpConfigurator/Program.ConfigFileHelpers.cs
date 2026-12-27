using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NavisHelper.McpConfigurator;

internal static partial class Program
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Text of a client file that will be written back, without its byte order mark. Marked UTF-16 is read too.</summary>
    internal static string ReadClientText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var utf16 = bytes.Length > 1 && (bytes[0] == 0xFF && bytes[1] == 0xFE || bytes[0] == 0xFE && bytes[1] == 0xFF);
        var encoding = utf16 ? new UnicodeEncoding(bytes[0] == 0xFE, true, true) : (Encoding)StrictUtf8;
        return DecodeStrict(encoding, bytes, path).TrimStart('\uFEFF');
    }

    /// <summary>
    /// Decodes a client file without replacing anything: a file in another encoding would lose its
    /// letters for good once it is saved again (#1193).
    /// </summary>
    internal static string ReadStrictText(string path) => DecodeStrict(StrictUtf8, File.ReadAllBytes(path), path);

    private static string DecodeStrict(Encoding encoding, byte[] bytes, string path)
    {
        try
        {
            return encoding.GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("Client configuration is not valid UTF-8 text and was left unchanged. " +
                "Save it as UTF-8 and retry: " + path, ex);
        }
    }

    internal static JsonObject ReadJsonObject(string path)
    {
        if (!File.Exists(path))
            return new JsonObject();

        var text = ReadClientText(path);
        if (string.IsNullOrWhiteSpace(text))
            return new JsonObject();

        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text),
            new JsonReaderOptions { CommentHandling = JsonCommentHandling.Allow, AllowTrailingCommas = true });
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.Comment)
                throw new InvalidDataException("Client configuration contains comments; edit it by hand before retrying.");
        }
        return ParseJsonObject(text);
    }

    internal static JsonObject ParseJsonObject(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new JsonObject();

        var node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        });
        return node as JsonObject ?? throw new InvalidDataException("Client configuration root must be a JSON object.");
    }

    internal static JsonObject EnsureObject(JsonObject root, string propertyName)
    {
        if (root[propertyName] is JsonObject existing)
            return existing;

        if (root[propertyName] != null)
            throw new InvalidDataException("Client configuration property '" + propertyName + "' must be a JSON object.");

        var created = new JsonObject();
        root[propertyName] = created;
        return created;
    }

    internal static JsonArray EnsureArray(JsonObject root, string propertyName)
    {
        if (root[propertyName] is JsonArray existing)
            return existing;

        if (root[propertyName] != null)
            throw new InvalidDataException("Client configuration property '" + propertyName + "' must be a JSON array.");

        var created = new JsonArray();
        root[propertyName] = created;
        return created;
    }

    internal static void EnsureLocalTransport(JsonObject server, string expectedType)
    {
        if (HasRemoteTransport(JsonField(server), expectedType))
            throw new InvalidDataException("Existing MCP server '" + ServerName + "' does not use '" + expectedType + "' transport.");
    }

    // An explicit JSON null is not an absent key: "serverUrl": null or "type": null still marks a non-local entry.
    internal static readonly object ExplicitJsonNull = new();

    internal static Func<string, object?> JsonField(JsonObject? server) =>
        key => server != null && server.TryGetPropertyValue(key, out var node) ? node ?? ExplicitJsonNull : null;

    internal static bool HasRemoteTransport(Func<string, object?> field, string expectedType)
    {
        if (field("url") != null || field("httpUrl") != null || field("serverUrl") != null || field("sseUrl") != null)
            return true;

        var transport = field("type");
        if (transport == null)
            return false;
        if (transport is JsonValue value && value.TryGetValue<string>(out var text))
            transport = text;
        return transport is not string type || !string.Equals(type, expectedType, StringComparison.OrdinalIgnoreCase);
    }

    private static void WriteJson(string path, JsonObject root)
    {
        WriteTextAtomic(path, root.ToJsonString(JsonOptions) + Environment.NewLine);
    }

    internal static void WriteTextAtomic(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var tempPath = path + ".tmp_navishelper_" + Guid.NewGuid().ToString("N");
        var ownsTemporary = false;
        try
        {
            var bytes = new UTF8Encoding(false).GetBytes(content);
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(tempPath, path, overwrite: true);
            ownsTemporary = false;
        }
        finally
        {
            if (ownsTemporary)
            {
                try { File.Delete(tempPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

}
