using System.Reflection;
using System.Text.RegularExpressions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Tools;

namespace NavisHelper.McpServer.Services;

internal sealed class McpReadOnlyMode
{
    internal const string EnvironmentVariableName = "NAVISHELPER_MCP_READ_ONLY";
    internal const string CommandLineSwitch = "--read-only";

    // "--read-only=value" is the documented form; a colon or white space there must not hide the switch.
    private static readonly Regex Argument = new(@"^(?<name>[^\s=:]*)(?<separator>\s*[=:]\s*|\s+|$)(?<value>.*)$", RegexOptions.Singleline);

    private readonly IReadOnlyDictionary<string, ToolEffects> _effects;

    internal McpReadOnlyMode(bool enabled, IEnumerable<MethodInfo> toolMethods)
    {
        Enabled = enabled;
        var effects = new Dictionary<string, ToolEffects>(StringComparer.Ordinal);
        foreach (var method in toolMethods)
        {
            var capabilities = method.GetCustomAttribute<ToolCapabilitiesAttribute>(inherit: false)
                ?? throw new InvalidOperationException("Missing tool capabilities: " + method.Name);
            var name = ToolName(method);
            if (!effects.TryAdd(name, capabilities.Effects))
                throw new InvalidOperationException("Duplicate MCP tool name: " + name);
        }
        _effects = effects;
    }

    internal bool Enabled { get; }

    /// <summary>
    /// Either the switch or the variable turns the mode on. A value that is neither yes nor no stops the
    /// server: a typo must not leave a session writable that its owner believes is read-only (#1190).
    /// </summary>
    internal static bool Parse(string[] args, string environmentValue) => Parse(args, environmentValue, out _);

    /// <summary>
    /// The value may follow the switch as its own argument (#1220): the next argument is the value unless
    /// it is an option itself. The other arguments are returned for the host configuration.
    /// </summary>
    internal static bool Parse(string[] args, string environmentValue, out string[] otherArguments)
    {
        var enabled = ParseValue(environmentValue, EnvironmentVariableName, whenEmpty: false);
        var others = new List<string>();
        args ??= Array.Empty<string>();
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            if (!IsSwitch(argument))
            {
                others.Add(argument);
                continue;
            }
            var match = Argument.Match(argument.Trim());
            var name = match.Groups["name"].Value;
            if (!string.Equals(name, CommandLineSwitch, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unknown argument '" + name + "'. Did you mean " + CommandLineSwitch + "?");
            if (match.Groups["separator"].Length > 0)
                enabled |= ParseValue(match.Groups["value"].Value, CommandLineSwitch, whenEmpty: null);
            else if (index + 1 < args.Length && !IsOption(args[index + 1]))
                enabled |= ParseValue(args[++index], CommandLineSwitch, whenEmpty: null);
            else
                enabled = true;
        }
        otherArguments = others.ToArray();
        return enabled;
    }

    /// <summary>True for the switch, with or without a value, and for its misspellings such as --readonly.</summary>
    internal static bool IsSwitch(string argument)
    {
        var name = Argument.Match((argument ?? string.Empty).Trim()).Groups["name"].Value;
        if (name.Length == 0 || name[0] is not ('-' or '/'))
            return false;
        name = name.TrimStart('/').Replace("-", string.Empty).Replace("_", string.Empty);
        return string.Equals(name, "readonly", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsOption(string argument) => (argument ?? string.Empty).TrimStart() is ['-' or '/', ..];

    private static bool ParseValue(string value, string source, bool? whenEmpty) => (value ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "1" or "true" or "yes" or "on" => true,
        "0" or "false" or "no" or "off" => false,
        "" when whenEmpty.HasValue => whenEmpty.Value,
        _ => throw new InvalidOperationException(
            "Invalid value '" + value + "' of " + source + ". Use 1, true, yes or on, or 0, false, no or off."),
    };

    internal static string ToolName(MethodInfo method)
    {
        var attribute = method.GetCustomAttribute<McpServerToolAttribute>(inherit: false);
        return string.IsNullOrWhiteSpace(attribute?.Name) ? ToSnakeCase(method.Name) : attribute.Name;
    }

    internal static IEnumerable<MethodInfo> RegisteredToolMethods() =>
        typeof(NavisworksHostTools).Assembly.GetTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(method => method.IsDefined(typeof(McpServerToolAttribute), inherit: false));

    internal void VerifyRegisteredTools(IEnumerable<McpServerTool> tools)
    {
        var registered = tools.Select(tool => tool.ProtocolTool.Name).ToHashSet(StringComparer.Ordinal);
        if (!_effects.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(registered))
            throw new InvalidOperationException("MCP tool capability names differ from registered tools.");
    }

    internal bool IsAllowed(string name) => !Enabled || (_effects.TryGetValue(name, out var effects) && effects == ToolEffects.None);

    public McpRequestHandler<ListToolsRequestParams, ListToolsResult> FilterList(
        McpRequestHandler<ListToolsRequestParams, ListToolsResult> next)
    {
        return async (context, cancellationToken) =>
        {
            var result = await next(context, cancellationToken).ConfigureAwait(false);
            if (Enabled)
                result.Tools = result.Tools.Where(tool => IsAllowed(tool.Name)).ToList();
            return result;
        };
    }

    public McpRequestHandler<CallToolRequestParams, CallToolResult> FilterCall(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next)
    {
        return (context, cancellationToken) =>
        {
            var name = context?.Params?.Name ?? string.Empty;
            if (IsAllowed(name) || !_effects.ContainsKey(name))
                return next(context, cancellationToken);
            return ValueTask.FromResult(Refuse(name));
        };
    }

    internal static CallToolResult Refuse(string name) => new()
    {
        IsError = true,
        Content = new List<ContentBlock>
        {
            new TextContentBlock { Text = ErrorCodes.ReadOnlyMode + ": Tool '" + name + "' was refused because the server was started read-only." },
        },
    };

    private static string ToSnakeCase(string name)
    {
        var separated = Regex.Replace(name, "(.)([A-Z][a-z]+)", "$1_$2");
        return Regex.Replace(separated, "([a-z0-9])([A-Z])", "$1_$2").ToLowerInvariant();
    }
}
