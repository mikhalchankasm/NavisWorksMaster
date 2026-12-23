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
        new("Reset temporary appearance", "temporary appearance|reset temporary colors|сбросить временные цвета|сбросить временную раскраску|сбросить временную окраску|" +
            "убери временную окраску оставь постоянную",
            "reset_appearance", "resetAllTemporary=true, apply=false (entire document, preserves permanent materials)"),
        new("Reset permanent appearance", "permanent appearance|reset permanent appearance keep temporary appearance|сбросить постоянную окраску|сброс внешнего вида выбранных",
            "reset_appearance", "useSelection=true, apply=false (selected permanent overrides)"),
        new("Show all", "показать все|покажи все|unhide all|снять скрытие|сними скрытие|сбросить изоляцию|reset isolation", "show_all", "apply=false"),
        new("Reset required flags", "сделать все необязательными|сделай все необязательными|make all unrequired|clear all required",
            "required_items", "operation=reset_all, apply=false (document)"),
        new("Set required", "обязательный|сделать обязательными|назначить обязательность", "required_items", "operation=set, apply=false (selection)"),
        new("Clear required", "снять обязательность|сделать выбранные необязательными|make selected items unrequired|unrequired", "required_items", "operation=clear, apply=false (selection)"),
        new("Reset clash isolation", "сбросить изоляцию коллизии|сбросить изоляцию|reset isolation|clear clash isolation", "clash_reset_isolation", "apply=false"),
        new("Set section box", "create section box|создать сечение|включить сечение|section box", "section_box", "operation=set, box or min/max required, apply=false"),
        new("Clear section", "отключить сечение|снять сечение|убрать сечение|clear section box|disable sectioning", "section_box", "operation=clear, apply=false"),
        new("Clear selection", "сними выделение|снять выделение|очистить выделение|deselect all|deselect", "select_items", "clear=true (immediate)"),
        new("Select all", "выдели все|выделить все|выбрать все", "select_items", "mode=all (immediate)"),
        new("Invert selection", "инвертировать выбор|инвертировать выделение|invert", "select_items", "mode=invert (immediate)"),
        new("Save selection", "сохранить выбор|сохрани выделение", "create_selection_set", "name required, apply=false"),
        new("Append files", "добавить|добавить файл|добавить файлы|добавь файл|добавить модель|append|append file", null),
        new("Merge files", "объединить|объединить модели|объединить файлы|слияние|merge|merge file", null),
        new("Refresh document", "обновить|обновить модель|обновить файл|refresh", "refresh_document"),
        new("Save document as", "сохранить как|сохрани как|save as", "save_document_as", "path required"),
        new("Reset transforms", "сбросить преобразования|сброс преобразования|сброс преобразований|reset transformations", null),
        new("Reset hyperlinks", "сбросить ссылки|сброс ссылок|reset links", null),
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

        // Only match entire normalized labels. A single noun in a longer request cannot establish scope or intent.
        var matches = Entries.Where(e => e.Action.Equals(text, StringComparison.OrdinalIgnoreCase) ||
            e.Aliases.Split('|').Contains(text)).ToList();
        if (text is "сброс" or "сбросить" or "сбрось" or "сбросить все" or "сбрось все" or "reset" or "reset all")
            matches.AddRange(Entries.Where(e => e.Action.StartsWith("Reset ") || e.Action is "Show all" or "Clear section"));
        if (text is "appearance" or "reset appearance" or "reset transparency" or "сбросить прозрачность" or "сброс внешнего вида" or "сбросить цвет")
            matches = Entries.Where(e => e.Tool == "reset_appearance").ToList();

        return matches.Select(e =>
        {
            var group = McpToolProfile.Sets.FirstOrDefault(pair => pair.Value.Contains(e.Tool)).Key;
            var status = e.Tool == null ? "not_implemented" : !readOnly.IsAllowed(e.Tool) ? "read_only"
                : !active.Contains(e.Tool) ? "profile_excluded" : "available";
            return new ActionInfo(e.Action, status, e.Tool, group, status == "available" ? e.Parameters : null);
        }).ToArray();
    }
}
