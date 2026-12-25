using NavisHelper.McpServer.Services;
using NavisHelper.McpServer.Tools;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class NativeActionTests
{
    private static NativeActionTools.ActionInfo[] Find(string query, string profile = "all", bool readOnly = false)
    {
        var methods = McpReadOnlyMode.RegisteredToolMethods().ToList();
        var active = McpToolProfile.Resolve(profile, methods.Select(McpReadOnlyMode.ToolName).ToList());
        Assert.Contains("find_navisworks_action", active.ToolNames);
        return NativeActionTools.Search(query, active.ToolNames, new McpReadOnlyMode(readOnly, methods));
    }

    [Theory]
    [InlineData("Сбросить временную раскраску")]
    [InlineData("reset temporary appearance")]
    [InlineData("Убери временную окраску, оставь постоянную")]
    public void TemporaryAppearanceIsNotAPermanentReset(string text)
    {
        var entry = Assert.Single(Find(text));
        Assert.Equal("available", entry.Status);
        Assert.Equal("reset_appearance", entry.Tool);
        Assert.Contains("resetAllTemporary=true", entry.Parameters);
        Assert.Contains("apply=false", entry.Parameters);
    }

    [Theory]
    [InlineData("core", false, "profile_excluded")]
    [InlineData("all", true, "read_only")]
    [InlineData("clash,-meta", true, "read_only")]
    public void HiddenActionsDoNotSupplyArguments(string profile, bool readOnly, string status)
    {
        var entry = Assert.Single(Find("temporary appearance", profile, readOnly));
        Assert.Equal("reports", entry.Group);
        Assert.Equal(status, entry.Status);
        Assert.Null(entry.Parameters);
    }

    [Theory]
    [InlineData("all", false, "available")]
    [InlineData("view", false, "available")]
    [InlineData("core", false, "available")]
    [InlineData("sections", false, "profile_excluded")]
    [InlineData("all", true, "read_only")]
    public void CameraPreviewRespectsProfiles(string profile, bool readOnly, string status)
    {
        foreach (var label in new[] { "Посмотри сверху", "Top view", "Perspective projection", "перспективная проекция",
            "Orthographic projection", "ортографическая проекция", "Align X", "выровнять по y", "Align Z", "выпрямить вид" })
        {
            var entry = Assert.Single(Find(label, profile, readOnly));
            Assert.Equal("viewpoint_set_camera", entry.Tool);
            Assert.Equal("view", entry.Group);
            Assert.Equal(status, entry.Status);
            if (status == "available") Assert.Contains("apply=false", entry.Parameters);
            else Assert.Null(entry.Parameters);
        }
        if (status == "available") Assert.Contains("operation=top", Assert.Single(Find("Посмотри сверху", profile)).Parameters);
    }

    [Fact]
    public void UnknownAndAmbiguousQueriesDoNotChooseOneAction()
    {
        Assert.Empty(Find("unmapped action"));
        Assert.Empty(Find("Reset camera"));
        Assert.Contains("operation=set", Assert.Single(Find("Create section box")).Parameters);
        Assert.Contains("operation=set", Assert.Single(Find("section box")).Parameters);
        Assert.Equal(2, Find("сбросить изоляцию").Length);
        Assert.Equal("show_all", Assert.Single(Find("сними скрытие")).Tool);
        Assert.Equal("required_items", Assert.Single(Find("сделай все необязательными")).Tool);
        Assert.Empty(Find("do not reset temporary appearance"));
        Assert.Contains("operation=clear", Assert.Single(Find("Make selected items unrequired")).Parameters);
        Assert.Contains("useSelection", Assert.Single(Find("Reset permanent appearance, keep temporary appearance")).Parameters);
        Assert.Equal(3, Find("Reset transparency").Length);
        Assert.Empty(Find("refreshing page"));
        Assert.Empty(Find("blink"));
        Assert.Empty(Find("не делай сечение по выделению"));
        Assert.DoesNotContain(Find("сверху"), e => e.Tool == "section_planes");
        Assert.DoesNotContain(Find("back"), e => e.Tool == "section_planes");
        Assert.Equal("Set required", Assert.Single(Find("Set required")).Action);
        Assert.Equal("Clear selection", Assert.Single(Find("Deselect all")).Action);
        Assert.True(Find("сбросить всё").Length > 1);
        Assert.Throws<ArgumentException>(() => Find(" "));
        Assert.Throws<ArgumentException>(() => Find(new string('x', 257)));
        Assert.Equal("show_all", Assert.Single(Find("Показать всё")).Tool);
        Assert.Equal("required_items", Assert.Single(Find("Сделать все необязательными")).Tool);
    }

    [Theory]
    [InlineData("Сбросить постоянную окраску всей модели", "reset_appearance", "resetAllPermanent=true")]
    [InlineData("Добавить файл", "model_files", "operation=append")]
    [InlineData("Добавить", "model_files", "operation=append")]
    [InlineData("Объединить", "model_files", "operation=merge")]
    [InlineData("Выбрать все экземпляры", "select_items", "mode=instances")]
    [InlineData("Сброс преобразования", "reset_item_overrides", "operation=transforms")]
    [InlineData("Сбросить ссылки", "reset_item_overrides", "operation=hyperlinks")]
    [InlineData("Merge", "model_files", "operation=merge")]
    [InlineData("Отменить", "document_action", "operation=undo")]
    [InlineData("Redo", "document_action", "operation=redo")]
    [InlineData("Открыть файл", "document_action", "operation=open")]
    [InlineData("New", "document_action", "operation=new")]
    [InlineData("Сбросить все ссылки", "reset_item_overrides", "scope=document")]
    [InlineData("Сбросить преобразования", "reset_item_overrides", "choose scope")]
    [InlineData("Выбрать экземпляры", "select_items", "mode=instances")]
    [InlineData("С тем же именем", "select_items", "mode=same_name")]
    [InlineData("Same type", "select_items", "mode=same_type")]
    [InlineData("Последний уникальный", "selection_resolution", "mode=last_unique")]
    public void NativeLabelsRouteToSpecificOperations(string label, string tool, string hint)
    {
        var result = Assert.Single(Find(label));
        Assert.Equal("available", result.Status);
        Assert.Equal(tool, result.Tool);
        Assert.Contains(hint, result.Parameters);
        Assert.Equal("read_only", Assert.Single(Find(label, "all", true)).Status);
    }

    [Fact]
    public void GenericSectionOffersBothToolsAndCoreDoesNotAdvertiseImport()
    {
        Assert.Equal(new[] { "section_box", "section_planes" }, Find("создать сечение").Select(a => a.Tool));
        Assert.Equal("profile_excluded", Assert.Single(Find("Append", "core")).Status);
        Assert.Equal(7, NativeActionTools.Entries.Count(e => e.Tool == "selection_resolution"));
    }

    [Theory]
    [InlineData("Вписать выбранное", "section_box", "operation=fit_selection")]
    [InlineData("Fit Selection", "section_box", "operation=fit_selection")]
    [InlineData("Параллелепипед", "section_box", "operation=set")]
    [InlineData("Box", "section_box", "operation=set")]
    [InlineData("Плоскость", "section_planes", "planes required")]
    [InlineData("Plane", "section_planes", "planes required")]
    [InlineData("Параметры плоскости", "section_planes", "operation=get")]
    [InlineData("Plane Settings", "section_planes", "operation=get")]
    [InlineData("Связать плоскости", "section_planes", "linked=true")]
    [InlineData("Link Planes", "section_planes", "linked=true")]
    [InlineData("Отвязать плоскости", "section_planes", "linked=false")]
    [InlineData("Unlink Planes", "section_planes", "linked=false")]
    [InlineData("Сделай сечение по выделению!", "section_box", "operation=fit_selection")]
    [InlineData("Fit section box to selection", "section_box", "operation=fit_selection")]
    [InlineData("OM_SECTION_FIT_SELECTION", "section_box", "operation=fit_selection")]
    [InlineData("Плоскости", "section_planes", "planes required")]
    [InlineData("Параметры секущей плоскости", "section_planes", "operation=get")]
    [InlineData("Связать секущие плоскости", "section_planes", "linked=true")]
    [InlineData("Выровнять по верху", "section_planes", "direction: top")]
    [InlineData("Align to top", "section_planes", "direction: top")]
    [InlineData("Выровнять по низу", "section_planes", "direction: bottom")]
    [InlineData("Align to bottom", "section_planes", "direction: bottom")]
    [InlineData("Выровнять по передней стороне", "section_planes", "direction: south")]
    [InlineData("Align to front", "section_planes", "direction: south")]
    [InlineData("Выровнять по задней стороне", "section_planes", "direction: north")]
    [InlineData("Align to back", "section_planes", "direction: north")]
    [InlineData("Выровнять по правой стороне", "section_planes", "direction: east")]
    [InlineData("Align to right", "section_planes", "direction: east")]
    [InlineData("Выровнять по левой стороне", "section_planes", "direction: west")]
    [InlineData("Align to left", "section_planes", "direction: west")]
    public void SectionActionsResolveWithScopedHintsAndSuppressUnavailableParameters(string label, string tool, string hint)
    {
        var entry = Assert.Single(Find(label));
        Assert.Equal("available", entry.Status);
        Assert.Equal("sections", entry.Group);
        Assert.Equal(tool, entry.Tool);
        Assert.Contains(hint, entry.Parameters);
        if (hint != "operation=get") Assert.Contains("apply=false", entry.Parameters);
        foreach (var (profile, readOnly, status) in new[]
        {
            ("core", false, "profile_excluded"), ("all", true, "read_only"), ("core", true, "read_only"),
        })
        {
            var unavailable = Assert.Single(Find(label, profile, readOnly));
            Assert.Equal(tool, unavailable.Tool);
            Assert.Equal(status, unavailable.Status);
            Assert.Null(unavailable.Parameters);
        }
    }

    [Theory]
    [InlineData("Текущая точка обзора", "current_viewpoint_info", "missing fields remain unknown")]
    [InlineData("Current viewpoint", "current_viewpoint_info", "missing fields remain unknown")]
    [InlineData("Сохранить точку обзора", "create_viewpoint", "name required")]
    [InlineData("Save viewpoint", "create_viewpoint", "name required")]
    [InlineData("Сохраненные точки обзора", "list_saved_viewpoints", "includeItemIds=true")]
    [InlineData("Saved viewpoints", "list_saved_viewpoints", "includeItemIds=true")]
    [InlineData("Активировать сохраненную точку обзора", "activate_saved_viewpoint", "pathOrName required")]
    [InlineData("Activate saved viewpoint", "activate_saved_viewpoint", "pathOrName required")]
    [InlineData("Управление сохраненными точками обзора", "saved_viewpoints_manage", "choose operation:")]
    [InlineData("Manage saved viewpoints", "saved_viewpoints_manage", "choose operation:")]
    [InlineData("Переименовать точку обзора", "saved_viewpoints_manage", "operation=rename")]
    [InlineData("Rename saved viewpoint", "saved_viewpoints_manage", "operation=rename")]
    [InlineData("Удалить точку обзора", "saved_viewpoints_manage", "operation=delete")]
    [InlineData("Delete saved viewpoint", "saved_viewpoints_manage", "operation=delete")]
    [InlineData("Переместить точку обзора", "saved_viewpoints_manage", "operation=move")]
    [InlineData("Move saved viewpoint", "saved_viewpoints_manage", "operation=move")]
    [InlineData("Редактировать текущую точку обзора", "viewpoint_set_camera", "inspect current_viewpoint_info first")]
    [InlineData("Edit current viewpoint", "viewpoint_set_camera", "inspect current_viewpoint_info first")]
    [InlineData("Параметры фона", "set_view_display_settings", "background required")]
    [InlineData("Управление точками обзора", "saved_viewpoints_manage", "choose operation")]
    [InlineData("Поле зрения", "viewpoint_set_camera", "heightField required")]
    [InlineData("Field of view", "viewpoint_set_camera", "heightField required")]
    [InlineData("Освещение", "get_view_display_settings", "read lighting and renderStyle")]
    [InlineData("Lighting", "get_view_display_settings", "read lighting and renderStyle")]
    [InlineData("Стиль визуализации", "get_view_display_settings", "read lighting and renderStyle")]
    [InlineData("Render style", "get_view_display_settings", "read lighting and renderStyle")]
    [InlineData("Фон", "get_view_display_settings", "background readback unavailable")]
    [InlineData("Background", "get_view_display_settings", "background readback unavailable")]
    [InlineData("Изменить фон", "set_view_display_settings", "background required")]
    [InlineData("Set background", "set_view_display_settings", "background required")]
    [InlineData("Полное освещение", "set_view_display_settings", "lighting=full_lights")]
    [InlineData("Full lights", "set_view_display_settings", "lighting=full_lights")]
    [InlineData("Освещение сцены", "set_view_display_settings", "lighting=scene_lights")]
    [InlineData("Scene lights", "set_view_display_settings", "lighting=scene_lights")]
    [InlineData("Лобовое освещение", "set_view_display_settings", "lighting=headlight")]
    [InlineData("Head Light", "set_view_display_settings", "lighting=headlight")]
    [InlineData("Отключить освещение", "set_view_display_settings", "lighting=none")]
    [InlineData("No lights", "set_view_display_settings", "lighting=none")]
    [InlineData("Полная визуализация", "set_view_display_settings", "renderStyle=full_render")]
    [InlineData("Full render", "set_view_display_settings", "renderStyle=full_render")]
    [InlineData("Предварительная визуализация", "set_view_display_settings", "renderStyle=preview")]
    [InlineData("Preview", "set_view_display_settings", "renderStyle=preview")]
    [InlineData("Со скрытием линий", "set_view_display_settings", "renderStyle=hidden_line")]
    [InlineData("Hidden line", "set_view_display_settings", "renderStyle=hidden_line")]
    [InlineData("Тонированный", "set_view_display_settings", "renderStyle=shaded")]
    [InlineData("Shaded", "set_view_display_settings", "renderStyle=shaded")]
    [InlineData("Каркас", "set_view_display_settings", "renderStyle=wireframe")]
    [InlineData("Wireframe", "set_view_display_settings", "renderStyle=wireframe")]
    public void ViewDisplayLabelsRouteAndRespectAvailability(string label, string tool, string hint)
    {
        var entry = Assert.Single(Find(label));
        var inspection = tool is "current_viewpoint_info" or "list_saved_viewpoints" or "get_view_display_settings";
        Assert.Equal(tool, entry.Tool);
        Assert.Equal("available", entry.Status);
        Assert.Equal(tool == "saved_viewpoints_manage" ? "viewpoints" : "view", entry.Group);
        Assert.Contains(hint, entry.Parameters);
        if (inspection) Assert.DoesNotContain("apply=", entry.Parameters);
        else Assert.Contains("apply=false", entry.Parameters);
        var restricted = Assert.Single(Find(label, "all", true));
        Assert.Equal(inspection ? "available" : "read_only", restricted.Status);
        if (inspection) Assert.Equal(entry.Parameters, restricted.Parameters);
        else Assert.Null(restricted.Parameters);
        foreach (var readOnly in new[] { false, true })
        {
            var excluded = Assert.Single(Find(label, "all,-view,-viewpoints", readOnly));
            Assert.Equal(tool, excluded.Tool);
            Assert.Equal(readOnly && !inspection ? "read_only" : "profile_excluded", excluded.Status);
            Assert.Null(excluded.Parameters);
        }
    }

    [Theory]
    [InlineData("Редактировать текущую точку обзора")]
    [InlineData("Поле зрения")]
    public void ViewDisplayCameraHintsRequireCompleteInputsAndOnlyAvailableReadback(string label)
    {
        var hint = Assert.Single(Find(label)).Parameters;
        Assert.Contains("position, up and projection required", hint);
        Assert.Contains("exactly one target or direction", hint);
        Assert.Contains("resolve missing camera inputs", hint);
        if (label != "Поле зрения") return;
        Assert.Contains("perspective vertical radians, 0 < value < pi", hint);
        Assert.Contains("orthographic extent in document units", hint);
        Assert.Contains("verify heightField with current_viewpoint_info only when available", hint);
    }

    [Fact]
    public void ViewDisplayVerificationHintsDoNotClaimBackgroundReadback()
    {
        var save = Assert.Single(Find("Сохранить точку обзора")).Parameters;
        Assert.Contains("apply=false (preview)", save);
        Assert.Contains("verify with list_saved_viewpoints after apply", save);
        var background = Assert.Single(Find("Изменить фон")).Parameters;
        Assert.Contains("plain with 1 color, graduated with 2 colors, horizon with 4 colors", background);
        Assert.Contains("perspective 3D only", background);
        Assert.Contains("#RRGGBB", background);
        Assert.Contains("no background readback", background);
        Assert.Contains("backgroundSetterCompleted is setter completion only, verify visually", background);
        foreach (var label in new[] { "Full lights", "Scene lights", "Headlight", "No lights",
            "Full render", "Preview", "Hidden line", "Shaded", "Wireframe" })
            Assert.Contains("with get_view_display_settings after apply", Assert.Single(Find(label)).Parameters);
    }

    [Fact]
    public void ViewDisplayAmbiguityAndLongerRequestsDoNotChooseAMutation()
    {
        foreach (var label in new[] { "Точка обзора", "Viewpoint" })
            Assert.Equal(new[] { "current_viewpoint_info", "list_saved_viewpoints" }, Find(label).Select(e => e.Tool));
        foreach (var label in new[] { "Вид", "View", "Изменить точку обзора", "Edit viewpoint", "Не сохранять точку обзора",
            "Do not save viewpoint", "Полное освещение и каркас", "Shaded or wireframe", "Set field of view to 60" })
            Assert.Empty(Find(label));
        Assert.DoesNotContain("operation=", Assert.Single(Find("Manage saved viewpoints")).Parameters);
    }

    [Theory]
    [InlineData("Сравнение", "compare_items", "leftHandle")]
    [InlineData("Поверхности", "set_view_display_settings", "triangles")]
    [InlineData("Линии", "set_view_display_settings", "lines")]
    [InlineData("Точки", "set_view_display_settings", "points")]
    [InlineData("Точки привязки", "set_view_display_settings", "snapPoints")]
    [InlineData("Текст", "set_view_display_settings", "text")]
    [InlineData("От точки к точке", "measure_points", "operation=distance")]
    [InlineData("От точки до нескольких точек", "measure_points", "operation=many")]
    [InlineData("Указать линию", "measure_points", "operation=path")]
    [InlineData("Суммировать", "measure_points", "operation=pairs")]
    [InlineData("Угол", "measure_points", "operation=angle")]
    [InlineData("Площадь", "measure_points", "operation=area")]
    [InlineData("Переместить", "transform_items", "operation=translate")]
    [InlineData("Поворот", "transform_items", "operation=rotate")]
    [InlineData("Масштаб", "transform_items", "operation=scale")]
    [InlineData("Выполнить привязку элемента", "transform_items", "operation=snap")]
    [InlineData("Добавить ссылку", "item_hyperlinks", "operation=add")]
    [InlineData("Редактировать ссылки", "item_hyperlinks", "operation=edit")]
    public void WaveTwoLabelsHaveScopedHints(string label, string tool, string hint)
    {
        var result = Assert.Single(Find(label), x => x.Tool == tool);
        Assert.Contains(hint, result.Parameters);
        Assert.Equal("available", result.Status);
        var filtered = Assert.Single(Find(label, "all", true), x => x.Tool == tool);
        Assert.Equal(tool == "measure_points" ? "available" : "read_only", filtered.Status);
        if (label == "Масштаб") Assert.Equal(new[] { "transform_items", "zoom_to_selection" }, Find(label).Select(item => item.Tool));
    }

    [Theory]
    [InlineData("Преобразования", "transform_items", "operation=transforms")]
    [InlineData("Ссылки", "item_hyperlinks", "operation=hyperlinks")]
    public void UnqualifiedRibbonNounsOfferAlternativesToDocumentReset(string label, string alternative, string reset)
    {
        var matches = Find(label);
        Assert.Contains(matches, item => item.Tool == alternative);
        var entry = Assert.Single(matches, item => item.Tool == "reset_item_overrides");
        Assert.Contains(reset, entry.Parameters);
        Assert.Contains("scope=document", entry.Parameters);
        Assert.Contains("apply=false", entry.Parameters);
    }

    [Fact]
    public void MappedToolsAreRegistered()
    {
        var methods = McpReadOnlyMode.RegisteredToolMethods().ToDictionary(McpReadOnlyMode.ToolName);
        foreach (var entry in NativeActionTools.Entries.Where(e => e.Tool != null))
        {
            Assert.Contains(entry.Tool, methods.Keys);
            var tool = ModelContextProtocol.Server.McpServerTool.Create(methods[entry.Tool], _ => throw new InvalidOperationException());
            var properties = tool.ProtocolTool.InputSchema.GetProperty("properties");
            if (entry.Parameters.Contains("box or min/max"))
                foreach (var name in new[] { "box", "min", "max" })
                    Assert.True(properties.TryGetProperty(name, out _), entry.Action + " " + name);
            foreach (System.Text.RegularExpressions.Match hint in System.Text.RegularExpressions.Regex.Matches(
                entry.Parameters, @"\b([a-zA-Z]+)(?:=| required)"))
                Assert.True(properties.TryGetProperty(hint.Groups[1].Value, out _), entry.Action + " " + hint.Value);
        }
    }

    [Theory]
    [InlineData("Системы сеток")]
    [InlineData("Уровни")]
    [InlineData("Grid systems")]
    [InlineData("Levels")]
    public void GridReaderRespectsProfilesAndRemainsAvailableReadOnly(string label)
    {
        Assert.Equal("get_view_display_settings", Assert.Single(Find(label, "view", true)).Tool);
        Assert.Equal("available", Assert.Single(Find(label, "core", true)).Status);
        var excluded = Assert.Single(Find(label, "clash"));
        Assert.Equal("profile_excluded", excluded.Status);
        Assert.Null(excluded.Parameters);
    }

    [Theory]
    [InlineData("Выше и ниже", "Above and below", "AboveAndBelow")]
    [InlineData("Выше", "Above", "Above")]
    [InlineData("Ниже", "Below", "Below")]
    [InlineData("Все", "All", "All")]
    [InlineData("Фиксированный", "Locked", "Locked")]
    [InlineData("Фиксиров", "Fixed", "Locked")]
    public void GridModesOfferPreviewRoutesAndReportLimitedProfiles(string russian, string english, string mode)
    {
        foreach (var label in new[] { russian, english })
        {
            var entry = Assert.Single(Find(label, "view"));
            Assert.Equal("set_view_display_settings", entry.Tool);
            Assert.Contains("mode: " + mode, entry.Parameters);
            Assert.Contains("apply=false", entry.Parameters);
            if (mode == "Locked") Assert.Contains("lockedLevelId", entry.Parameters);
            Assert.Equal("read_only", Assert.Single(Find(label, "view", true)).Status);
            Assert.Null(Assert.Single(Find(label, "view", true)).Parameters);
            Assert.Equal("profile_excluded", Assert.Single(Find(label, "clash")).Status);
            Assert.Null(Assert.Single(Find(label, "clash")).Parameters);
        }
    }

    [Theory]
    [InlineData("Pan", "pan")]
    [InlineData("Панорамирование", "pan")]
    [InlineData("Zoom", "zoom")]
    [InlineData("Зум", "zoom")]
    [InlineData("Zoom Window", "zoom_window")]
    [InlineData("Масштаб рамкой", "zoom_window")]
    [InlineData("Орбита", "orbit")]
    [InlineData("Orbit", "orbit")]
    [InlineData("Free Orbit", "free_orbit")]
    [InlineData("Свободная орбита", "free_orbit")]
    [InlineData("Constrained Orbit", "constrained_orbit")]
    [InlineData("Зависимая орбита", "constrained_orbit")]
    [InlineData("Look Around", "look_around")]
    [InlineData("Осмотр", "look_around")]
    [InlineData("Look At", "look_at")]
    [InlineData("Смотреть на", "look_at")]
    [InlineData("Обход", "walk")]
    [InlineData("Walk", "walk")]
    [InlineData("Fly", "fly")]
    [InlineData("Полёт", "fly")]
    public void NavigationLabelsOfferDistinctProfileAwarePreviews(string label, string mode)
    {
        foreach (var profile in new[] { "all", "core", "view" })
        {
            var entry = Assert.Single(Find(label, profile));
            Assert.Equal("available", entry.Status);
            Assert.Equal("view", entry.Group);
            Assert.Equal("set_view_display_settings", entry.Tool);
            Assert.Contains("navigation=" + mode + ",", entry.Parameters);
            Assert.Contains("apply=false", entry.Parameters);
        }
        foreach (var (profile, readOnly, status) in new[] { ("clash", false, "profile_excluded"), ("all", true, "read_only") })
        {
            var entry = Assert.Single(Find(label, profile, readOnly));
            Assert.Equal(status, entry.Status);
            Assert.Null(entry.Parameters);
        }
    }

    [Theory]
    [InlineData("Zoom to selection", "zoom_to_selection")]
    [InlineData("Масштаб по выделению", "zoom_to_selection")]
    [InlineData("Focus on selection", "focus_on_selection")]
    [InlineData("Фокус на выделении", "focus_on_selection")]
    [InlineData("Fit all", "fit_all")]
    [InlineData("Вписать всё", "fit_all")]
    public void NavigationCameraActionsKeepDirectRoutes(string label, string tool)
    {
        var entry = Assert.Single(Find(label, "view"));
        Assert.Equal("available", entry.Status);
        Assert.Equal(tool, entry.Tool);
        Assert.Contains("immediate camera", entry.Parameters);
        Assert.DoesNotContain("navigation=", entry.Parameters);
        var unavailable = Assert.Single(Find(label, "all", true));
        Assert.Equal("read_only", unavailable.Status);
        Assert.Null(unavailable.Parameters);
    }
}
