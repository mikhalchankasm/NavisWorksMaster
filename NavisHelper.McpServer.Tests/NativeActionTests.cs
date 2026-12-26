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
    [InlineData("Свойства", "selection_property_report", "itemLimit=100", true)]
    [InlineData("Properties", "selection_property_report", "current selection", true)]
    [InlineData("Быстрые свойства", "selection_property_report", "propertyLimitPerItem=50", true)]
    [InlineData("Quick properties", "selection_property_report", "not native hover configuration", true)]
    [InlineData("Отчет по свойствам", "selection_property_report", "nextOffset", true)]
    [InlineData("Property report", "selection_property_report", "rowLimit=10000", true)]
    [InlineData("Экспорт свойств", "selection_export_properties", "csv, xlsx, html or eml", false)]
    [InlineData("Export properties", "selection_export_properties", "current selection only", false)]
    [InlineData("Экспорт свойств в Excel", "selection_export_properties", "apply=false", false)]
    [InlineData("Тесты Clash Detective", "clash_list_tests", "never runs tests", true)]
    [InlineData("Clash tests", "clash_list_tests", "includeStatusCounts=true", true)]
    [InlineData("Clash Detective tests", "clash_list_tests", "read-only existing tests", true)]
    [InlineData("Результаты коллизий", "clash_list_results", "includeAllStatuses=true", true)]
    [InlineData("Clash results", "clash_list_results", "nextResultOffset", true)]
    [InlineData("Clash Detective results", "clash_list_results", "read-only existing results", true)]
    [InlineData("Просмотреть комментарии коллизий", "clash_list_results", "includeComments=true", true)]
    [InlineData("View clash comments", "clash_list_results", "up to 20 latest per result", true)]
    [InlineData("Комментарии точек обзора", "list_saved_viewpoints", "includeComments=true", true)]
    [InlineData("Viewpoint comments", "list_saved_viewpoints", "no activation", true)]
    [InlineData("Поиск комментариев точек обзора", "list_saved_viewpoints", "canonical unsigned decimal string", true)]
    [InlineData("Search viewpoint comments", "list_saved_viewpoints", "matchedItemCount", true)]
    [InlineData("Поиск комментариев коллизий", "clash_list_results", "commentContains required", true)]
    [InlineData("Search clash comments", "clash_list_results", "matchingCommentCount", true)]
    [InlineData("Наборы поисковых запросов", "transfer_selection_sets", "includeSearchSets=true", false)]
    [InlineData("Переслать", "selection_export_properties", "format=eml", false)]
    [InlineData("Forward", "selection_export_properties", "no email dispatch", false)]
    [InlineData("Подготовь письмо со свойствами", "selection_export_properties", "unsent EML", false)]
    [InlineData("Export properties to EML", "selection_export_properties", "outputPath required (.eml)", false)]
    [InlineData("Печатный отчет по свойствам", "selection_export_properties", "format=html", false)]
    [InlineData("Print property report", "selection_export_properties", "no printer submission", false)]
    [InlineData("Экспорт свойств в HTML", "selection_export_properties", "outputPath required (.html)", false)]
    [InlineData("Печать", "print_current_view", "confirmedPrinterName", false)]
    [InlineData("Print", "print_current_view", "never proves printed pages", false)]
    [InlineData("3D DWF/DWFx", "save_document_as", "DWF subset", false)]
    [InlineData("Export DWF", "save_document_as", "exportDwf=true", false)]
    [InlineData("TimeLiner", "timeliner_list_tasks", "read-only TimeLiner schedule", true)]
    [InlineData("Таймлайнер", "timeliner_list_tasks", "offset=0, limit=100", true)]
    [InlineData("Список задач TimeLiner", "timeliner_list_tasks", "scheduleSha256", true)]
    [InlineData("List TimeLiner tasks", "timeliner_list_tasks", "nameContains", true)]
    [InlineData("Экспорт TimeLiner CSV", "timeliner_export_csv", "apply=false", false)]
    [InlineData("Export TimeLiner tasks to CSV", "timeliner_export_csv", "taskCount", false)]
    [InlineData("Покажи задачи", "timeliner_list_tasks", "no UI activation", true)]
    [InlineData("Show tasks", "timeliner_list_tasks", "nextOffset", true)]
    [InlineData("Покажи задачи TimeLiner", "timeliner_list_tasks", "expectedSha256", true)]
    [InlineData("Show TimeLiner tasks", "timeliner_list_tasks", "totalTaskCount", true)]
    [InlineData("Найди задачу по названию", "timeliner_list_tasks", "nameContains (literal case-insensitive substring)", true)]
    [InlineData("Find task by name", "timeliner_list_tasks", "taskType/status (exact case-sensitive)", true)]
    [InlineData("Найди задачу Таймлайнера по названию", "timeliner_list_tasks", "indexPath (exact zero-based slash path)", true)]
    [InlineData("Find TimeLiner task by name", "timeliner_list_tasks", "enabled (nullable boolean)", true)]
    [InlineData("TimeLiner CSV", "timeliner_export_csv", "complete TimeLiner schedule only", false)]
    [InlineData("Таймлайнер CSV", "timeliner_export_csv", "protected host approval even for preview", false)]
    [InlineData("Выгрузи график в CSV", "timeliner_export_csv", "exact lowercase expectedSha256", false)]
    [InlineData("Export schedule to CSV", "timeliner_export_csv", "no filters or schedule edits", false)]
    [InlineData("Выгрузи график TimeLiner в CSV", "timeliner_export_csv", "apply=false", false)]
    [InlineData("Export TimeLiner schedule to CSV", "timeliner_export_csv", "overwrite=false", false)]
    [InlineData("Выбрать сторону А", "clash_isolate_result", "returns matchHandleA", false)]
    [InlineData("Выдели сторону В", "clash_isolate_result", "returns matchHandleB", false)]
    [InlineData("Select clash side B", "clash_isolate_result", "returns matchHandleB", false)]
    [InlineData("Выдели сторону B", "clash_isolate_result", "returns matchHandleB", false)]
    [InlineData("Цвет", "markup_selection", "ellipseColor=[r,g,b] channels 0..1", false)]
    [InlineData("Thickness", "markup_selection", "thickness=3 (1..20)", false)]
    [InlineData("Подпиши выбранное", "markup_selection", "labelText required", false)]
    [InlineData("Place label", "markup_selection", "inspect label_count and warnings", false)]
    [InlineData("Изолировать выбранное", "isolate_selected", "previouslyHiddenItemCount", false)]
    [InlineData("Isolate selected", "isolate_selected", "shows all hidden items", false)]
    [InlineData("Изолировать коллизию", "clash_isolate_result", "isolatePair=true", false)]
    [InlineData("Isolate clash", "clash_isolate_result", "unique resultName", false)]
    [InlineData("Выбрать по пути", "create_selection_set_from_paths", "without selecting", false)]
    [InlineData("Select by path", "create_selection_set_from_paths", "1..5000 exact model-tree paths", false)]
    [InlineData("Отчет по коллизиям", "clash_generate_report", "runTests=false", false)]
    [InlineData("Clash report", "clash_generate_report", "HTML/JSON/BCF", false)]
    [InlineData("Статус отчета по коллизиям", "clash_report_status", "active or last", true)]
    [InlineData("Clash report status", "clash_report_status", "optional operationId", true)]
    [InlineData("Изменить статус коллизий", "clash_set_status", "scope required", false)]
    [InlineData("Set clash status", "clash_set_status", "confirmLargeStatusChange", false)]
    [InlineData("Экспорт точек коллизий", "clash_export_points", ".csv/.xlsx", false)]
    [InlineData("Export clash points", "clash_export_points", "testNames/testHandles", false)]
    [InlineData("Экспорт тестов", "clash_tests_export", "format=navishelper_json", false)]
    [InlineData("Export clash tests", "clash_tests_export", "no XML export", false)]
    [InlineData("Импорт тестов XML", "clash_batchtest_import", "nw-exchange-12.0", false)]
    [InlineData("Import clash tests XML", "clash_batchtest_import", "at most 500 tests", false)]
    [InlineData("Изображение", "capture_current_view", ".png/.jpg/.jpeg/.bmp", false)]
    [InlineData("Export image", "capture_current_view", "current displayed view only", false)]
    [InlineData("Экспорт FBX", "start_fbx_export", "choose matchHandles or useSelection=true", false)]
    [InlineData("FBX", "start_fbx_export", "max 5000 items", false)]
    [InlineData("Экспорт NWD", "save_document_as", "absolute .nwd", false)]
    [InlineData("Export NWD", "save_document_as", "whole-document save", false)]
    [InlineData("Публикация NWD", "save_document_as", "embedTextures=true", false)]
    [InlineData("Publish", "save_document_as", "no password, expiry", false)]
    [InlineData("Экспорт точек обзора XML", "saved_viewpoints_export", "format=xml", false)]
    [InlineData("Export viewpoints XML", "saved_viewpoints_export", "full Saved Viewpoints tree", false)]
    [InlineData("Импорт точек обзора XML", "saved_viewpoints_import", "preserveXmlFolders=true", false)]
    [InlineData("Import viewpoints XML", "saved_viewpoints_import", "produce warnings", false)]
    [InlineData("Отчет по точкам обзора", "saved_viewpoints_export", "csv, json or md", false)]
    [InlineData("Viewpoint report", "saved_viewpoints_export", "no rendered HTML/PDF", false)]
    [InlineData("Перенос поисковых наборов", "transfer_selection_sets", "includeSelectionSets=false", false)]
    [InlineData("Transfer search sets", "transfer_selection_sets", "no native Search Sets XML", false)]
    public void ReviewAndExportLabelsRespectContractsAndAvailability(string label, string tool, string hint, bool inspection)
    {
        var entry = Assert.Single(Find(label));
        Assert.Equal(tool, entry.Tool);
        Assert.Equal("available", entry.Status);
        Assert.Contains(hint, entry.Parameters);
        var mapping = Assert.Single(NativeActionTools.Entries, e => e.Action == entry.Action);
        foreach (var alias in mapping.Labels)
            Assert.Contains(Find(alias), e => e.Action == entry.Action && e.Tool == tool);
        Assert.Equal("available", Assert.Single(Find(label, entry.Group)).Status);
        var readOnly = Assert.Single(Find(label, "all", true));
        Assert.Equal(inspection ? "available" : "read_only", readOnly.Status);
        if (inspection) Assert.Equal(entry.Parameters, readOnly.Parameters);
        else Assert.Null(readOnly.Parameters);
        foreach (var restricted in new[] { false, true })
        {
            var excluded = Assert.Single(Find(label, "meta", restricted));
            Assert.Equal(restricted && !inspection ? "read_only" : "profile_excluded", excluded.Status);
            Assert.Null(excluded.Parameters);
        }
    }

    [Theory]
    [InlineData("Export FBX", "start_fbx_export")]
    [InlineData("Export NWD", "save_document_as")]
    [InlineData("3D DWF/DWFx", "save_document_as")]
    [InlineData("Publish NWD", "save_document_as")]
    [InlineData("Export viewpoints XML", "saved_viewpoints_export")]
    [InlineData("Viewpoint report", "saved_viewpoints_export")]
    public void ImmediateExportsNeverAdvertiseAPreview(string label, string tool)
    {
        var hint = Assert.Single(Find(label)).Parameters;
        Assert.Contains("immediate", hint);
        Assert.Contains("no preview", hint);
        Assert.DoesNotContain("apply=", hint);
        var method = McpReadOnlyMode.RegisteredToolMethods().Single(m => McpReadOnlyMode.ToolName(m) == tool);
        Assert.DoesNotContain(method.GetParameters(), p => p.Name == "apply");
    }

    [Theory]
    [InlineData("Export properties")]
    [InlineData("Isolate selected")]
    [InlineData("Isolate clash")]
    [InlineData("Select by path")]
    [InlineData("Clash report")]
    [InlineData("Set clash status")]
    [InlineData("Export clash points")]
    [InlineData("Export clash tests")]
    [InlineData("Import clash tests XML")]
    [InlineData("Export image")]
    [InlineData("Import viewpoints XML")]
    [InlineData("Transfer search sets")]
    [InlineData("TimeLiner CSV")]
    [InlineData("Переслать")]
    [InlineData("Печать")]
    [InlineData("Print property report")]
    [InlineData("Select clash side A")]
    [InlineData("Select clash side B")]
    [InlineData("Markup color and thickness")]
    [InlineData("Place label")]
    public void PreviewRoutesRequireAnExplicitApply(string label)
    {
        var entry = Assert.Single(Find(label));
        Assert.Contains("apply=false", entry.Parameters);
        var method = McpReadOnlyMode.RegisteredToolMethods().Single(m => McpReadOnlyMode.ToolName(m) == entry.Tool);
        var apply = Assert.Single(method.GetParameters(), p => p.Name == "apply");
        Assert.False(Assert.IsType<bool>(apply.DefaultValue));
    }

    [Theory]
    [InlineData("all", false, "available", "available")]
    [InlineData("reports", false, "available", "available")]
    [InlineData("all", true, "available", "read_only")]
    [InlineData("reports", true, "available", "read_only")]
    [InlineData("core", false, "profile_excluded", "profile_excluded")]
    [InlineData("core", true, "profile_excluded", "read_only")]
    [InlineData("query", false, "profile_excluded", "profile_excluded")]
    [InlineData("sections", true, "profile_excluded", "read_only")]
    [InlineData("clash", false, "profile_excluded", "profile_excluded")]
    [InlineData("all,-reports", false, "profile_excluded", "profile_excluded")]
    public void TimelinerRoutesRespectReportsAndIndependentReadOnlyGating(
        string profile, bool readOnly, string listStatus, string exportStatus)
    {
        foreach (var (label, tool, status) in new[]
        {
            ("TimeLiner", "timeliner_list_tasks", listStatus),
            ("TimeLiner CSV", "timeliner_export_csv", exportStatus),
        })
        {
            var entry = Assert.Single(Find(label, profile, readOnly));
            Assert.Equal(tool, entry.Tool);
            Assert.Equal("reports", entry.Group);
            Assert.Equal(status, entry.Status);
            if (status == "available") Assert.Equal(Assert.Single(Find(label)).Parameters, entry.Parameters);
            else Assert.Null(entry.Parameters);
        }
    }

    [Theory]
    [InlineData("TimeLiner", false)]
    [InlineData("TimeLiner CSV", true)]
    public void TimelinerRoutesUseActual1109SignaturesAndFullScheduleScope(string label, bool export)
    {
        var entry = Assert.Single(Find(label, "reports"));
        var method = Assert.Single(McpReadOnlyMode.RegisteredToolMethods(), m => McpReadOnlyMode.ToolName(m) == entry.Tool);
        var schema = ModelContextProtocol.Server.McpServerTool.Create(method, _ => throw new InvalidOperationException())
            .ProtocolTool.InputSchema;
        var fields = export
            ? new[] { "outputPath", "apply", "overwrite", "expectedSha256", "instanceId", "navisworksVersion" }
            : new[] { "offset", "limit", "nameContains", "taskType", "status", "indexPath", "enabled", "expectedSha256",
                "instanceId", "navisworksVersion" };
        Assert.Equal(fields.Order(), schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
        var required = schema.TryGetProperty("required", out var value)
            ? value.EnumerateArray().Select(p => p.GetString()).ToArray() : [];
        Assert.Equal(export ? new[] { "outputPath" } : Array.Empty<string>(), required);
        Assert.Contains("expectedSha256", entry.Parameters);
        Assert.Contains("complete", entry.Parameters);
        if (export)
        {
            Assert.Contains("from preview sha256 or listing scheduleSha256", entry.Parameters);
            Assert.Contains("verify applied, verified, outputPath, taskCount, sha256 and fileSizeBytes", entry.Parameters);
            foreach (var parameter in new[] { "apply", "overwrite" })
                Assert.Equal(false, method.GetParameters().Single(p => p.Name == parameter).DefaultValue);
            foreach (var filter in new[] { "nameContains", "taskType", "status", "indexPath", "enabled" })
                Assert.DoesNotContain(filter, entry.Parameters);
        }
        else
        {
            Assert.Contains("digest covers the complete schedule even when filtered", entry.Parameters);
            Assert.Contains("while hasMore", entry.Parameters);
            Assert.Equal(0, method.GetParameters().Single(p => p.Name == "offset").DefaultValue);
            Assert.Equal(100, method.GetParameters().Single(p => p.Name == "limit").DefaultValue);
        }
    }

    [Theory]
    [InlineData("CSV")]
    [InlineData("Export CSV")]
    [InlineData("Экспорт CSV")]
    [InlineData("Выгрузи CSV")]
    [InlineData("Export properties to CSV")]
    [InlineData("Export clash results to CSV")]
    [InlineData("Tasks")]
    [InlineData("Задачи")]
    [InlineData("Show Windows tasks")]
    [InlineData("Покажи задачи Windows")]
    [InlineData("Do not show TimeLiner tasks")]
    [InlineData("Не выгружай график TimeLiner в CSV")]
    [InlineData("Import TimeLiner CSV")]
    [InlineData("Импорт графика TimeLiner")]
    [InlineData("Edit TimeLiner task")]
    [InlineData("Измени задачу Таймлайнера")]
    [InlineData("Run TimeLiner simulation")]
    [InlineData("Запусти симуляцию Таймлайнера")]
    [InlineData("Open TimeLiner window")]
    [InlineData("Открой окно Таймлайнера")]
    public void TimelinerMatchingDoesNotCaptureUnrelatedOrUnsupportedRequests(string query)
    {
        Assert.Empty(Find(query));
    }

    [Fact]
    public void ReviewActionAmbiguityAndUnsupportedRequestsRemainConservative()
    {
        Assert.Equal("list_saved_viewpoints", Assert.Single(Find("Точки обзора")).Tool);
        foreach (var label in new[] { "Clash Detective", "Проверка конфликтов" })
            Assert.Equal(new[] { "clash_list_tests", "clash_list_results" }, Find(label).Select(e => e.Tool));
        foreach (var label in new[] { "Изоляция", "Isolation" })
            Assert.Equal(new[] { "isolate_selected", "clash_isolate_result" }, Find(label).Select(e => e.Tool));
        Assert.Equal("set_view_display_settings", Assert.Single(Find("Точки")).Tool);
        Assert.Equal("hide_unselected", Assert.Single(Find("Isolate selection")).Tool);
        Assert.Equal("hide_unselected", Assert.Single(Find("Изолировать выделение")).Tool);
        foreach (var label in new[] { "Экспорт", "Export", "Отчет", "Report", "XML", "Экспорт XML", "Статус", "Status",
            "Печать отчета по коллизиям", "Print clash report", "Email", "Отправить по почте",
            "Поиск", "Search", "Find items", "Поиск элементов",
            "Экспорт тестов XML", "Export clash tests XML", "Export search sets XML", "Импорт поисковых наборов XML",
            "Export properties to PDF", "Экспорт изображения TIFF", "Export image to SVG", "Viewpoint HTML report",
            "Экспорт точки обзора", "Отчет по точке обзора", "Не экспортировать FBX", "Do not publish NWD", "Quick properties and print", "Publish NWD with password" })
            Assert.Empty(Find(label));
        var comments = Assert.Single(Find("View clash comments")).Parameters;
        Assert.Contains("read-only clash comments only", comments);
        Assert.Contains("not viewpoint comments or tags", comments);
        var paths = Assert.Single(Find("Select by path")).Parameters;
        Assert.Contains("apply=false returns matchHandle without selecting", paths);
        Assert.Contains("select_items (immediate selection change)", paths);
        Assert.Contains("name plus apply saves a static Selection Set", paths);
        var transfer = Assert.Single(Find("Transfer search sets")).Parameters;
        Assert.Contains("includeSearchSets=true, includeSelectionSets=false", transfer);
        Assert.Contains("navishelper_selection_sets_v1 JSON only", transfer);
        Assert.Contains("empty means entire tree", transfer);
        Assert.Contains("review remapping before apply", transfer);
        Assert.DoesNotContain("importPath", transfer);
        Assert.Contains("filters do not scope JSON import", transfer);
    }

    [Theory]
    [InlineData("Просмотр комментариев", "View comments", false)]
    [InlineData("Поиск комментариев", "Search comments", true)]
    [InlineData("Быстрый поиск комментариев", "Quick find comments", true)]
    [InlineData("Найди замечание", "Find issue", true)]
    [InlineData("Найти замечание", "Quick find", true)]
    public void UnqualifiedCommentsOfferBothScopesWithIndependentGating(string russian, string english, bool search)
    {
        foreach (var label in new[] { russian, english })
        {
            var entries = Find(label, "all", true);
            Assert.Equal(2, entries.Length);
            Assert.All(entries, e => Assert.Equal("available", e.Status));
            Assert.Contains(entries, e => e.Tool == "list_saved_viewpoints" && e.Group == "view");
            Assert.Contains(entries, e => e.Tool == "clash_list_results" && e.Group == "clash");
            if (search) Assert.All(entries, e => Assert.Contains("commentContains", e.Parameters));
            foreach (var profile in new[] { "core", "clash" })
            {
                var gated = Find(label, profile, true);
                Assert.Equal(2, gated.Length);
                foreach (var e in gated)
                {
                    Assert.Equal(e.Group == (profile == "core" ? "view" : "clash") ? "available" : "profile_excluded", e.Status);
                    if (e.Status != "available") Assert.Null(e.Parameters);
                }
            }
        }
    }

    [Theory]
    [InlineData("Текстовая пометка", "Redline text", "text")]
    [InlineData("Облако", "Cloud", "cloud")]
    [InlineData("Эллипс", "Ellipse", "ellipse")]
    [InlineData("От руки", "Freehand", "freehand")]
    [InlineData("Линия", "Line", "line")]
    [InlineData("Ломаная линия", "Polyline", "polyline")]
    [InlineData("Удалить пометку", "Erase", "erase")]
    [InlineData("Добавить тег", "Add tag", "tag")]
    [InlineData("Ломаная", "Polyline", "polyline")]
    [InlineData("Стрелка", "Arrow", "arrow")]
    [InlineData("Стереть", "Erase", "erase")]
    [InlineData("Метка", "Tags", "tag")]
    public void RedlineModesSelectToolsWithoutClaimingToCreateOrDeleteMarks(string russian, string english, string mode)
    {
        var mapping = Assert.Single(NativeActionTools.Entries, e => e.Action == "Markup " + mode);
        foreach (var label in mapping.Labels.Append(russian).Append(english).Append(mapping.Action))
        {
            foreach (var profile in new[] { "all", "core", "view" })
            {
                var entry = Assert.Single(Find(label, profile), e => e.Action == mapping.Action);
                Assert.Equal("set_view_display_settings", entry.Tool);
                Assert.Equal("view", entry.Group);
                Assert.Equal("available", entry.Status);
                Assert.Contains("markupTool=" + mode + ", apply=false", entry.Parameters);
                Assert.Contains("standalone request", entry.Parameters);
                Assert.Contains("creates/deletes no marks or tags, no ID renumbering", entry.Parameters);
                Assert.Contains("markupToolVerified", entry.Parameters);
            }
            foreach (var (profile, readOnly, status) in new[]
                { ("clash", false, "profile_excluded"), ("all", true, "read_only"), ("meta", true, "read_only") })
            {
                var entry = Assert.Single(Find(label, profile, readOnly), e => e.Action == mapping.Action);
                Assert.Equal(status, entry.Status);
                Assert.Null(entry.Parameters);
            }
        }
        var method = McpReadOnlyMode.RegisteredToolMethods().Single(m => McpReadOnlyMode.ToolName(m) == mapping.Tool);
        Assert.False(Assert.IsType<bool>(Assert.Single(method.GetParameters(), p => p.Name == "apply").DefaultValue));
    }

    [Fact]
    public void ReviewWorkflowHintsRequireInputsAndHonestReadback()
    {
        foreach (var label in new[] { "Export properties", "Forward", "Printable property report" })
        {
            var hint = Assert.Single(Find(label)).Parameters;
            foreach (var field in new[] { "outputPath required", "selectedItemCount", "returnedItemCount", "rowCount", "truncation flags", "fileSizeBytes" })
                Assert.Contains(field, hint);
        }
        var print = Assert.Single(Find("Напечатай текущий вид")).Parameters;
        foreach (var hint in new[] { "printerName required (exact installed name)", "instanceId required", "apply=true", "submissionState", "never retry an unknown" })
            Assert.Contains(hint, print);
        var dwf = Assert.Single(Find("3D DWF/DWFx")).Parameters;
        Assert.Contains("absolute .dwf, existing directory", dwf);
        Assert.Contains("no DWFx", dwf);
        Assert.Contains("omit embedTextures/fileVersion", dwf);
        foreach (var side in new[] { "A", "B" })
        {
            var hint = Assert.Single(Find("Select side " + side)).Parameters;
            foreach (var part in new[] { "fresh resultHandle", "testHandle plus unique resultName", "no handles in preview", "match_handle_items",
                "immediate selection change", "selection_status count", "selected_items_tree paths", "clash_reset_isolation" })
                Assert.Contains(part, hint);
        }
        var labelHint = Assert.Single(Find("Add label")).Parameters;
        Assert.Contains("name required", labelHint);
        Assert.Contains("max 256 UTF-16 units", labelHint);
        Assert.Contains("creates native RedlineText", labelHint);
        Assert.Contains("does not verify persistence after reactivation", labelHint);
        Assert.Contains("not native pen defaults or existing redline edits", Assert.Single(Find("Толщина")).Parameters);
        Assert.Equal(2, Find("Текст").Length); // Primitive visibility and native text tool need a scoped choice.
        Assert.Contains(Find("Текст"), e => e.Action == "Text visibility" && e.Tool == "set_view_display_settings");
        foreach (var unsupported in new[] { "Удалить", "Delete", "DWFx", "Export DWFx", "Отправь письмо", "Send email",
            "Create tag", "Создать метку", "Renumber tags", "Перенумеровать метки", "Do not print", "Не стирай пометки" })
            Assert.Empty(Find(unsupported));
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
    [InlineData("Сверить проёмы АР и КР", "compare_items", "openingReview")]
    [InlineData("Compare openings", "compare_items", "alignmentId")]
    [InlineData("Поверхности", "set_view_display_settings", "triangles")]
    [InlineData("Линии", "set_view_display_settings", "lines")]
    [InlineData("Точки", "set_view_display_settings", "points")]
    [InlineData("Точки привязки", "set_view_display_settings", "snapPoints")]
    [InlineData("Отображение текста", "set_view_display_settings", "text")]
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
    [InlineData("Проверка коллизий по BEP", "clash_set_status", "toleranceMm")]
    [InlineData("Group clashes by properties", "clash_group_custom", "propertyPair")]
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
