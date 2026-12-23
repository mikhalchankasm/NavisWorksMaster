using System.ComponentModel;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class NativeActionTools(IOptions<McpServerOptions> options, McpReadOnlyMode mode)
{
    internal sealed record ActionInfo(string Action, string Status, string Tool, string Group, string Parameters);
    internal sealed record Entry(string Action, string Aliases, string Tool, string Parameters = "");

    internal static readonly Entry[] Entries =
    [
        new("Reset temporary appearance", "времен*|temporary|раскраск*|окраск*|appearance|цвет*|материал*|прозрачн*|transparency|color*|colour*",
            "reset_appearance", "resetAllTemporary=true, apply=false (entire document, preserves permanent materials)"),
        new("Reset permanent appearance", "постоян*|permanent|appearance|цвет*|материал*|прозрачн*|color*|colour*|внешн*|окраск*|раскраск*",
            "reset_appearance", "useSelection=true, apply=false (selected permanent overrides)"),
        new("Show all", "показать все|покажи все|скрыти*|unhide all|visibility|видимост*", "show_all", "apply=false"),
        new("Reset required flags", "необязательн*|unrequired|required|обязательн*", "required_items", "operation=reset_all, apply=false (document)"),
        new("Set required", "обязательн*|required", "required_items", "operation=set, apply=false (selection)"),
        new("Clear required", "обязательн*|required", "required_items", "operation=clear, apply=false (selection)"),
        new("Reset clash isolation", "изоляци*|isolation|clash isolation|изоляция коллизий", "clash_reset_isolation", "apply=false"),
        new("Clear section", "section|сечени*|секци*|подрезк*", "section_box", "operation=clear, apply=false"),
        new("Clear selection", "сними выдел*|снять выдел*|очисти выдел*|clear selection|deselect all|deselect", "select_items", "clear=true (immediate)"),
        new("Select all", "выдели все|выделить все|выбрать все|select all", "select_items", "mode=all (immediate)"),
        new("Invert selection", "инвер*|обрати выдел*|invert", "select_items", "mode=invert (immediate)"),
        new("Save selection", "сохранить выбор|сохрани выдел*|save selection", "create_selection_set", "name required, apply=false"),
        new("Append files", "добавить файл|добавь файл|добавить модел*|добавь модел*|append", null),
        new("Merge files", "объедини*|слияние|merge", null),
        new("Refresh document", "обнови модел*|обновить файл|refresh", "refresh_document"),
        new("Save document as", "сохранить как|сохрани как|save as", "save_document_as", "path required"),
        new("Reset transforms", "преобразован*|трансформац*|transform*", null),
        new("Reset hyperlinks", "ссылк*|hyperlink*|links", null),
    ];

    [McpServerTool]
    [Description("Find a Navisworks action by Russian or English name before suggesting manual steps. Returns MCP routes and profile or read-only limitations. Never executes actions.")]
    [ToolCapabilities(ToolEffects.None, RequiresHost = false, RequiresDocument = false)]
    public ActionInfo[] FindNavisworksAction([Description("Short action or ribbon label, e.g. reset temporary appearance or сбросить временную окраску.")] string query)
    {
        var active = options.Value.ToolCollection ?? throw new InvalidOperationException("MCP tools are not initialized.");
        return Search(query, active.Select(t => t.ProtocolTool.Name).ToHashSet(StringComparer.Ordinal), mode);
    }

    internal static ActionInfo[] Search(string query, ISet<string> active, McpReadOnlyMode readOnly)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 256)
            throw new ArgumentException("Use 1 to 256 characters.", nameof(query));

        var text = Regex.Replace(query.Trim().ToLowerInvariant().Replace('ё', 'е'), @"[^\p{L}\p{N}]+", " ").Trim();
        if (text.Length == 0)
            return [];

        bool Has(string term)
        {
            var prefix = term.EndsWith('*');
            return (" " + text + " ").Contains(" " + term.TrimEnd('*') + (prefix ? "" : " "), StringComparison.Ordinal);
        }

        var matches = Entries.Where(e => e.Action.Equals(text, StringComparison.OrdinalIgnoreCase) ||
            e.Action == "Clear selection" && (text is "deselect all" or "deselect")).ToList();
        if (matches.Count == 0)
            matches.AddRange(Entries.Where(e => e.Aliases.Split('|').Any(Has) || e.Tool?.Replace('_', ' ') == text));
        if (text is "сброс" or "сбросить" or "сбрось" or "сбросить все" or "сбрось все" or "reset" or "reset all")
            matches.AddRange(Entries.Where(e => e.Action.StartsWith("Reset ") || e.Action is "Show all" or "Clear section"));
        if (Has("времен*") || Has("temporary"))
            matches.RemoveAll(e => e.Action == "Reset permanent appearance");
        else if (Has("постоян*") || Has("permanent"))
            matches.RemoveAll(e => e.Action == "Reset temporary appearance");
        if (Has("необязательн*") || Has("unrequired"))
            matches.RemoveAll(e => e.Action is "Set required" or "Clear required");
        if (Has("deselect"))
            matches.RemoveAll(e => e.Action == "Select all");

        return matches.Select(e =>
        {
            var group = McpToolProfile.Sets.FirstOrDefault(pair => pair.Value.Contains(e.Tool)).Key;
            var status = e.Tool == null ? "not_implemented" : !readOnly.IsAllowed(e.Tool) ? "read_only"
                : !active.Contains(e.Tool) ? "profile_excluded" : "available";
            return new ActionInfo(e.Action, status, e.Tool, group, status == "available" ? e.Parameters : null);
        }).ToArray();
    }
}
