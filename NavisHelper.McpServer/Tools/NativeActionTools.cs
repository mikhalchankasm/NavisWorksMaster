using System.ComponentModel;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class NativeActionTools(IOptions<McpServerOptions> options, McpReadOnlyMode mode)
{
    internal sealed record ActionInfo(string Action, string Status, string Tool, string Group, string Parameters);
    internal sealed record Entry(string Action, string Aliases, string Tool, string Parameters = "")
    {
        internal string[] Labels { get; } = Aliases.Split('|');
    }

    private const string ExactCameraInputs =
        "inspect current_viewpoint_info first; operation=exact, position, up and projection required, exactly one target or direction; ";

    internal static readonly Entry[] Entries =
    [
        new("Reset temporary appearance", "temporary appearance|reset temporary colors|сбросить временные цвета|сбросить временную раскраску|сбросить временную окраску|" +
            "убери временную окраску оставь постоянную",
            "reset_appearance", "resetAllTemporary=true, apply=false (entire document, preserves permanent materials)"),
        new("Reset permanent appearance", "permanent appearance|reset permanent appearance keep temporary appearance|сбросить постоянную окраску|сброс внешнего вида выбранных",
            "reset_appearance", "useSelection=true, apply=false (selected permanent overrides)"),
        new("Reset all permanent appearance", "сбросить постоянную окраску всей модели|сбросить все постоянные цвета|reset all permanent colors",
            "reset_appearance", "resetAllPermanent=true, apply=false (entire document)"),
        new("Surface visibility", "поверхности|треугольники|triangles", "set_view_display_settings", "primitives={triangles: boolean}, apply=false"),
        new("Line visibility", "линии|lines", "set_view_display_settings", "primitives={lines: boolean}, apply=false"),
        new("Point visibility", "точки|points", "set_view_display_settings", "primitives={points: boolean}, apply=false"),
        new("Snap point visibility", "точки привязки|snap points", "set_view_display_settings", "primitives={snapPoints: boolean}, apply=false"),
        new("Text visibility", "текст|отображение текста|text visibility", "set_view_display_settings", "primitives={text: boolean}, apply=false"),
        new("Compare items", "сравнение|сравнить|сравнить объекты|compare", "compare_items", "leftHandle and rightHandle required, apply=false"),
        new("Current viewpoint", "текущая точка обзора|информация о текущей точке обзора|viewpoint|точка обзора", "current_viewpoint_info",
            "read available current camera properties; missing fields remain unknown"),
        new("Save viewpoint", "сохрани точку обзора|сохранить точку обзора|save current viewpoint", "create_viewpoint",
            "name required, choose folderPath, apply=false (preview); verify with list_saved_viewpoints after apply"),
        new("Saved viewpoints", "сохраненные точки обзора|список точек обзора|list saved viewpoints|viewpoint|точка обзора", "list_saved_viewpoints",
            "includeItemIds=true; follow nextOffset while truncated; listing does not activate a view"),
        new("Activate saved viewpoint", "активировать точку обзора|активировать сохраненную точку обзора|открыть точку обзора|activate viewpoint",
            "activate_saved_viewpoint",
            "pathOrName required (exact path or unique name from list_saved_viewpoints), apply=false; inspect current_viewpoint_info after apply"),
        new("Manage saved viewpoints", "управление точками обзора|управление сохраненными точками обзора|manage viewpoints", "saved_viewpoints_manage",
            "choose operation: create_folder, delete_folder, delete, delete_many, rename, rename_many or move; " +
            "inspect list_saved_viewpoints and operation-specific inputs, apply=false; refresh listing after apply"),
        new("Rename saved viewpoint", "переименовать точку обзора|rename viewpoint", "saved_viewpoints_manage",
            "operation=rename, itemId from fresh list_saved_viewpoints, newName required, apply=false; refresh listing after apply"),
        new("Delete saved viewpoint", "удалить точку обзора|delete viewpoint", "saved_viewpoints_manage",
            "operation=delete, itemId from fresh list_saved_viewpoints, apply=false; refresh listing after apply"),
        new("Move saved viewpoint", "переместить точку обзора|move viewpoint", "saved_viewpoints_manage",
            "operation=move, itemId from fresh list_saved_viewpoints, choose targetFolderPath, apply=false; refresh listing after apply"),
        new("Edit current viewpoint", "редактировать текущую точку обзора|edit current camera", "viewpoint_set_camera",
            ExactCameraInputs +
            "resolve missing camera inputs, apply=false; verify available camera fields with current_viewpoint_info after apply"),
        new("Field of view", "поле зрения|camera field of view|fov", "viewpoint_set_camera",
            ExactCameraInputs +
            "heightField required (perspective vertical radians, 0 < value < pi; orthographic extent in document units); " +
            "resolve missing camera inputs, apply=false; verify heightField with current_viewpoint_info only when available"),
        new("View display settings", "параметры отображения|настройки отображения|освещение|lighting|стиль визуализации|render style|фон|background",
            "get_view_display_settings", "read lighting and renderStyle; background readback unavailable (backgroundReadbackAvailable is false)"),
        new("Set background", "параметры фона|background settings|изменить фон|установить фон|change background", "set_view_display_settings",
            "background required: mode plain with 1 color, graduated with 2 colors, horizon with 4 colors (perspective 3D only); " +
            "colors are #RRGGBB, apply=false; no background readback; backgroundSetterCompleted is setter completion only, verify visually"),
        new("Full lights", "полное освещение", "set_view_display_settings",
            "lighting=full_lights, apply=false; verify lighting with get_view_display_settings after apply"),
        new("Scene lights", "освещение сцены", "set_view_display_settings",
            "lighting=scene_lights, apply=false; verify lighting with get_view_display_settings after apply"),
        new("Headlight", "лобовое освещение|головное освещение|head light", "set_view_display_settings",
            "lighting=headlight, apply=false; verify lighting with get_view_display_settings after apply"),
        new("No lighting", "отключить освещение|без освещения|no lights", "set_view_display_settings",
            "lighting=none, apply=false; verify lighting with get_view_display_settings after apply"),
        new("Full render", "полная визуализация", "set_view_display_settings",
            "renderStyle=full_render, apply=false; verify renderStyle with get_view_display_settings after apply"),
        new("Preview render", "предварительная визуализация|preview", "set_view_display_settings",
            "renderStyle=preview, apply=false; verify renderStyle with get_view_display_settings after apply"),
        new("Hidden line", "со скрытием линий|скрытые линии", "set_view_display_settings",
            "renderStyle=hidden_line, apply=false; verify renderStyle with get_view_display_settings after apply"),
        new("Shaded", "тонированный", "set_view_display_settings",
            "renderStyle=shaded, apply=false; verify renderStyle with get_view_display_settings after apply"),
        new("Wireframe", "каркас", "set_view_display_settings",
            "renderStyle=wireframe, apply=false; verify renderStyle with get_view_display_settings after apply"),
        new("Translate items", "переместить|переместить объекты|move object|translate", "transform_items", "operation=translate, values required (offset mm), apply=false"),
        new("Rotate items", "поворот|поворот объекта|повернуть объект|rotate", "transform_items", "operation=rotate, values, axis and pivotMm required, apply=false"),
        new("Scale items", "масштаб|масштаб объекта|масштабировать|scale", "transform_items", "operation=scale, values and pivotMm required, apply=false"),
        new("Zoom to selection", "масштаб|масштаб по выделению|приблизить выделение|zoom selection|zoom selected|зумировать выбранное",
            "zoom_to_selection", "immediate camera zoom"),
        new("Focus on selection", "фокусирование|фокусировка на объекте|фокус на выделении|фокус на выбранном|центрировать выделение|focus selection",
            "focus_on_selection", "immediate camera centering"),
        new("Fit all", "зумировать все|вписать все|вписать всю модель|показать всю модель|zoom all|zoom extents", "fit_all", "immediate camera fit"),
        Navigation("pan", "pan|панорамирование"),
        Navigation("zoom", "zoom|зум|увеличение|увеличить уменьшить"),
        Navigation("zoom_window", "зумировать окно|zoom window|zoom box|масштаб рамкой|увеличение рамкой"),
        Navigation("orbit", "orbit|орбита"),
        Navigation("free_orbit", "free orbit|свободная орбита"),
        Navigation("constrained_orbit", "constrained orbit|зависимая орбита|ограниченная орбита"),
        Navigation("look_around", "look around|осмотр|осмотреться"),
        Navigation("look_at", "вид на объект|look at|смотреть на|посмотреть на"),
        Navigation("walk", "walk|обход|прогулка"),
        Navigation("fly", "fly|облет|полет|включи облет"),
        new("Perspective projection", "включи перспективу|включить перспективу|перспектива|перспективная проекция|perspective", "viewpoint_set_camera",
            "operation=projection, projection=perspective, apply=false"),
        new("Orthographic projection", "включи ортогональную проекцию|ортографическая проекция|ортогональная проекция|orthographic|ortho", "viewpoint_set_camera",
            "operation=projection, projection=orthographic, apply=false"),
        new("Top view", "посмотри сверху|посмотреть сверху|покажи сверху|вид сверху|сверху|look from above", "viewpoint_set_camera", "operation=top, apply=false"),
        new("Align X", "выровнять по x|выровнять по оси x|align to x|align to x axis", "viewpoint_set_camera", "operation=align_x, apply=false"),
        new("Align Y", "выровнять по y|выровнять по оси y|align to y|align to y axis", "viewpoint_set_camera", "operation=align_y, apply=false"),
        new("Align Z", "выровнять по z|выровнять по оси z|align to z|align to z axis", "viewpoint_set_camera", "operation=align_z, apply=false"),
        new("Straighten view", "выровнять камеру по вертикали|straighten camera|выпрямить вид|выровнять горизонт|straighten", "viewpoint_set_camera", "operation=straighten, apply=false"),
        new("Capture view", "запомни вид|запомни текущий вид|запомнить вид|capture view checkpoint|remember current view|capture current view", "viewpoint_set_camera",
            "operation=capture_view, apply=false (capture on apply; retain checkpointId and host instance)"),
        new("Restore view", "верни прежний вид|верни предыдущий вид|вернуть прежний вид|восстановить вид|restore previous view", "viewpoint_set_camera",
            "operation=restore_view, checkpointId required, apply=false (same host/document/models/view; single use on apply)"),
        new("Snap item", "выполнить привязку элемента|привязка элемента|object snap", "transform_items",
            "operation=snap, pivotMm and values required (explicit anchors, no interactive picking), apply=false"),
        new("List links", "ссылки объекта|гиперссылки объекта|list hyperlinks", "item_hyperlinks", "operation=list, matchHandle required"),
        new("Add link", "добавить ссылку|добавить гиперссылку|add hyperlink", "item_hyperlinks", "operation=add, matchHandle, name and url required, apply=false"),
        new("Edit links", "редактировать ссылки|изменить ссылку|edit hyperlink", "item_hyperlinks",
            "operation=edit, matchHandle, index, expectedName, expectedUrl, name and url required, apply=false"),
        new("Point to point", "от точки к точке|расстояние между точками|измерить расстояние между точками", "measure_points", "operation=distance, points required (coordinates only)"),
        new("Point to many", "от точки до нескольких точек|от точки к нескольким точкам|point to multiple points",
            "measure_points", "operation=many, points required (coordinates only)"),
        new("Point line", "указать линию|цепочка точек|длина ломаной|point string", "measure_points", "operation=path, points required (coordinates only)"),
        new("Accumulate", "суммировать|суммарное расстояние|сумма отрезков", "measure_points", "operation=pairs, points required (coordinates only)"),
        new("Measure angle", "угол|измерить угол|angle", "measure_points", "operation=angle, points required (vertex second, coordinates only)"),
        new("Measure area", "площадь|измерить площадь|area", "measure_points", "operation=area, points required (planar coordinates only)"),
        new("Show all", "показать все|покажи все|unhide all|снять скрытие|сними скрытие|сбросить изоляцию|reset isolation", "show_all", "apply=false"),
        new("Reset required flags", "сделать все необязательными|сделай все необязательными|make all unrequired|clear all required",
            "required_items", "operation=reset_all, apply=false (document)"),
        new("Set required", "обязательный|сделать обязательными|назначить обязательность", "required_items", "operation=set, apply=false (selection)"),
        new("Clear required", "снять обязательность|сделать выбранные необязательными|make selected items unrequired|unrequired", "required_items", "operation=clear, apply=false (selection)"),
        new("Reset clash isolation", "сбросить изоляцию коллизии|сбросить изоляцию|reset isolation|clear clash isolation", "clash_reset_isolation", "apply=false"),
        new("Fit Selection", "вписать выбранное|вписать выделенное|сечение по выделению|сделай сечение по выделению|сделать сечение по выделению|" +
            "fit to selection|section around selection|fit section box to selection|om section fit selection",
            "section_box", "operation=fit_selection, apply=false (uses current selection at each call, verify readbackMatches after apply)"),
        new("Set section box", "create section box|создать сечение|включить сечение|section box|box|параллелепипед|секущий параллелепипед",
            "section_box", "operation=set, box or min/max required, apply=false"),
        new("Set section planes", "создать сечение|включить сечение|секущие плоскости|section planes|set section plane|plane|planes|плоскость|плоскости",
            "section_planes", "operation=set, planes required, apply=false"),
        new("Plane settings", "section plane settings|параметры плоскости|параметры секущей плоскости|настройки плоскости|секущая плоскость", "section_planes", "operation=get"),
        new("Link section planes", "link planes|связать плоскости|связать секущие плоскости",
            "section_planes", "operation=set, linked=true, apply=false (check active plane mode first)"),
        new("Unlink section planes", "unlink planes|разъединить плоскости|отвязать плоскости|отвязать секущие плоскости",
            "section_planes", "operation=set, linked=false, apply=false (check active plane mode first)"),
        Plane("top", "align top|align to top|выровнять по верху|верхняя плоскость"),
        Plane("bottom", "align bottom|align to bottom|выровнять по низу|нижняя плоскость"),
        Plane("north", "align back|align to back|выровнять по задней стороне|северная плоскость"),
        Plane("south", "align front|align to front|выровнять по передней стороне|южная плоскость"),
        Plane("east", "align right|align to right|выровнять по правой стороне|восточная плоскость"),
        Plane("west", "align left|align to left|выровнять по левой стороне|западная плоскость"),
        new("Clear section", "отключить сечение|снять сечение|убрать сечение|clear section box|disable sectioning", "section_box", "operation=clear, apply=false"),
        new("Clear selection", "сними выделение|снять выделение|очистить выделение|deselect all|deselect", "select_items", "clear=true (immediate)"),
        new("Select all", "выдели все|выделить все|выбрать все", "select_items", "mode=all (immediate)"),
        new("Invert selection", "инвертировать выбор|инвертировать выделение|invert", "select_items", "mode=invert (immediate)"),
        new("Save selection", "сохранить выбор|сохрани выделение", "create_selection_set", "name required, apply=false"),
        new("Select instances", "выбрать экземпляры|выделить экземпляры|выбрать все экземпляры|select all instances|instances",
            "select_items", "mode=instances (current selection, immediate)"),
        new("Select same name", "то же имя|такое же имя|выбрать по имени выделенного|с тем же именем|same name",
            "select_items", "mode=same_name (current selection, immediate)"),
        new("Select same type", "тот же тип|такой же тип|выбрать по типу выделенного|того же типа|same type",
            "select_items", "mode=same_type (current selection, immediate)"),
        new("Hide selected", "скрыть выбранные|скрыть выделенные|скрыть", "hide_selected", "apply=false"),
        new("Hide unselected", "скрыть невыбранные|скрыть невыделенные|изолировать выделение|isolate selection", "hide_unselected", "apply=false"),
        new("Undo", "отмена|отменить|отменить действие|шаг назад", "document_action", "operation=undo, apply=false (check historyEntry and previewId)"),
        new("Redo", "повторить|повторить действие|вернуть действие", "document_action", "operation=redo, apply=false (check historyEntry and previewId)"),
        new("New document", "новый документ|новый файл|создать файл|создать документ|new", "document_action", "operation=new, apply=false (replaces document, requires previewId)"),
        new("Open document", "открыть|открыть файл|открыть модель|open|open file", "document_action", "operation=open, path required, apply=false (replaces document, requires previewId)"),
        new("Save document", "сохранить|сохранить файл|сохранить документ|save", "save_document", "immediate, only on explicit request"),
        new("Append files", "добавить|добавить файл|добавить файлы|добавь файл|добавить модель|append|append file",
            "model_files", "operation=append, paths required, apply=false (inspect previewId)"),
        new("Merge files", "объединить|объединить модели|объединить файлы|слияние|merge|merge file",
            "model_files", "operation=merge, paths required, apply=false (inspect previewId)"),
        new("Refresh document", "обновить|обновить модель|обновить файл|refresh", "refresh_document"),
        new("Save document as", "сохранить как|сохрани как|save as", "save_document_as", "path required"),
        new("Reset transforms", "сбросить преобразования|сброс преобразования|сброс преобразований|reset transformations",
            "reset_item_overrides", "operation=transforms, choose scope=selection or document, apply=false"),
        new("Reset hyperlinks", "сбросить ссылки|сброс ссылок|reset links|сбросить гиперссылки",
            "reset_item_overrides", "operation=hyperlinks, choose scope=selection or document, apply=false"),
        new("Reset all transforms", "сбросить все преобразования|сброс преобразований всей модели", "reset_item_overrides", "operation=transforms, scope=document, apply=false"),
        new("Reset all hyperlinks", "сбросить все ссылки|сбросить все гиперссылки|reset all links", "reset_item_overrides", "operation=hyperlinks, scope=document, apply=false"),
        new("Selection resolution", "разрешение выбора|уровень выбора|разрешение выделения", "selection_resolution", "mode=get"),
        new("Selection resolution file", "уровень выбора файл|разрешение выбора файл", "selection_resolution", "mode=file, apply=false"),
        new("Selection resolution layer", "уровень выбора слой|разрешение выбора слой", "selection_resolution", "mode=layer, apply=false"),
        new("Selection resolution first object", "первый объект|first object", "selection_resolution", "mode=first_object, apply=false"),
        new("Selection resolution last unique", "последний уникальный|последний уникальный объект|last unique", "selection_resolution", "mode=last_unique, apply=false"),
        new("Selection resolution last object", "последний объект|last object", "selection_resolution", "mode=last_object, apply=false"),
        new("Selection resolution geometry", "уровень выбора геометрия|разрешение выбора геометрия", "selection_resolution", "mode=geometry, apply=false"),
        new("Grid systems", "системы сеток|уровни|уровни сетки|покажи уровни|grid levels|list grid systems|levels", "get_view_display_settings"),
        new("Above and below", "выше и ниже|aboveandbelow|сетки выше и ниже", "set_view_display_settings",
            "grids={mode: AboveAndBelow, systemId: ID}, apply=false"),
        new("Above", "выше|сетки выше", "set_view_display_settings", "grids={mode: Above, systemId: ID}, apply=false"),
        new("Below", "ниже|сетки ниже", "set_view_display_settings", "grids={mode: Below, systemId: ID}, apply=false"),
        new("All", "все|все уровни|покажи все уровни|all levels|все сетки", "set_view_display_settings", "grids={mode: All, systemId: ID}, apply=false"),
        new("Locked", "fixed|fixed level|фиксиров|фиксированный|зафиксированный|заблокировано|сетки фиксированный", "set_view_display_settings",
            "grids={mode: Locked, systemId: ID, lockedLevelId: ID}, apply=false"),
    ];

    private static Entry Plane(string direction, string aliases) =>
        new(direction + " plane", aliases, "section_planes",
            "operation=set, planes=[{index: 1-6, direction: " + direction + ", point (document units) or fromSelection: max/min}], " +
            "apply=false (document axes, confirm cut side and plane index first)");

    private static Entry Navigation(string mode, string aliases) =>
        new("Navigation " + mode, aliases, "set_view_display_settings",
            "navigation=" + mode + ", apply=false (select native tool only; does not move the camera)");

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
            e.Labels.Contains(text)).ToList();
        if (text is "сброс" or "сбросить" or "сбрось" or "сбросить все" or "сбрось все" or "reset" or "reset all")
            matches.AddRange(Entries.Where(e => e.Action.StartsWith("Reset ") || e.Action is "Show all" or "Clear section"));
        if (text is "сбросить раскраску" or "сбросить все цвета" or "сбросить внешний вид" or "reset colors"
            or "appearance" or "reset appearance" or "reset transparency" or "сбросить прозрачность" or "сброс внешнего вида" or "сбросить цвет")
            matches = Entries.Where(e => e.Tool == "reset_appearance").ToList();

        if (text is "преобразования" or "transforms")
            matches = Entries.Where(e => e.Tool == "transform_items" || e.Action == "Reset all transforms").ToList();
        if (text is "ссылки" or "links")
            matches = Entries.Where(e => e.Tool == "item_hyperlinks" || e.Action == "Reset all hyperlinks").ToList();

        return matches.Select(e =>
        {
            var group = McpToolProfile.Sets.FirstOrDefault(pair => pair.Value.Contains(e.Tool)).Key;
            var status = e.Tool == null ? "not_implemented" : !readOnly.IsAllowed(e.Tool) ? "read_only"
                : !active.Contains(e.Tool) ? "profile_excluded" : "available";
            return new ActionInfo(e.Action, status, e.Tool, group, status == "available" ? e.Parameters : null);
        }).ToArray();
    }
}
