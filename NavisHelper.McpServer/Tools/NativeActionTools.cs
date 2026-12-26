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
    private const string CommentSearch =
        "поиск комментариев|быстрый поиск комментариев|найди замечание|найти замечание|" +
        "search comments|find comments|quick find comments|quick find|find comment|find issue";
    private const string ExportReadback =
        "verify outputPath, selectedItemCount, returnedItemCount, rowCount, truncation flags and fileSizeBytes after apply";
    private const string MarkupInputs =
        "name required, source=current_selection or supply worldBoxes, clusterBy=none, autoTopView=false, fitToSelection=false, apply=false; ";

    internal static readonly Entry[] Entries =
    [
        new("Properties", "свойства|свойства выбранных|показать свойства|show properties", "selection_property_report",
            "itemLimit=100, propertyLimitPerItem=1000, offset=0; read-only current selection, not a UI panel toggle; page with nextOffset when truncated"),
        new("Quick properties", "быстрые свойства|quick property report", "selection_property_report",
            "itemLimit=20, propertyLimitPerItem=50; choose categoryFilters/propertyFilters; read-only current selection, not native hover configuration"),
        new("Property report", "отчет по свойствам|отчет о свойствах|отчет по свойствам выбранных|selection property report", "selection_property_report",
            "itemLimit=100, rowLimit=10000, offset=0; read-only current selection; page with nextOffset when truncated"),
        new("Export properties", "экспорт свойств|экспорт свойств в excel|property export|export properties to excel", "selection_export_properties",
            "outputPath required (.csv/.xlsx/.html/.eml), choose format csv, xlsx, html or eml, apply=false (preview); " +
            "writes current selection only on apply, overwrite=false; " + ExportReadback),
        new("Forward", "переслать|переслать свойства|подготовь письмо со свойствами|экспорт свойств в eml|forward properties|prepare property email|export properties to eml",
            "selection_export_properties",
            "outputPath required (.eml), format=eml, apply=false, overwrite=false; writes an unsent EML of current selection only; no email dispatch; " + ExportReadback),
        new("Printable property report", "печатный отчет по свойствам|печать отчета по свойствам|экспорт свойств в html|print property report|export properties to html",
            "selection_export_properties",
            "outputPath required (.html), format=html, apply=false, overwrite=false; writes printable HTML of current selection only; no printer submission; " + ExportReadback),
        new("Print", "печать|распечатай вид|печать текущего вида|напечатай текущий вид|print current view", "print_current_view",
            "printerName required (exact installed name), instanceId required (explicit host), apply=false; " +
            "submission requires apply=true and confirmedPrinterName matching printerName; inspect submissionState; " +
            "submitted means API returned, never proves printed pages; never retry an unknown outcome"),
        new("Export DWF", "dwf|3d dwf|3d dwf dwfx|экспорт dwf|экспорт 3d dwf|export 3d dwf", "save_document_as",
            "path required (absolute .dwf, existing directory), exportDwf=true, overwrite=false; immediate export, no preview; " +
            "DWF subset of 3D DWF/DWFx only, no DWFx; omit embedTextures/fileVersion; verify path, format and fileSizeBytes"),
        new("Create Animator scene", "создать сцену аниматора|создай сцену аниматора|анимировать выделение|animate selection", "animator_create_scene",
            "name and 2..100 keyframes required (timeSeconds, xMm/yMm/zMm in mm); zero first key, increasing finite times; " +
            "Navisworks 2026/2027 only, 2024/2025 fail; apply=false previews current selection; " +
            "confirm then apply=true with matching previewToken on the same host/document/selection/name/keys within 2 minutes; " +
            "one pending preview per host; changed selection requires a new preview; duplicate names, missing/expired/replayed tokens fail; " +
            "on timeout inspect last_operation_status, never retry; verify applied/verified then separately animator_list_scenes; no automatic saving or playback"),
        new("Check Animator path", "проверить препятствия на пути насоса|проверка пересечений при демонтаже|проверка пересечений при монтаже",
            "animator_check_path", "sceneId, stationaryPaths (1..100 non-root index paths) and explicit instanceId required; steps=24 (2..100); " +
            "Navisworks 2026/2027; inspect evidence.pathCheck, positions, timing, initial contacts, candidates, complete and restored; " +
            "incomplete or unsupported evidence fails; no continuous clearance, fit between samples or engineering approval; never retry"),
        new("Bind Animator scene", "привязать сцену к задаче", "timeliner_bind_animation",
            "indexPath from timeliner_list_tasks and sceneId from animator_list_scenes, same host/document; reports,viewpoints profile; " +
            "preview apply=false, inspect task/scene/prior link, explicitly confirm apply=true with previewToken (single use, 2 minutes); " +
            "check applied/verified, re-preview to read back; persistent link, no replacement of a different link or saving; Manage 2026/2027; never retry"),
        new("Simulate TimeLiner animation", "проверить движение по датам", "timeliner_simulate_animation",
            "indexPath and linked sceneId required, steps=24 (2..50), same host/document; reports,viewpoints profile; " +
            "transient planned simulation; inspect status, samples requestedDate/observedDate/taskActive/displacement, geometryCount and restored; " +
            "one enabled Scale link and one object translation, no active user simulation; Manage 2026/2027; no clearance claim or saving; never retry"),
        new("Play Animator scene", "воспроизвести сцену аниматора|воспроизведи сцену аниматора", "animator_play_scene",
            "sceneId required from animator_list_scenes on the same unchanged host/document; steps=24 (2..100); " +
            "Navisworks 2026/2027 only, 2024/2025 fail; immediate stepped playback of one explicit object translation track; " +
            "inspect samples, geometryCount, peakMm and movementObserved for actual motion, endMm for final displacement, restored for post-stop restoration; " +
            "no panel activation, selection change, movie, real-time player, clearance test or saving; never retry an uncertain playback"),
        new("Animator", "аниматор|сцены аниматора|покажи сцены аниматора|список сцен аниматора|анимация объектов|" +
            "animator scenes|list animator scenes|show animator scenes|object animation scenes", "animator_list_scenes",
            "offset=0, limit=50 (1..100); read-only scene identity, no panel activation, playback or edits; " +
            "check status/message, total, scenes and kind (object, mixed, camera, section, unknown); " +
            "retain sceneId, document identity and index for duplicate names; follow nextOffset while hasMore on the unchanged document; " +
            "unavailable is not empty; camera/section/unknown are not object scenes; mixed needs selectionCount > 0 for an object track; no proof of motion or clearance"),
        new("Quantification", "quantification workbook|ведомость объемов|книга quantification|количественная оценка|ведомость объемов работ|" +
            "покажи объемы quantification|найди позицию quantification|покажи переменные позиции quantification|find quantification item|show takeoff variables|" +
            "покажи позиции quantification|список позиций quantification|" +
            "позиции quantification|покажи ведомость объемов|list takeoff items|list quantification items|show quantification items", "quantification_list_items",
            "afterRowId=0, limit=50 (1..100), includeVariables=false; optional nameContains, wbs, rowId; read-only workbook, no UI activation or export; " +
            "check available/reason, totalItemCount, matchedItemCount, returnedItemCount and items; follow nextAfterRowId while hasMore; " +
            "use rowId and includeVariables=true for variable display values and activeUnits"),
        new("TimeLiner", "таймлайнер|таймлинер|график timeliner|список задач timeliner|покажи график timeliner|покажи задачи|покажи задачи timeliner|покажи задачи таймлайнера|" +
            "timeliner tasks|list timeliner tasks|show tasks|show timeliner tasks|найди задачу по названию|найди задачу timeliner по названию|" +
            "найди задачу таймлайнера по названию|find task by name|find timeliner task by name", "timeliner_list_tasks",
            "offset=0, limit=100; read-only TimeLiner schedule, no UI activation; optional nameContains (literal case-insensitive substring), " +
            "taskType/status (exact case-sensitive), indexPath (exact zero-based slash path), enabled (nullable boolean); " +
            "pass scheduleSha256 as expectedSha256 on nextOffset pages while hasMore; digest covers the complete schedule even when filtered; " +
            "check available/reason, totalTaskCount, matchedTaskCount, returnedTaskCount and tasks"),
        new("TimeLiner CSV", "таймлайнер csv|timeliner export csv|export timeliner to csv|export timeliner schedule to csv|" +
            "экспорт timeliner csv|экспорт задач timeliner в csv|выгрузи задачи timeliner в csv|export timeliner csv|export timeliner tasks to csv|" +
            "выгрузи график в csv|выгрузи график timeliner в csv|выгрузи график таймлайнера в csv|export schedule to csv", "timeliner_export_csv",
            "outputPath required (absolute .csv in an existing directory), apply=false, overwrite=false; " +
            "protected host approval even for preview; complete TimeLiner schedule only, no filters or schedule edits; " +
            "apply=true requires exact lowercase expectedSha256 from preview sha256 or listing scheduleSha256; " +
            "check available/reason; verify applied, verified, outputPath, taskCount, sha256 and fileSizeBytes"),
        new("Clash tests", "проверка конфликтов|clash detective|clash detective tests|тесты clash detective|проверки clash detective|тесты коллизий|список проверок|list clash tests",
            "clash_list_tests",
            "limit=200, offset=0, includeStatusCounts=true; read-only existing tests, never runs tests; page with nextOffset when truncated"),
        new("Clash results", "проверка конфликтов|clash detective|clash detective results|результаты clash detective|результаты коллизий|list clash results", "clash_list_results",
            "choose testName from clash_list_tests (exact else contains; empty means all), includeAllStatuses=true, resultOffset=0; " +
            "read-only existing results; page with nextResultOffset; handles become stale after grouping"),
        new("View clash comments", "просмотр комментариев|просмотреть комментарии коллизий|комментарии коллизий|view comments", "clash_list_results",
            "choose testName from clash_list_tests (exact else contains; empty means all), includeComments=true, includeAllStatuses=true, resultOffset=0; " +
            "read-only clash comments only, up to 20 latest per result; page with nextResultOffset; not viewpoint comments or tags"),
        new("Viewpoint comments", "просмотр комментариев|комментарии точек обзора|просмотреть комментарии точек обзора|view comments", "list_saved_viewpoints",
            "includeComments=true, includeItemIds=true, limit=100, offset=0; read-only stored comments on views/folders, no activation; " +
            "up to 20 comments per item; follow nextOffset; inspect comments counts/truncated and original itemId/path"),
        new("Search viewpoint comments", CommentSearch + "|поиск комментариев точек обзора", "list_saved_viewpoints",
            "choose commentContains (literal body substring, 1..256 nonblank chars) or commentId (canonical unsigned decimal string); " +
            "both match the same comment; includeComments=true, includeItemIds=true, limit=100, offset=0; searches all stored comments before preview limits; " +
            "read-only, no activation; inspect matchedItemCount, comments counts/truncated, itemId/path; follow nextOffset; no tag creation or renumbering"),
        new("Search clash comments", CommentSearch + "|поиск комментариев коллизий", "clash_list_results",
            "choose testName from clash_list_tests, commentContains required (literal body substring, 1..256 nonblank chars); " +
            "includeComments=true, includeAllStatuses=true, includeItemPaths=true, resultOffset=0; read-only, searches all visible comments before preview limits; " +
            "verify echoed commentContains, matchingCommentCount, commentsTruncated and item1Path/item2Path; page with nextResultOffset; no commentId lookup"),
        ClashSide("A", "выбрать сторону а|выбрать сторону a|выдели сторону а|выдели сторону a|select side a|select clash side a"),
        ClashSide("B", "выбрать сторону б|выбрать сторону в|выбрать сторону b|выдели сторону б|выдели сторону в|выдели сторону b|select side b|select clash side b"),
        Markup("text", "текст|текстовая пометка|режим текста|text|redline text|markup text"),
        Markup("cloud", "облако|режим облака|redline cloud|cloud"),
        Markup("ellipse", "эллипс|режим эллипса|redline ellipse|ellipse"),
        Markup("freehand", "от руки|карандаш|свободное рисование|redline freehand|freehand"),
        Markup("line", "линия|режим линии|redline line|line"),
        Markup("polyline", "ломаная линия|ломаная|полилиния|redline polyline|polyline"),
        Markup("arrow", "стрелка|режим стрелки|redline arrow|arrow"),
        Markup("erase", "удалить пометку|разметка удалить|стереть|ластик|стереть пометки|redline erase|erase"),
        Markup("tag", "добавить тег|add tag|метка|метки|тег|режим метки|redline tag|tag|tags"),
        new("Markup color and thickness", "цвет|толщина|цвет пометок|толщина пометок|color|thickness|markup color|markup thickness", "markup_selection",
            MarkupInputs + "ellipseColor=[r,g,b] channels 0..1, thickness=3 (1..20); new saved marks only, not native pen defaults or existing redline edits"),
        new("Place label", "добавить текстовую метку|поставить подпись|подпиши выбранное|add label|label selection", "markup_selection",
            MarkupInputs + "labelText required (single line, max 256 UTF-16 units); ellipseColor=[r,g,b] channels 0..1, thickness=3 (1..20); " +
            "creates native RedlineText above marks, not just a tool mode; inspect label_count and warnings after apply; " +
            "active-view readback does not verify persistence after reactivation; no tag creation or renumbering"),
        new("Isolate selected", "изолировать выбранное|изолировать выделенное|изоляция|isolation", "isolate_selected",
            "apply=false (preview); on apply shows all hidden items before hiding unselected items; review previouslyHiddenItemCount and scope summaries"),
        new("Isolate clash", "изолировать коллизию|изоляция коллизии|изоляция|isolation|isolate clash result", "clash_isolate_result",
            "choose fresh resultHandle or testHandle plus unique resultName from clash listings, isolatePair=true, apply=false; " +
            "changes transient camera/clipping/appearance/visibility on apply; restore with clash_reset_isolation"),
        new("Select by path", "выбор по пути|выбрать по пути|выделить по пути|selection by path", "create_selection_set_from_paths",
            "paths required (1..5000 exact model-tree paths), apply=false returns matchHandle without selecting; " +
            "select returned handle separately via select_items (immediate selection change); name plus apply saves a static Selection Set"),
        new("Clash report", "отчет по коллизиям|отчет clash detective|generate clash report", "clash_generate_report",
            "choose testName (exact else contains; empty means all), outputDirectory, includeAllStatuses=true, runTests=false, apply=false; " +
            "on apply creates viewpoints/screenshots and HTML/JSON/BCF files; limit=100, page with nextResultOffset; no PDF or XML report; " +
            "confirmLargeReport above 10000 filtered clashes only after user confirmation"),
        new("Clash report status", "статус отчета по коллизиям|состояние отчета по коллизиям|статус формирования отчета|report progress", "clash_report_status",
            "optional operationId; empty reads active or last clash report; read-only, does not generate a report or change result status"),
        new("Group clashes by properties", "группировка коллизий по свойствам|сгруппировать коллизии по свойствам|group clashes by property", "clash_group_custom",
            "testHandle, propertyPair with independent categoryA/propertyA and categoryB/propertyB; preview then use expectedPlanSha256"),
        new("Review BEP rules", "правила bep|проверка коллизий по bep|проверить коллизии по bep|bep review", "clash_set_status",
            "scope=group, testHandle, groupHandles, status and bep with toleranceMm and rules; preview with explicitly authorizedRuleIds before apply with bep.previewToken"),
        new("Set clash status", "изменить статус коллизий|задать статус коллизий|change clash status", "clash_set_status",
            "scope required (results, group or test), status required (New, Active, Reviewed, Approved or Resolved); " +
            "fresh testHandle and resultHandles/resultNames, groupHandles or testHandles for chosen scope; apply=false; confirmLargeStatusChange for >500 changes"),
        new("Export clash points", "экспорт точек коллизий|выгрузить точки коллизий|clash points export", "clash_export_points",
            "outputPath required (.csv/.xlsx), choose testNames/testHandles (empty means all), apply=false; " +
            "writes coordinates on apply, not model point primitives or test definitions"),
        new("Export clash tests", "экспорт проверка конфликтов|экспорт тестов|экспорт проверок|экспорт тестов коллизий|clash test definitions|export clash test definitions", "clash_tests_export",
            "choose testNames/testHandles (empty means all), outputPath (.json), format=navishelper_json, apply=false; " +
            "portable test definitions only, no XML export, results, viewpoints, comments or history"),
        new("Import clash tests XML", "импорт тестов xml|импорт проверок xml|импорт тестов коллизий xml|import clash batchtest xml", "clash_batchtest_import",
            "inputPath required (absolute nw-exchange-12.0 batchtest XML), limit=200, apply=false; " +
            "only exact lcop_selection_set_tree/full/path locators, at most 500 tests; no test runs or result import"),
        new("Export image", "изображение|экспорт изображения|экспортировать изображение|сохранить изображение|image|capture image", "capture_current_view",
            "outputPath required (absolute .png/.jpg/.jpeg/.bmp), screenshotProfile=compact, apply=false; current displayed view only; " +
            "writes screenshot on apply, overwrite=false; no PDF, TIFF or vector export"),
        new("Export FBX", "fbx|экспорт fbx|экспортировать fbx|fbx export", "start_fbx_export",
            "folder required (absolute), choose matchHandles or useSelection=true, depth=0, overwrite=false; " +
            "immediate file-writing job, no preview; per visible item, max 5000 items, depth 0..20; " +
            "FBX options from host settings; poll fbx_export_status with returned operation id and host instance"),
        new("Export NWD", "nwd|экспорт nwd|сохранить nwd|nwd export", "save_document_as",
            "path required (absolute .nwd), overwrite=false; immediate whole-document save, no preview; optional fileVersion format year"),
        new("Publish NWD", "публикация|опубликовать|опубликовать nwd|публикация nwd|publish|nwd publish", "save_document_as",
            "path required (absolute .nwd), embedTextures=true, overwrite=false; immediate whole-document Publish with embedded textures, no preview; " +
            "resavable NWD only, no password, expiry or full Publish dialog options"),
        new("Export viewpoints XML", "экспорт всех точек обзора|экспорт точек обзора xml|экспорт xml точек обзора|viewpoint xml export|export viewpoints to xml", "saved_viewpoints_export",
            "outputPath required (.xml on host), format=xml, overwrite=false; immediate full Saved Viewpoints tree export, no preview; " +
            "folders/cameras for saved_viewpoints_import, not a full document-state transfer"),
        new("Import viewpoints XML", "импорт точек обзора xml|импорт xml точек обзора|viewpoint xml import|import viewpoints from xml", "saved_viewpoints_import",
            "inputPath required (Saved Viewpoints XML), preserveXmlFolders=true, apply=false; folders/cameras and supported redlines only; " +
            "unsupported redlines, clip planes and hide/material overrides produce warnings"),
        new("Viewpoint report", "отчет по всем точкам обзора|отчет по точкам обзора|отчет о точках обзора|export viewpoint report", "saved_viewpoints_export",
            "outputPath required (.csv/.json/.md on host), choose format csv, json or md, includeItemIds=true, overwrite=false; " +
            "immediate full Saved Viewpoints tree listing export, no preview; no rendered HTML/PDF or screenshot report"),
        new("Transfer search sets", "наборы поисковых запросов|экспорт наборов поисковых запросов|перенос поисковых наборов|" +
            "перенести поисковые наборы|перенос наборов поиска|search sets export", "transfer_selection_sets",
            "includeSearchSets=true, includeSelectionSets=false, apply=false; choose sourceInstanceId plus targetInstanceId, " +
            "sourceInstanceId plus exportPath (.json); optional setNames/folderPath, empty means entire tree; filters do not scope JSON import; " +
            "navishelper_selection_sets_v1 JSON only, no native Search Sets XML; conflictPolicy=skip, remapIdMode=auto; review remapping before apply"),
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
        new("Compare openings", "сравнить проемы|сравнение проемов|сверка ар и кр|сверить проемы ар и кр|review openings|opening review", "compare_items",
            "openingReview with independently filtered left/right inventories, alignmentId and explicit evidence in mm; unresolved rows require inspection"),
        new("Compare items", "сравнение|сравнить|сравнить объекты|compare", "compare_items",
            "leftHandle/rightHandle OR leftRootIndex/rightRootIndex (list_root_items depth-0 modelIndex) OR useSelection=true (exactly two); " +
            "apply=false; resultKind=different|unmatched, side=left|right for pages; continue with nextOffset and fingerprint"),
        new("Current viewpoint", "текущая точка обзора|информация о текущей точке обзора|viewpoint|точка обзора", "current_viewpoint_info",
            "read available current camera properties; missing fields remain unknown"),
        new("Save viewpoint", "сохрани точку обзора|сохранить точку обзора|save current viewpoint", "create_viewpoint",
            "name required, choose folderPath, apply=false (preview); verify with list_saved_viewpoints after apply"),
        new("Saved viewpoints", "точки обзора|сохраненные точки обзора|список точек обзора|list saved viewpoints|viewpoint|точка обзора", "list_saved_viewpoints",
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

    private static Entry Markup(string mode, string aliases) =>
        new("Markup " + mode, aliases, "set_view_display_settings",
            "markupTool=" + mode + ", apply=false (standalone request); selects native tool only, creates/deletes no marks or tags, no ID renumbering; " +
            "verify markupToolVerified and get_view_display_settings after apply; use markup_selection with labelText for actual labels");

    private static Entry ClashSide(string side, string aliases) =>
        new("Select clash side " + side, aliases, "clash_isolate_result",
            "choose fresh resultHandle or testHandle plus unique resultName from clash listings, apply=false; " +
            "apply changes transient view and returns matchHandle" + side + "; no handles in preview; inspect that side via match_handle_items; " +
            "then select_items with that handle in its matchHandles array (immediate selection change); " +
            "verify selection_status count and selected_items_tree paths; restore with clash_reset_isolation");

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
