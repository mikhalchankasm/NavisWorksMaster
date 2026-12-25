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
}
