using System.Reflection;
using System.Text.Json;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.McpServer.Services;

// The one place that reads an error code from an exception and writes the
// "<error_code>: <message>" text the MCP error contract promises to clients.
internal static class McpToolErrors
{
    private static readonly HashSet<string> KnownCodes = typeof(ErrorCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.IsLiteral && field.FieldType == typeof(string))
        .Select(field => (string)field.GetRawConstantValue())
        .ToHashSet(StringComparer.Ordinal);

    internal static bool IsKnownCode(string code) => code != null && KnownCodes.Contains(code);

    // A prefix counts as a code only when it is an ErrorCodes value: a message such as
    // "Path C:\model.nwd was not found" must not report "Path C" as its error code.
    internal static bool TryReadKnownPrefix(string message, out string code)
    {
        code = null;
        var separatorIndex = string.IsNullOrEmpty(message) ? -1 : message.IndexOf(':');
        if (separatorIndex <= 0)
            return false;

        var candidate = message.Substring(0, separatorIndex);
        if (!IsKnownCode(candidate))
            return false;

        code = candidate;
        return true;
    }

    internal static string ExtractErrorCode(Exception ex)
    {
        if (ex == null)
            return string.Empty;
        if (ex is HostCallException hostCallException)
            return hostCallException.ErrorCode;
        // EndOfStreamException is an IOException too.
        if (ex is IOException)
            return ErrorCodes.TransportConnectFailed;
        if (ex is JsonException)
            return ErrorCodes.SchemaViolation;
        if (ex is OperationCanceledException)
            return ErrorCodes.RequestTimeout;
        if (TryReadKnownPrefix(ex.Message, out var code))
            return code;

        return ex.GetType().Name;
    }

    // The text a tool exception reaches the client as. Host errors and messages that
    // already carry a known code keep their text; cancellation is never wrapped.
    internal static string ToClientMessage(Exception ex)
    {
        var message = ex?.Message ?? string.Empty;
        if (ex is HostCallException || ex is OperationCanceledException)
            return message;

        if (ex is ArgumentException)
        {
            // ArgumentException(message, nameof(x)) appends "(Parameter 'x')", which names a
            // C# parameter rather than the tool argument the client sent.
            var stripped = ArgumentExceptionMessageHelper.StripParameterNameSuffix(message) ?? string.Empty;
            return TryReadKnownPrefix(stripped, out _) ? stripped : ErrorCodes.SchemaViolation + ": " + stripped;
        }

        if (TryReadKnownPrefix(message, out _))
            return message;
        if (ex is JsonException)
            return ErrorCodes.SchemaViolation + ": " + message;
        if (ex is IOException || ex is InvalidOperationException)
            return ErrorCodes.CommandFailed + ": " + message;

        return message;
    }
}
