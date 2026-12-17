using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;

namespace NavisHelper.McpServer.Tools;

internal sealed class NavisworksTransferTools : NavisworksToolBase
{
    private const int TransferHostTimeoutMs = 600000;
    // Disk cap only: pretty-printed files are larger than the request sent to the host, which
    // EnsureFitsHostFrame checks separately.
    private const long MaxImportFileBytes = 50L * 1024 * 1024;
    // One host request must fit a pipe frame, less room for the envelope (ids, command, session, client).
    internal const long MaxHostRequestBytes = ProtocolConstants.MaxFrameLengthBytes - 64 * 1024;
    private static readonly IReadOnlyList<string> JsonFileExtensions = Array.AsReadOnly(new[] { ".json" });
    private static readonly JsonSerializerOptions PackageJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HiddenFileTransferRunner.HiddenTransferExecutor _hiddenTransferExecutor;

    public NavisworksTransferTools(NavisworksToolContext context)
        : this(context, null)
    {
    }

    internal NavisworksTransferTools(NavisworksToolContext context, HiddenFileTransferRunner.HiddenTransferExecutor hiddenTransferExecutor)
        : base(context)
    {
        _hiddenTransferExecutor = hiddenTransferExecutor;
    }

    private Task<HiddenTransferExportBundle> ExportHiddenFileAsync(
        string sourceFilePath,
        HiddenTransferExportRequest request,
        string preferredVersion,
        string fallbackVersion,
        int timeoutSeconds,
        CancellationToken cancellationToken) =>
        _hiddenTransferExecutor == null
            ? HiddenFileTransferRunner.ExportFromFileAsync(sourceFilePath, request, preferredVersion, fallbackVersion, timeoutSeconds, cancellationToken)
            : HiddenFileTransferRunner.ExportFromFileAsync(sourceFilePath, request, preferredVersion, fallbackVersion, timeoutSeconds, _hiddenTransferExecutor, cancellationToken);

    [McpServerTool]
    [Description("Fast structured transfer of Saved Viewpoints (folders, cameras, sectioning/clip planes, redlines, comments, and optional hide/color overrides with GUID->ElementId->path->name remapping) between two open Navisworks instances, from a closed .nwd/.nwf/.nwc file via hidden AutomationRunner (sourceFilePath), or via a portable navishelper_viewpoints_v1 JSON package. Dry-run by default; pass apply=true to mutate target or write exportPath.")]
    [ToolCapabilities(ToolEffects.Document | ToolEffects.Files | ToolEffects.Host, RequiresHost = true, RequiresDocument = true)]
    public async Task<TransferSavedViewpointsResponse> TransferSavedViewpoints(
        [Description("Source Navisworks instance_id from list_navisworks_hosts for instance-to-instance transfer or JSON export.")] string sourceInstanceId = "",
        [Description("Target Navisworks instance_id from list_navisworks_hosts for instance-to-instance transfer, hidden-file, or JSON import.")] string targetInstanceId = "",
        [Description("Optional absolute .json path to write a full navishelper_viewpoints_v1 snapshot (export-only or side-car copy during transfer). UNC paths are refused unless NAVISHELPER_TRANSFER_ALLOW_UNC=1.")] string exportPath = "",
        [Description("Optional absolute .json path of a navishelper_viewpoints_v1 snapshot to import into targetInstanceId (or active host). Must end with .json; UNC paths are refused unless NAVISHELPER_TRANSFER_ALLOW_UNC=1.")] string importPath = "",
        [Description("Optional source folder path under Saved Viewpoints to transfer. Empty transfers the entire tree.")] string folderPath = "",
        [Description("Optional exact viewpoint names or relative paths to transfer (union with namePrefix).")] List<string> viewpointNames = null,
        [Description("Optional viewpoint name prefix filter.")] string namePrefix = "",
        [Description("Optional target parent folder path under Saved Viewpoints. Empty imports into root.")] string targetFolderPath = "",
        [Description("Existing target viewpoint conflict policy: skip, overwrite, or duplicate. Default is skip.")] string conflictPolicy = SavedViewpointTransferConstants.ConflictSkip,
        [Description("Include section planes and section box state (ClipPlanes). Default is true.")] bool includeSectioning = true,
        [Description("Include viewpoint redlines. Default is true.")] bool includeRedlines = true,
        [Description("Include folder and viewpoint comments. Default is true.")] bool includeComments = true,
        [Description("Include visibility (hidden) and appearance (color/transparency) overrides with ID->path->name resolution. Default is true.")] bool includeOverrides = true,
        [Description("Maximum override items captured per viewpoint. Default is 2000, maximum is 20000.")] int maxOverrideItemsPerViewpoint = SavedViewpointTransferConstants.DefaultMaxOverrideItemsPerViewpoint,
        [Description("Overwrite exportPath if it already exists. Default is false.")] bool overwriteExistingExport = false,
        [Description("Maximum planned/transferred items returned in preview. Default is 200, maximum is 1000.")] int previewLimit = SavedViewpointTransferConstants.DefaultPreviewLimit,
        [Description("False previews and resolves overrides without mutating target or writing exportPath; true executes transfer/export. Default is false.")] bool apply = false,
        [Description("Optional source Navisworks version when sourceInstanceId is empty or reading sourceFilePath.")] string sourceNavisworksVersion = "",
        [Description("Optional target Navisworks version when targetInstanceId is empty.")] string targetNavisworksVersion = "",
        [Description("Optional absolute path to a closed .nwd/.nwf/.nwc source file to read in hidden headless mode (mutually exclusive with sourceInstanceId and importPath). UNC paths are refused unless NAVISHELPER_TRANSFER_ALLOW_UNC=1.")] string sourceFilePath = "",
        [Description("Optional timeout in seconds for hidden AutomationRunner export when sourceFilePath is set (30-3600; 0 uses default 300).")] int timeoutSeconds = 0,
        CancellationToken cancellationToken = default)
    {
        var mode = ResolveTransferMode(sourceInstanceId, targetInstanceId, exportPath, importPath, sourceFilePath);
        var resolvedImport = !string.IsNullOrWhiteSpace(importPath) ? ResolveFullPath(importPath, nameof(importPath)) : string.Empty;
        var resolvedExport = !string.IsNullOrWhiteSpace(exportPath) ? ResolveFullPath(exportPath, nameof(exportPath)) : string.Empty;
        var normalizedConflict = SavedViewpointTransferHelper.NormalizeConflictPolicy(conflictPolicy);
        if (normalizedConflict == null)
            throw new ArgumentException("conflictPolicy must be skip, overwrite, or duplicate.", nameof(conflictPolicy));

        var result = new TransferSavedViewpointsResponse
        {
            Mode = mode,
            Apply = apply,
            SourceInstanceId = sourceInstanceId?.Trim() ?? string.Empty,
            TargetInstanceId = targetInstanceId?.Trim() ?? string.Empty,
            TargetFolderPath = SavedViewpointTransferHelper.NormalizeRelativePath(targetFolderPath),
            ConflictPolicy = normalizedConflict,
        };

        SavedViewpointTransferPackage package;
        if (mode == "import_json")
        {
            package = ReadTransferPackage(resolvedImport);
            result.ImportPath = resolvedImport;
            result.SourceDocument = package.SourceDocument ?? string.Empty;
            result.ExportedFolderCount = package.FolderCount;
            result.ExportedViewpointCount = package.ViewpointCount;
        }
        else
        {
            var exportRequest = new SavedViewpointsSnapshotExportRequest
            {
                FolderPath = folderPath,
                ViewpointNames = viewpointNames ?? new List<string>(),
                NamePrefix = namePrefix,
                IncludeSectioning = includeSectioning,
                IncludeRedlines = includeRedlines,
                IncludeComments = includeComments,
                IncludeOverrides = includeOverrides,
                MaxOverrideItemsPerViewpoint = maxOverrideItemsPerViewpoint,
            };
            SavedViewpointsSnapshotExportResponse exportResponse;
            if (mode == "file_to_instance" || mode == "file_to_json")
            {
                var bundle = await ExportHiddenFileAsync(
                    sourceFilePath,
                    new HiddenTransferExportRequest { ExportViewpoints = true, ViewpointsRequest = exportRequest },
                    sourceNavisworksVersion, targetNavisworksVersion, timeoutSeconds, cancellationToken).ConfigureAwait(false);
                if (bundle == null)
                    throw new InvalidOperationException("Hidden file export did not return a viewpoints snapshot.");
                MergeWarnings(result.Warnings, bundle.Warnings);
                exportResponse = bundle.Viewpoints ?? throw new InvalidOperationException("Hidden file export did not return a viewpoints snapshot.");
            }
            else
            {
                var sourceTarget = CreateTarget(sourceInstanceId, sourceNavisworksVersion);
                exportResponse = await _hostBridgeClient.SavedViewpointsSnapshotExportAsync(
                    exportRequest, cancellationToken, sourceTarget, TransferHostTimeoutMs).ConfigureAwait(false);
                ThrowIfTruncatedPackage(exportResponse.Truncated, "Saved viewpoints");
            }

            package = exportResponse.Package ?? throw new InvalidOperationException("Viewpoints export returned an empty package.");
            result.SourceDocument = exportResponse.SourceDocument ?? string.Empty;
            result.ExportedFolderCount = exportResponse.FolderCount;
            result.ExportedViewpointCount = exportResponse.ViewpointCount;
            result.ViewpointsWithSectioning = exportResponse.ViewpointsWithSectioning;
            result.ViewpointsWithRedlines = exportResponse.ViewpointsWithRedlines;
            result.ViewpointsWithComments = exportResponse.ViewpointsWithComments;
            result.ViewpointsWithOverrides = exportResponse.ViewpointsWithOverrides;
            MergeWarnings(result.Warnings, exportResponse.Warnings);

            if (!string.IsNullOrWhiteSpace(resolvedExport))
            {
                result.ExportPath = resolvedExport;
                if (apply)
                {
                    var written = WriteTransferPackage(resolvedExport, package, overwriteExistingExport);
                    result.ExportWritten = true;
                    result.ExportBytesWritten = written.BytesWritten;
                    result.ExportSha256 = written.Sha256;
                }
            }
        }

        if (mode == "export_json" || mode == "file_to_json")
        {
            result.Applied = apply && result.ExportWritten;
            result.Changed = apply ? (bool?)result.ExportWritten : null;
            result.Message = apply
                ? $"Exported {result.ExportedViewpointCount} viewpoint(s) and {result.ExportedFolderCount} folder(s) to '{result.ExportPath}'."
                : $"Dry-run only (apply=false): collected {result.ExportedViewpointCount} viewpoint(s) and {result.ExportedFolderCount} folder(s). Pass apply=true to write '{result.ExportPath}'.";
            return result;
        }

        var targetHost = CreateTarget(targetInstanceId, targetNavisworksVersion);
        var importResponse = await _hostBridgeClient.SavedViewpointsSnapshotImportAsync(
            EnsureFitsHostFrame(new SavedViewpointsSnapshotImportRequest
            {
                Package = package,
                TargetFolderPath = targetFolderPath,
                ConflictPolicy = normalizedConflict,
                IncludeSectioning = includeSectioning,
                IncludeRedlines = includeRedlines,
                IncludeComments = includeComments,
                IncludeOverrides = includeOverrides,
                Apply = apply,
                PreviewLimit = previewLimit,
            }),
            cancellationToken,
            targetHost,
            TransferHostTimeoutMs).ConfigureAwait(false);

        CopyImportOutcome(result, importResponse);
        return result;
    }

    [McpServerTool]
    [Description("Fast structured transfer of Search Sets and Selection Sets (folders, full SearchConditions with OR-groups/scope, explicit items, comments, and automatic ID->name remapping when IDs change between files) between two open Navisworks instances, from a closed .nwd/.nwf/.nwc file via hidden AutomationRunner (sourceFilePath), or via a portable navishelper_selection_sets_v1 JSON package. Dry-run by default; pass apply=true to mutate target or write exportPath.")]
    [ToolCapabilities(ToolEffects.Document | ToolEffects.Files | ToolEffects.Host, RequiresHost = true, RequiresDocument = true)]
    public async Task<TransferSelectionSetsResponse> TransferSelectionSets(
        [Description("Source Navisworks instance_id from list_navisworks_hosts for instance-to-instance transfer or JSON export.")] string sourceInstanceId = "",
        [Description("Target Navisworks instance_id from list_navisworks_hosts for instance-to-instance transfer, hidden-file, or JSON import.")] string targetInstanceId = "",
        [Description("Optional absolute .json path to write a navishelper_selection_sets_v1 snapshot. UNC paths are refused unless NAVISHELPER_TRANSFER_ALLOW_UNC=1.")] string exportPath = "",
        [Description("Optional absolute .json path of a navishelper_selection_sets_v1 snapshot to import. Must end with .json; UNC paths are refused unless NAVISHELPER_TRANSFER_ALLOW_UNC=1.")] string importPath = "",
        [Description("Optional source folder path under Sets to transfer. Empty transfers the entire tree.")] string folderPath = "",
        [Description("Optional exact set names or relative paths to transfer (union with namePrefix).")] List<string> setNames = null,
        [Description("Optional set name prefix filter.")] string namePrefix = "",
        [Description("Optional target parent folder path under Sets. Empty imports into root.")] string targetFolderPath = "",
        [Description("Existing target set conflict policy: skip, overwrite, or duplicate. Default is skip.")] string conflictPolicy = SavedViewpointTransferConstants.ConflictSkip,
        [Description("How to handle Search Set conditions referencing IDs that changed in target: auto (remap via GUID/path/unique name), warn (keep original + report candidate), or off. Default is auto.")] string remapIdMode = SelectionSetTransferConstants.RemapIdAuto,
        [Description("Include Search Sets. Default is true.")] bool includeSearchSets = true,
        [Description("Include static Selection Sets (explicit item sets). Default is true.")] bool includeSelectionSets = true,
        [Description("Include folder and set comments. Default is true.")] bool includeComments = true,
        [Description("Capture source item anchors for ID-based Search Set conditions to enable automatic ID->name remapping. Default is true.")] bool detectIdConditions = true,
        [Description("Maximum explicit items captured per static Selection Set. Default is 5000, maximum is 50000.")] int maxExplicitItemsPerSet = SelectionSetTransferConstants.DefaultMaxExplicitItemsPerSet,
        [Description("Overwrite exportPath if it already exists. Default is false.")] bool overwriteExistingExport = false,
        [Description("Maximum planned/transferred items returned in preview. Default is 200, maximum is 1000.")] int previewLimit = SelectionSetTransferConstants.DefaultPreviewLimit,
        [Description("False previews and evaluates ID/item remapping without mutating target or writing exportPath; true executes transfer/export. Default is false.")] bool apply = false,
        [Description("Optional source Navisworks version when sourceInstanceId is empty or reading sourceFilePath.")] string sourceNavisworksVersion = "",
        [Description("Optional target Navisworks version when targetInstanceId is empty.")] string targetNavisworksVersion = "",
        [Description("Optional absolute path to a closed .nwd/.nwf/.nwc source file to read in hidden headless mode (mutually exclusive with sourceInstanceId and importPath). UNC paths are refused unless NAVISHELPER_TRANSFER_ALLOW_UNC=1.")] string sourceFilePath = "",
        [Description("Optional timeout in seconds for hidden AutomationRunner export when sourceFilePath is set (30-3600; 0 uses default 300).")] int timeoutSeconds = 0,
        CancellationToken cancellationToken = default)
    {
        var mode = ResolveTransferMode(sourceInstanceId, targetInstanceId, exportPath, importPath, sourceFilePath);
        var resolvedImport = !string.IsNullOrWhiteSpace(importPath) ? ResolveFullPath(importPath, nameof(importPath)) : string.Empty;
        var resolvedExport = !string.IsNullOrWhiteSpace(exportPath) ? ResolveFullPath(exportPath, nameof(exportPath)) : string.Empty;
        var normalizedConflict = SavedViewpointTransferHelper.NormalizeConflictPolicy(conflictPolicy);
        if (normalizedConflict == null)
            throw new ArgumentException("conflictPolicy must be skip, overwrite, or duplicate.", nameof(conflictPolicy));
        var normalizedRemap = SelectionSetTransferHelper.NormalizeRemapIdMode(remapIdMode);
        if (normalizedRemap == null)
            throw new ArgumentException("remapIdMode must be auto, warn, or off.", nameof(remapIdMode));

        var result = new TransferSelectionSetsResponse
        {
            Mode = mode,
            Apply = apply,
            SourceInstanceId = sourceInstanceId?.Trim() ?? string.Empty,
            TargetInstanceId = targetInstanceId?.Trim() ?? string.Empty,
            TargetFolderPath = SavedViewpointTransferHelper.NormalizeRelativePath(targetFolderPath),
            ConflictPolicy = normalizedConflict,
            RemapIdMode = normalizedRemap,
        };

        SelectionSetTransferPackage package;
        if (mode == "import_json")
        {
            package = ReadSelectionSetPackage(resolvedImport);
            result.ImportPath = resolvedImport;
            result.SourceDocument = package.SourceDocument ?? string.Empty;
            result.ExportedFolderCount = package.FolderCount;
            result.ExportedSearchSetCount = package.SearchSetCount;
            result.ExportedSelectionSetCount = package.SelectionSetCount;
        }
        else
        {
            var exportRequest = new SelectionSetsSnapshotExportRequest
            {
                FolderPath = folderPath,
                SetNames = setNames ?? new List<string>(),
                NamePrefix = namePrefix,
                IncludeSearchSets = includeSearchSets,
                IncludeSelectionSets = includeSelectionSets,
                IncludeComments = includeComments,
                DetectIdConditions = detectIdConditions,
                MaxExplicitItemsPerSet = maxExplicitItemsPerSet,
            };
            SelectionSetsSnapshotExportResponse exportResponse;
            if (mode == "file_to_instance" || mode == "file_to_json")
            {
                var bundle = await ExportHiddenFileAsync(
                    sourceFilePath,
                    new HiddenTransferExportRequest { ExportSelectionSets = true, SelectionSetsRequest = exportRequest },
                    sourceNavisworksVersion, targetNavisworksVersion, timeoutSeconds, cancellationToken).ConfigureAwait(false);
                if (bundle == null)
                    throw new InvalidOperationException("Hidden file export did not return a selection sets snapshot.");
                MergeWarnings(result.Warnings, bundle.Warnings);
                exportResponse = bundle.SelectionSets ?? throw new InvalidOperationException("Hidden file export did not return a selection sets snapshot.");
            }
            else
            {
                var sourceTarget = CreateTarget(sourceInstanceId, sourceNavisworksVersion);
                exportResponse = await _hostBridgeClient.SelectionSetsSnapshotExportAsync(
                    exportRequest, cancellationToken, sourceTarget, TransferHostTimeoutMs).ConfigureAwait(false);
                ThrowIfTruncatedPackage(exportResponse.Truncated, "Selection sets");
            }

            package = exportResponse.Package ?? throw new InvalidOperationException("Selection sets export returned an empty package.");
            result.SourceDocument = exportResponse.SourceDocument ?? string.Empty;
            result.ExportedFolderCount = exportResponse.FolderCount;
            result.ExportedSearchSetCount = exportResponse.SearchSetCount;
            result.ExportedSelectionSetCount = exportResponse.SelectionSetCount;
            result.IdConditionAnchorCount = exportResponse.IdConditionAnchorCount;
            MergeWarnings(result.Warnings, exportResponse.Warnings);

            if (!string.IsNullOrWhiteSpace(resolvedExport))
            {
                result.ExportPath = resolvedExport;
                if (apply)
                {
                    var written = WriteJsonPackage(resolvedExport, package, overwriteExistingExport);
                    result.ExportWritten = true;
                    result.ExportBytesWritten = written.BytesWritten;
                    result.ExportSha256 = written.Sha256;
                }
            }
        }

        if (mode == "export_json" || mode == "file_to_json")
        {
            result.Applied = apply && result.ExportWritten;
            result.Changed = apply ? (bool?)result.ExportWritten : null;
            result.Message = apply
                ? $"Exported {result.ExportedSearchSetCount} Search Set(s), {result.ExportedSelectionSetCount} Selection Set(s), and {result.ExportedFolderCount} folder(s) to '{result.ExportPath}'."
                : $"Dry-run only (apply=false): collected {result.ExportedSearchSetCount} Search Set(s), {result.ExportedSelectionSetCount} Selection Set(s), and {result.ExportedFolderCount} folder(s). Pass apply=true to write '{result.ExportPath}'.";
            return result;
        }

        var targetHost = CreateTarget(targetInstanceId, targetNavisworksVersion);
        var importResponse = await _hostBridgeClient.SelectionSetsSnapshotImportAsync(
            EnsureFitsHostFrame(new SelectionSetsSnapshotImportRequest
            {
                Package = package,
                TargetFolderPath = targetFolderPath,
                ConflictPolicy = normalizedConflict,
                RemapIdMode = normalizedRemap,
                IncludeComments = includeComments,
                Apply = apply,
                PreviewLimit = previewLimit,
            }),
            cancellationToken,
            targetHost,
            TransferHostTimeoutMs).ConfigureAwait(false);

        CopySelectionSetImportOutcome(result, importResponse);
        return result;
    }

    [McpServerTool]
    [Description("Fast structured transfer of Clash Detective test definitions (test type, tolerance, composite/priority/assignee settings, ignore rules, comments, Selection Set bindings, and explicit item selections with GUID->ElementId->path->name remapping) between two open Navisworks instances, from a closed .nwd/.nwf/.nwc file via hidden AutomationRunner (sourceFilePath), or via a portable navishelper_clash_tests_v1 JSON package. Automatically transfers referenced Search/Selection Sets first when autoTransferReferencedSets=true. Dry-run by default; pass apply=true to mutate target or write exportPath.")]
    [ToolCapabilities(ToolEffects.Document | ToolEffects.Files | ToolEffects.Host, RequiresHost = true, RequiresDocument = true)]
    public Task<TransferClashTestsResponse> TransferClashTests(
        [Description("Source Navisworks instance_id from list_navisworks_hosts for instance-to-instance transfer or JSON export.")] string sourceInstanceId = "",
        [Description("Target Navisworks instance_id from list_navisworks_hosts for instance-to-instance transfer, hidden-file, or JSON import.")] string targetInstanceId = "",
        [Description("Optional absolute .json path to write a navishelper_clash_tests_v1 snapshot (including referenced sets when autoTransferReferencedSets=true). UNC paths are refused unless NAVISHELPER_TRANSFER_ALLOW_UNC=1.")] string exportPath = "",
        [Description("Optional absolute .json path of a navishelper_clash_tests_v1 snapshot to import. Must end with .json; UNC paths are refused unless NAVISHELPER_TRANSFER_ALLOW_UNC=1.")] string importPath = "",
        [Description("Optional exact clash test names to transfer (union with namePrefix). Empty transfers all tests.")] List<string> testNames = null,
        [Description("Optional clash test name prefix filter.")] string namePrefix = "",
        [Description("Existing target clash test conflict policy: skip, overwrite, or duplicate. Default is skip.")] string conflictPolicy = SavedViewpointTransferConstants.ConflictSkip,
        [Description("Automatically export/transfer referenced Search and Selection Sets (including transitive scope sets) before importing clash tests. Default is true.")] bool autoTransferReferencedSets = true,
        [Description("Optional target folder path under Sets where referenced sets are placed or looked up.")] string targetSetFolderPath = "",
        [Description("ID remapping mode for auto-transferred Search Sets: auto, warn, or off. Default is auto.")] string remapIdMode = SelectionSetTransferConstants.RemapIdAuto,
        [Description("Include clash test comments. Default is true.")] bool includeComments = true,
        [Description("Maximum explicit model items captured per clash side when a side uses explicit items instead of sets. Default is 5000, maximum is 50000.")] int maxExplicitItemsPerSide = ClashTestTransferSnapshotConstants.DefaultMaxExplicitItemsPerSide,
        [Description("Overwrite exportPath if it already exists. Default is false.")] bool overwriteExistingExport = false,
        [Description("Maximum planned/transferred tests returned in preview. Default is 200, maximum is 1000.")] int previewLimit = ClashTestTransferSnapshotConstants.DefaultPreviewLimit,
        [Description("False previews and resolves set/item bindings without mutating target or writing exportPath; true executes transfer/export. Default is false.")] bool apply = false,
        [Description("Optional source Navisworks version when sourceInstanceId is empty or reading sourceFilePath.")] string sourceNavisworksVersion = "",
        [Description("Optional target Navisworks version when targetInstanceId is empty.")] string targetNavisworksVersion = "",
        [Description("Optional absolute path to a closed .nwd/.nwf/.nwc source file to read in hidden headless mode (mutually exclusive with sourceInstanceId and importPath). UNC paths are refused unless NAVISHELPER_TRANSFER_ALLOW_UNC=1.")] string sourceFilePath = "",
        [Description("Optional timeout in seconds for hidden AutomationRunner export when sourceFilePath is set (30-3600; 0 uses default 300).")] int timeoutSeconds = 0,
        [Description("Bind explicit items only by unique full root name (ordinal ignore case), ignoring source IDs. " +
            "No child traversal or fallback; unresolved roots block test writes. Default false.")]
        bool rootsOnly = false,
        CancellationToken cancellationToken = default)
    {
        return TransferClashTestsInternalAsync(
            sourceInstanceId,
            targetInstanceId,
            exportPath,
            importPath,
            sourceFilePath,
            testNames,
            namePrefix,
            conflictPolicy,
            autoTransferReferencedSets,
            targetSetFolderPath,
            remapIdMode,
            includeComments,
            maxExplicitItemsPerSide,
            overwriteExistingExport,
            previewLimit,
            apply,
            sourceNavisworksVersion,
            targetNavisworksVersion,
            plannedAvailableSetPathsOverride: null,
            remappedSetPathsOverride: null,
            preExported: null,
            fromHiddenBundle: false,
            timeoutSeconds: timeoutSeconds,
            rootsOnly: rootsOnly,
            cancellationToken);
    }

    [McpServerTool]
    [Description("Unified fast cross-instance transfer orchestrator that transfers Search/Selection Sets, Clash Tests, and Saved Viewpoints between two open Navisworks instances or from a closed .nwd/.nwf/.nwc file (opened once in hidden headless mode via sourceFilePath) in strict dependency order (selection_sets -> clash_tests -> viewpoints) with automatic ID->name remapping. Dry-run by default; pass apply=true to mutate target.")]
    [ToolCapabilities(ToolEffects.Document | ToolEffects.Host, RequiresHost = true, RequiresDocument = true)]
    public async Task<TransferProjectDataResponse> TransferProjectData(
        [Description("Source Navisworks instance_id from list_navisworks_hosts (mutually exclusive with sourceFilePath).")] string sourceInstanceId = "",
        [Description("Target Navisworks instance_id from list_navisworks_hosts (required when sourceInstanceId is set; optional for active host when using sourceFilePath).")] string targetInstanceId = "",
        [Description("Optional categories to transfer: selection_sets, clash_tests, viewpoints. Empty transfers all three in dependency order.")] List<string> include = null,
        [Description("Existing target item conflict policy: skip, overwrite, or duplicate. Default is skip.")] string conflictPolicy = SavedViewpointTransferConstants.ConflictSkip,
        [Description("How to handle Search Set ID conditions that changed in target: auto, warn, or off. Default is auto.")] string remapIdMode = SelectionSetTransferConstants.RemapIdAuto,
        [Description("Auto-transfer referenced sets when clash_tests is requested without selection_sets. Default is true.")] bool autoTransferReferencedSets = true,
        [Description("Optional target parent folder path for transferred sets and viewpoints. Empty imports into root.")] string targetFolderPath = "",
        [Description("Include comments across sets, clash tests, and viewpoints. Default is true.")] bool includeComments = true,
        [Description("Include viewpoint visibility/appearance overrides. Default is true.")] bool includeViewpointOverrides = true,
        [Description("False previews all requested stages without mutating target; true executes transfer in dependency order. Default is false.")] bool apply = false,
        [Description("Optional source Navisworks version.")] string sourceNavisworksVersion = "",
        [Description("Optional target Navisworks version.")] string targetNavisworksVersion = "",
        [Description("Optional absolute path to a closed .nwd/.nwf/.nwc source file to read once in hidden headless mode (mutually exclusive with sourceInstanceId). UNC paths are refused unless NAVISHELPER_TRANSFER_ALLOW_UNC=1.")] string sourceFilePath = "",
        [Description("Optional timeout in seconds for hidden AutomationRunner export when sourceFilePath is set (30-3600; 0 uses default 300).")] int timeoutSeconds = 0,
        CancellationToken cancellationToken = default)
    {
        var hasSourceInstance = !string.IsNullOrWhiteSpace(sourceInstanceId);
        var hasSourceFile = !string.IsNullOrWhiteSpace(sourceFilePath);
        if (hasSourceInstance == hasSourceFile)
            throw new ArgumentException("Specify exactly one of sourceInstanceId or sourceFilePath for transfer_project_data.");
        if (hasSourceFile)
            HiddenFileTransferRunner.NormalizeTimeoutSeconds(timeoutSeconds);
        if (hasSourceInstance)
        {
            if (string.IsNullOrWhiteSpace(targetInstanceId))
                throw new ArgumentException("targetInstanceId is required when transferring between two open Navisworks instances.");
            if (string.Equals(sourceInstanceId.Trim(), targetInstanceId.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("sourceInstanceId and targetInstanceId must refer to two different Navisworks instances.");
        }

        var order = ClashTestTransferSnapshotHelper.ResolveProjectDataOrder(include);
        if (order == null || order.Count == 0)
            throw new ArgumentException("include entries must be selection_sets (sets), clash_tests (clash), or viewpoints (saved_viewpoints).", nameof(include));

        var normalizedConflict = SavedViewpointTransferHelper.NormalizeConflictPolicy(conflictPolicy);
        if (normalizedConflict == null)
            throw new ArgumentException("conflictPolicy must be skip, overwrite, or duplicate.", nameof(conflictPolicy));
        var normalizedRemap = SelectionSetTransferHelper.NormalizeRemapIdMode(remapIdMode);
        if (normalizedRemap == null)
            throw new ArgumentException("remapIdMode must be auto, warn, or off.", nameof(remapIdMode));

        var resolvedSourceFile = hasSourceFile ? HiddenFileTransferRunner.ValidateSourceFilePath(sourceFilePath) : string.Empty;

        var pinnedTargetId = targetInstanceId?.Trim() ?? string.Empty;
        var fallbackVersion = targetNavisworksVersion;
        if (string.IsNullOrEmpty(pinnedTargetId))
        {
            var hostStatus = await _hostBridgeClient.HostStatusAsync(
                new HostStatusRequest(), cancellationToken, CreateTarget(string.Empty, targetNavisworksVersion)).ConfigureAwait(false);
            if (hostStatus == null || string.IsNullOrWhiteSpace(hostStatus.InstanceId))
                throw new InvalidOperationException("Could not pin target Navisworks instance for transfer_project_data; pass targetInstanceId explicitly.");
            pinnedTargetId = hostStatus.InstanceId.Trim();
            if (string.IsNullOrWhiteSpace(fallbackVersion) && !string.IsNullOrWhiteSpace(hostStatus.NavisworksVersion))
                fallbackVersion = hostStatus.NavisworksVersion.Trim();
        }

        var response = new TransferProjectDataResponse
        {
            Mode = hasSourceFile ? "file_to_instance" : "instance_to_instance",
            Apply = apply,
            SourceInstanceId = sourceInstanceId?.Trim() ?? string.Empty,
            SourceFilePath = resolvedSourceFile,
            TargetInstanceId = pinnedTargetId,
            ExecutedOrder = order,
        };

        HiddenTransferExportBundle hiddenBundle = null;
        if (hasSourceFile)
        {
            var wantsSets = order.Contains("selection_sets");
            var wantsClashes = order.Contains("clash_tests");
            var wantsVps = order.Contains("viewpoints");
            hiddenBundle = await ExportHiddenFileAsync(
                response.SourceFilePath,
                new HiddenTransferExportRequest
                {
                    ExportSelectionSets = wantsSets,
                    SelectionSetsRequest = wantsSets ? new SelectionSetsSnapshotExportRequest { IncludeComments = includeComments } : null,
                    ExportClashTests = wantsClashes,
                    ClashTestsRequest = wantsClashes ? new ClashTestsSnapshotExportRequest { IncludeComments = includeComments } : null,
                    AutoExportReferencedSets = wantsClashes && !wantsSets && autoTransferReferencedSets,
                    ReferencedSetsIncludeComments = includeComments,
                    ExportViewpoints = wantsVps,
                    ViewpointsRequest = wantsVps ? new SavedViewpointsSnapshotExportRequest { IncludeComments = includeComments, IncludeOverrides = includeViewpointOverrides } : null,
                },
                sourceNavisworksVersion, fallbackVersion, timeoutSeconds, cancellationToken).ConfigureAwait(false);
            if (hiddenBundle == null)
                throw new InvalidOperationException("Hidden file export did not return a transfer bundle.");
            if (wantsSets && hiddenBundle.SelectionSets?.Package == null)
                throw new InvalidOperationException("Hidden file export did not return a selection sets snapshot.");
            if (wantsClashes && hiddenBundle.ClashTests?.Package == null)
                throw new InvalidOperationException("Hidden file export did not return a clash tests snapshot.");
            if (wantsVps && hiddenBundle.Viewpoints?.Package == null)
                throw new InvalidOperationException("Hidden file export did not return a viewpoints snapshot.");
            MergeWarnings(response.Warnings, hiddenBundle.Warnings);
        }

        List<string> plannedAvailableSets = null;
        Dictionary<string, string> remappedSetPaths = null;
        var executedSets = false;
        string partialStopReason = null; string partialStage = null;
        var executedStages = new List<string>();

        foreach (var stage in order)
        {
            cancellationToken.ThrowIfCancellationRequested();
            executedStages.Add(stage);
            if (stage == "selection_sets")
            {
                response.SelectionSets = hiddenBundle != null
                    ? await ImportPreExportedSelectionSetsAsync(hiddenBundle.SelectionSets, pinnedTargetId, targetNavisworksVersion, targetFolderPath, normalizedConflict, normalizedRemap, includeComments, apply, cancellationToken).ConfigureAwait(false)
                    : await TransferSelectionSets(
                    sourceInstanceId: sourceInstanceId,
                    targetInstanceId: pinnedTargetId,
                    targetFolderPath: targetFolderPath,
                    conflictPolicy: normalizedConflict,
                    remapIdMode: normalizedRemap,
                    includeComments: includeComments,
                    previewLimit: SelectionSetTransferConstants.MaxPreviewLimit,
                    apply: apply,
                    sourceNavisworksVersion: sourceNavisworksVersion,
                    targetNavisworksVersion: targetNavisworksVersion,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                executedSets = true;
                MergeWarnings(response.Warnings, response.SelectionSets.Warnings);
                remappedSetPaths = CollectRemappedSetPaths(response.SelectionSets);
                if (!apply)
                {
                    plannedAvailableSets = CollectPlannedAvailableSetPaths(response.SelectionSets, package: null);
                }
                if (response.SelectionSets.Partial) { partialStopReason = response.SelectionSets.StopReason; partialStage = stage; break; }
            }
            else if (stage == "clash_tests")
            {
                response.ClashTests = await TransferClashTestsInternalAsync(
                    sourceInstanceId: sourceInstanceId,
                    targetInstanceId: pinnedTargetId,
                    exportPath: string.Empty,
                    importPath: string.Empty,
                    sourceFilePath: response.SourceFilePath,
                    testNames: null,
                    namePrefix: string.Empty,
                    conflictPolicy: normalizedConflict,
                    autoTransferReferencedSets: !executedSets && autoTransferReferencedSets,
                    targetSetFolderPath: targetFolderPath,
                    remapIdMode: normalizedRemap,
                    includeComments: includeComments,
                    maxExplicitItemsPerSide: ClashTestTransferSnapshotConstants.DefaultMaxExplicitItemsPerSide,
                    overwriteExistingExport: false,
                    previewLimit: ClashTestTransferSnapshotConstants.DefaultPreviewLimit,
                    apply: apply,
                    sourceNavisworksVersion: sourceNavisworksVersion,
                    targetNavisworksVersion: targetNavisworksVersion,
                    plannedAvailableSetPathsOverride: plannedAvailableSets,
                    remappedSetPathsOverride: remappedSetPaths,
                    preExported: hiddenBundle?.ClashTests,
                    fromHiddenBundle: hiddenBundle != null,
                    timeoutSeconds: timeoutSeconds,
                    rootsOnly: false,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                MergeWarnings(response.Warnings, response.ClashTests.Warnings);
                if (response.ClashTests.Partial) { partialStopReason = response.ClashTests.StopReason; partialStage = stage; break; }
            }
            else if (stage == "viewpoints")
            {
                response.Viewpoints = hiddenBundle != null
                    ? await ImportPreExportedViewpointsAsync(hiddenBundle.Viewpoints, pinnedTargetId, targetNavisworksVersion, targetFolderPath, normalizedConflict, includeComments, includeViewpointOverrides, apply, cancellationToken).ConfigureAwait(false)
                    : await TransferSavedViewpoints(
                    sourceInstanceId: sourceInstanceId,
                    targetInstanceId: pinnedTargetId,
                    targetFolderPath: targetFolderPath,
                    conflictPolicy: normalizedConflict,
                    includeComments: includeComments,
                    includeOverrides: includeViewpointOverrides,
                    apply: apply,
                    sourceNavisworksVersion: sourceNavisworksVersion,
                    targetNavisworksVersion: targetNavisworksVersion,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                MergeWarnings(response.Warnings, response.Viewpoints.Warnings);
                if (response.Viewpoints.Partial) { partialStopReason = response.Viewpoints.StopReason; partialStage = stage; break; }
            }
        }

        response.Applied = apply;
        var anyChanged = (response.SelectionSets?.Changed == true)
            || (response.ClashTests?.Changed == true)
            || (response.Viewpoints?.Changed == true);
        response.Changed = apply ? (bool?)anyChanged : null;
        response.Partial = !string.IsNullOrEmpty(partialStopReason);
        response.StopReason = response.Partial ? partialStopReason : null;
        if (response.Partial)
        {
            response.ExecutedOrder = executedStages;
            response.Message =
                $"Partial project data transfer ({partialStopReason}): stopped at stage '{partialStage}' ({string.Join(" -> ", executedStages)}).";
            MergeWarnings(response.Warnings, new[] { response.Message });
            return response;
        }
        response.Message = apply
            ? $"Completed project data transfer ({response.Mode}) in order [{string.Join(" -> ", order)}]."
            : $"Dry-run only (apply=false): planned project data transfer ({response.Mode}) in order [{string.Join(" -> ", order)}]. Pass apply=true to apply.";
        return response;
    }

    private async Task<TransferSelectionSetsResponse> ImportPreExportedSelectionSetsAsync(
        SelectionSetsSnapshotExportResponse exported, string targetInstanceId, string targetNavisworksVersion,
        string targetFolderPath, string conflictPolicy, string remapIdMode, bool includeComments, bool apply, CancellationToken cancellationToken)
    {
        if (exported?.Package == null)
            throw new InvalidOperationException("Hidden file export did not return a selection sets snapshot.");
        var result = new TransferSelectionSetsResponse
        {
            Mode = "file_to_instance", Apply = apply, TargetInstanceId = targetInstanceId,
            SourceDocument = exported.SourceDocument ?? string.Empty,
            TargetFolderPath = SavedViewpointTransferHelper.NormalizeRelativePath(targetFolderPath),
            ConflictPolicy = conflictPolicy, RemapIdMode = remapIdMode,
            ExportedFolderCount = exported.FolderCount, ExportedSearchSetCount = exported.SearchSetCount,
            ExportedSelectionSetCount = exported.SelectionSetCount, IdConditionAnchorCount = exported.IdConditionAnchorCount,
        };
        MergeWarnings(result.Warnings, exported.Warnings);
        var importResponse = await _hostBridgeClient.SelectionSetsSnapshotImportAsync(
            EnsureFitsHostFrame(new SelectionSetsSnapshotImportRequest
            {
                Package = exported.Package, TargetFolderPath = targetFolderPath, ConflictPolicy = conflictPolicy,
                RemapIdMode = remapIdMode, IncludeComments = includeComments, Apply = apply,
                PreviewLimit = SelectionSetTransferConstants.MaxPreviewLimit,
            }),
            cancellationToken, CreateTarget(targetInstanceId, targetNavisworksVersion), TransferHostTimeoutMs).ConfigureAwait(false);
        CopySelectionSetImportOutcome(result, importResponse);
        return result;
    }

    private async Task<TransferSavedViewpointsResponse> ImportPreExportedViewpointsAsync(
        SavedViewpointsSnapshotExportResponse exported, string targetInstanceId, string targetNavisworksVersion,
        string targetFolderPath, string conflictPolicy, bool includeComments, bool includeOverrides, bool apply, CancellationToken cancellationToken)
    {
        if (exported?.Package == null)
            throw new InvalidOperationException("Hidden file export did not return a viewpoints snapshot.");
        var result = new TransferSavedViewpointsResponse
        {
            Mode = "file_to_instance", Apply = apply, TargetInstanceId = targetInstanceId,
            SourceDocument = exported.SourceDocument ?? string.Empty,
            TargetFolderPath = SavedViewpointTransferHelper.NormalizeRelativePath(targetFolderPath),
            ConflictPolicy = conflictPolicy,
            ExportedFolderCount = exported.FolderCount, ExportedViewpointCount = exported.ViewpointCount,
            ViewpointsWithSectioning = exported.ViewpointsWithSectioning, ViewpointsWithRedlines = exported.ViewpointsWithRedlines,
            ViewpointsWithComments = exported.ViewpointsWithComments, ViewpointsWithOverrides = exported.ViewpointsWithOverrides,
        };
        MergeWarnings(result.Warnings, exported.Warnings);
        var importResponse = await _hostBridgeClient.SavedViewpointsSnapshotImportAsync(
            EnsureFitsHostFrame(new SavedViewpointsSnapshotImportRequest
            {
                Package = exported.Package, TargetFolderPath = targetFolderPath, ConflictPolicy = conflictPolicy,
                IncludeSectioning = true, IncludeRedlines = true, IncludeComments = includeComments,
                IncludeOverrides = includeOverrides, Apply = apply,
                PreviewLimit = SavedViewpointTransferConstants.DefaultPreviewLimit,
            }),
            cancellationToken, CreateTarget(targetInstanceId, targetNavisworksVersion), TransferHostTimeoutMs).ConfigureAwait(false);
        CopyImportOutcome(result, importResponse);
        return result;
    }

    private async Task<TransferClashTestsResponse> TransferClashTestsInternalAsync(
        string sourceInstanceId,
        string targetInstanceId,
        string exportPath,
        string importPath,
        string sourceFilePath,
        List<string> testNames,
        string namePrefix,
        string conflictPolicy,
        bool autoTransferReferencedSets,
        string targetSetFolderPath,
        string remapIdMode,
        bool includeComments,
        int maxExplicitItemsPerSide,
        bool overwriteExistingExport,
        int previewLimit,
        bool apply,
        string sourceNavisworksVersion,
        string targetNavisworksVersion,
        List<string> plannedAvailableSetPathsOverride,
        Dictionary<string, string> remappedSetPathsOverride,
        ClashTestsSnapshotExportResponse preExported,
        bool fromHiddenBundle,
        int timeoutSeconds,
        bool rootsOnly,
        CancellationToken cancellationToken)
    {
        var mode = ResolveTransferMode(sourceInstanceId, targetInstanceId, exportPath, importPath, sourceFilePath);
        var resolvedImport = !string.IsNullOrWhiteSpace(importPath) ? ResolveFullPath(importPath, nameof(importPath)) : string.Empty;
        var resolvedExport = !string.IsNullOrWhiteSpace(exportPath) ? ResolveFullPath(exportPath, nameof(exportPath)) : string.Empty;
        var normalizedConflict = SavedViewpointTransferHelper.NormalizeConflictPolicy(conflictPolicy);
        if (normalizedConflict == null)
            throw new ArgumentException("conflictPolicy must be skip, overwrite, or duplicate.", nameof(conflictPolicy));
        var normalizedRemap = SelectionSetTransferHelper.NormalizeRemapIdMode(remapIdMode);
        if (normalizedRemap == null)
            throw new ArgumentException("remapIdMode must be auto, warn, or off.", nameof(remapIdMode));

        var result = new TransferClashTestsResponse
        {
            Mode = mode,
            Apply = apply,
            SourceInstanceId = sourceInstanceId?.Trim() ?? string.Empty,
            TargetInstanceId = targetInstanceId?.Trim() ?? string.Empty,
            ConflictPolicy = normalizedConflict,
            AutoTransferReferencedSets = autoTransferReferencedSets,
        };

        ClashTestTransferSnapshotPackage package;
        if (mode == "import_json")
        {
            package = ReadClashTestPackage(resolvedImport);
            result.ImportPath = resolvedImport;
            result.SourceDocument = package.SourceDocument ?? string.Empty;
            result.ExportedTestCount = package.Tests?.Count ?? 0;
            result.ReferencedSetCount = package.ReferencedSetPaths?.Count ?? 0;
            MergeWarnings(result.Warnings, package.Warnings);
        }
        else
        {
            ClashTestsSnapshotExportResponse exportResponse;
            var isHiddenFile = mode == "file_to_instance" || mode == "file_to_json";
            if (fromHiddenBundle)
            {
                exportResponse = preExported
                    ?? throw new InvalidOperationException("Hidden file export did not return a clash tests snapshot.");
            }
            else if (preExported != null)
            {
                exportResponse = preExported;
            }
            else
            {
                var exportRequest = new ClashTestsSnapshotExportRequest
                {
                    TestNames = testNames ?? new List<string>(),
                    NamePrefix = namePrefix,
                    IncludeComments = includeComments,
                    MaxExplicitItemsPerSide = maxExplicitItemsPerSide,
                };
                if (isHiddenFile)
                {
                    var bundle = await ExportHiddenFileAsync(
                        sourceFilePath,
                        new HiddenTransferExportRequest
                        {
                            ExportClashTests = true,
                            ClashTestsRequest = exportRequest,
                            AutoExportReferencedSets = autoTransferReferencedSets,
                            ReferencedSetsIncludeComments = includeComments,
                        },
                        sourceNavisworksVersion, targetNavisworksVersion, timeoutSeconds, cancellationToken).ConfigureAwait(false);
                    if (bundle == null)
                        throw new InvalidOperationException("Hidden file export did not return a clash tests snapshot.");
                    MergeWarnings(result.Warnings, bundle.Warnings);
                    exportResponse = bundle.ClashTests ?? throw new InvalidOperationException("Hidden file export did not return a clash tests snapshot.");
                }
                else
                {
                    var sourceTarget = CreateTarget(sourceInstanceId, sourceNavisworksVersion);
                    exportResponse = await _hostBridgeClient.ClashTestsSnapshotExportAsync(
                        exportRequest, cancellationToken, sourceTarget, TransferHostTimeoutMs).ConfigureAwait(false);
                    ThrowIfTruncatedPackage(exportResponse.Truncated, "Clash tests");
                }
            }

            package = exportResponse.Package ?? throw new InvalidOperationException("Clash tests export returned an empty package.");
            result.SourceDocument = exportResponse.SourceDocument ?? string.Empty;
            result.ExportedTestCount = exportResponse.TestCount;
            result.ReferencedSetCount = exportResponse.ReferencedSetCount;
            MergeWarnings(result.Warnings, exportResponse.Warnings);

            if (!isHiddenFile && preExported == null && autoTransferReferencedSets && package.ReferencedSetPaths != null && package.ReferencedSetPaths.Count > 0)
            {
                var sourceTarget = CreateTarget(sourceInstanceId, sourceNavisworksVersion);
                package.ReferencedSetsPackage = await ExportReferencedSetsWithClosureAsync(
                    sourceTarget, package.ReferencedSetPaths, includeComments, result.Warnings, cancellationToken).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(resolvedExport))
            {
                result.ExportPath = resolvedExport;
                if (apply)
                {
                    var written = WriteJsonPackage(resolvedExport, package, overwriteExistingExport);
                    result.ExportWritten = true;
                    result.ExportBytesWritten = written.BytesWritten;
                    result.ExportSha256 = written.Sha256;
                }
            }
        }

        if (mode == "export_json" || mode == "file_to_json")
        {
            result.Applied = apply && result.ExportWritten;
            result.Changed = apply ? (bool?)result.ExportWritten : null;
            result.Message = apply
                ? $"Exported {result.ExportedTestCount} Clash Test(s) (with {result.ReferencedSetCount} referenced set path(s)) to '{result.ExportPath}'."
                : $"Dry-run only (apply=false): collected {result.ExportedTestCount} Clash Test(s) ({result.ReferencedSetCount} referenced set path(s)). Pass apply=true to write '{result.ExportPath}'.";
            return result;
        }

        var targetHost = CreateTarget(targetInstanceId, targetNavisworksVersion);
        var plannedAvailableSetPaths = plannedAvailableSetPathsOverride != null
            ? new List<string>(plannedAvailableSetPathsOverride)
            : new List<string>();
        var remappedSetPaths = remappedSetPathsOverride != null
            ? new Dictionary<string, string>(remappedSetPathsOverride, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var clashRequest = new ClashTestsSnapshotImportRequest
        {
            RootsOnly = rootsOnly,
            Package = package, TargetSetFolderPath = targetSetFolderPath, PlannedAvailableSetPaths = plannedAvailableSetPaths,
            RemappedSetPaths = remappedSetPaths, ConflictPolicy = normalizedConflict, IncludeComments = includeComments,
            Apply = apply, PreviewLimit = previewLimit,
        };
        // Measured once, in full, before any referenced set is imported; only the set-path collections grow later.
        var setPathBytes = HostRequestBytes(plannedAvailableSetPaths) + HostRequestBytes(remappedSetPaths);
        var clashRequestBytes = EnsureFitsHostFrame(HostRequestBytes(clashRequest));
        if (autoTransferReferencedSets && package.ReferencedSetsPackage != null && package.ReferencedSetsPackage.Nodes != null && package.ReferencedSetsPackage.Nodes.Count > 0)
        {
            var setsImport = await _hostBridgeClient.SelectionSetsSnapshotImportAsync(
                EnsureFitsHostFrame(new SelectionSetsSnapshotImportRequest
                {
                    Package = package.ReferencedSetsPackage,
                    TargetFolderPath = targetSetFolderPath,
                    ConflictPolicy = SavedViewpointTransferConstants.ConflictSkip,
                    RemapIdMode = normalizedRemap,
                    IncludeComments = includeComments,
                    Apply = apply,
                    PreviewLimit = SelectionSetTransferConstants.MaxPreviewLimit,
                }),
                cancellationToken,
                targetHost,
                TransferHostTimeoutMs).ConfigureAwait(false);

            var setsTransfer = new TransferSelectionSetsResponse
            {
                Mode = mode,
                Apply = apply,
                SourceInstanceId = result.SourceInstanceId,
                TargetInstanceId = result.TargetInstanceId,
                SourceDocument = package.ReferencedSetsPackage.SourceDocument ?? string.Empty,
                TargetFolderPath = SavedViewpointTransferHelper.NormalizeRelativePath(targetSetFolderPath),
                ConflictPolicy = SavedViewpointTransferConstants.ConflictSkip,
                RemapIdMode = normalizedRemap,
                ExportedFolderCount = package.ReferencedSetsPackage.FolderCount,
                ExportedSearchSetCount = package.ReferencedSetsPackage.SearchSetCount,
                ExportedSelectionSetCount = package.ReferencedSetsPackage.SelectionSetCount,
            };
            CopySelectionSetImportOutcome(setsTransfer, setsImport);
            result.ReferencedSetsTransfer = setsTransfer;
            MergeWarnings(result.Warnings, setsTransfer.Warnings);
            if (setsTransfer.Partial)
            {
                result.Applied = apply;
                result.Changed = apply ? (bool?)(setsTransfer.Changed == true) : null;
                result.TargetDocument = setsTransfer.TargetDocument;
                result.Partial = true;
                result.StopReason = setsTransfer.StopReason;
                result.Message =
                    $"Partial clash tests transfer ({setsTransfer.StopReason}): stopped during referenced selection sets transfer; skipped clash test import.";
                MergeWarnings(result.Warnings, new[] { result.Message });
                return result;
            }

            foreach (var kv in CollectRemappedSetPaths(setsTransfer))
                remappedSetPaths[kv.Key] = kv.Value;

            if (!apply)
            {
                foreach (var planned in CollectPlannedAvailableSetPaths(setsTransfer, package.ReferencedSetsPackage))
                {
                    if (!plannedAvailableSetPaths.Contains(planned, StringComparer.OrdinalIgnoreCase))
                        plannedAvailableSetPaths.Add(planned);
                }
            }
        }

        EnsureFitsHostFrame(clashRequestBytes - setPathBytes + HostRequestBytes(plannedAvailableSetPaths) + HostRequestBytes(remappedSetPaths));
        var importResponse = await _hostBridgeClient.ClashTestsSnapshotImportAsync(
            clashRequest,
            cancellationToken,
            targetHost,
            TransferHostTimeoutMs).ConfigureAwait(false);

        CopyClashTestImportOutcome(result, importResponse);
        if (result.ReferencedSetsTransfer?.Changed == true && apply)
            result.Changed = true;
        return result;
    }

    private async Task<SelectionSetTransferPackage> ExportReferencedSetsWithClosureAsync(
        HostTargetOptions sourceTarget,
        List<string> initialSetPaths,
        bool includeComments,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        const int maxPasses = 16;
        var needed = new HashSet<string>(
            initialSetPaths
                .Select(SavedViewpointTransferHelper.NormalizeRelativePath)
                .Where(p => !string.IsNullOrEmpty(p)),
            StringComparer.OrdinalIgnoreCase);

        SelectionSetTransferPackage latestPackage = null;
        var missingTransitive = new List<string>();
        for (var pass = 0; pass < maxPasses && needed.Count > 0; pass++)
        {
            var export = await _hostBridgeClient.SelectionSetsSnapshotExportAsync(
                new SelectionSetsSnapshotExportRequest
                {
                    SetNames = needed.ToList(),
                    IncludeSearchSets = true,
                    IncludeSelectionSets = true,
                    IncludeComments = includeComments,
                    DetectIdConditions = true,
                },
                cancellationToken,
                sourceTarget,
                TransferHostTimeoutMs).ConfigureAwait(false);
            ThrowIfTruncatedPackage(export.Truncated, "Referenced selection sets");

            latestPackage = export.Package;
            MergeWarnings(warnings, export.Warnings);

            missingTransitive.Clear();
            if (latestPackage?.Nodes != null)
            {
                foreach (var node in latestPackage.Nodes)
                {
                    var scopePaths = node?.Search?.ScopeSetPaths;
                    if (scopePaths == null) continue;
                    foreach (var raw in scopePaths)
                    {
                        var norm = SavedViewpointTransferHelper.NormalizeRelativePath(raw);
                        if (!string.IsNullOrEmpty(norm) && needed.Add(norm))
                            missingTransitive.Add(norm);
                    }
                }
            }

            if (missingTransitive.Count == 0)
                break;
        }

        if (missingTransitive.Count > 0)
        {
            MergeWarnings(warnings, new[]
            {
                $"Transitive referenced Selection Set dependency chain exceeded {maxPasses} passes; {missingTransitive.Count} scope set(s) were not auto-exported (first: '{missingTransitive[0]}').",
            });
        }

        return latestPackage;
    }

    private static void ThrowIfTruncatedPackage(bool truncated, string what)
    {
        if (truncated)
            throw new InvalidOperationException(
                $"{what} snapshot reply was cut to fit the pipe frame. Export fewer items or use exportPath from a smaller scope.");
    }

    private static Dictionary<string, string> CollectRemappedSetPaths(TransferSelectionSetsResponse setsTransfer)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (setsTransfer == null)
            return map;

        if (setsTransfer.TransferredSetPaths != null && setsTransfer.TransferredSetPaths.Count > 0)
        {
            foreach (var kv in setsTransfer.TransferredSetPaths)
            {
                var src = SavedViewpointTransferHelper.NormalizeRelativePath(kv.Key);
                var dst = SavedViewpointTransferHelper.NormalizeRelativePath(kv.Value);
                if (!string.IsNullOrEmpty(src) && !string.IsNullOrEmpty(dst) && !string.Equals(src, dst, StringComparison.OrdinalIgnoreCase))
                    map[src] = dst;
            }
            return map;
        }

        if (setsTransfer.Preview == null)
            return map;

        foreach (var item in setsTransfer.Preview)
        {
            if (item == null || string.Equals(item.Type, "folder", StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.Equals(item.Action, "failed", StringComparison.OrdinalIgnoreCase))
                continue;

            var src = SavedViewpointTransferHelper.NormalizeRelativePath(item.SourcePath);
            var dst = SavedViewpointTransferHelper.NormalizeRelativePath(item.TargetPath);
            if (!string.IsNullOrEmpty(src) && !string.IsNullOrEmpty(dst) && !string.Equals(src, dst, StringComparison.OrdinalIgnoreCase))
                map[src] = dst;
        }
        return map;
    }

    private static List<string> CollectPlannedAvailableSetPaths(TransferSelectionSetsResponse setsTransfer, SelectionSetTransferPackage package)
    {
        var paths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var failedSourcePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (setsTransfer?.TransferredSetPaths != null && setsTransfer.TransferredSetPaths.Count > 0)
        {
            foreach (var kv in setsTransfer.TransferredSetPaths)
            {
                var src = SavedViewpointTransferHelper.NormalizeRelativePath(kv.Key);
                var dst = SavedViewpointTransferHelper.NormalizeRelativePath(kv.Value);
                if (!string.IsNullOrEmpty(dst) && seen.Add(dst))
                    paths.Add(dst);
                if (!string.IsNullOrEmpty(src) && seen.Add(src))
                    paths.Add(src);
            }
        }

        if (setsTransfer?.Preview != null)
        {
            foreach (var item in setsTransfer.Preview)
            {
                if (item == null || string.Equals(item.Type, "folder", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.Equals(item.Action, "failed", StringComparison.OrdinalIgnoreCase))
                {
                    var failedSrc = SavedViewpointTransferHelper.NormalizeRelativePath(item.SourcePath);
                    if (!string.IsNullOrEmpty(failedSrc))
                        failedSourcePaths.Add(failedSrc);
                    continue;
                }

                var targetPath = SavedViewpointTransferHelper.NormalizeRelativePath(item.TargetPath);
                if (!string.IsNullOrEmpty(targetPath) && seen.Add(targetPath))
                    paths.Add(targetPath);
                var sourcePath = SavedViewpointTransferHelper.NormalizeRelativePath(item.SourcePath);
                if (!string.IsNullOrEmpty(sourcePath) && seen.Add(sourcePath))
                    paths.Add(sourcePath);
            }
        }

        if (package?.Nodes != null)
        {
            var targetPrefix = SavedViewpointTransferHelper.NormalizeRelativePath(setsTransfer?.TargetFolderPath);
            foreach (var node in package.Nodes)
            {
                if (node == null || string.Equals(node.Type, "folder", StringComparison.OrdinalIgnoreCase))
                    continue;
                var rel = SavedViewpointTransferHelper.NormalizeRelativePath(node.RelativePath);
                if (string.IsNullOrEmpty(rel) || failedSourcePaths.Contains(rel))
                    continue;
                if (seen.Add(rel))
                    paths.Add(rel);
                if (!string.IsNullOrEmpty(targetPrefix))
                {
                    var rebased = SavedViewpointTransferHelper.CombinePath(targetPrefix, rel);
                    if (!string.IsNullOrEmpty(rebased) && seen.Add(rebased))
                        paths.Add(rebased);
                }
            }
        }
        return paths;
    }

    internal static string ResolveTransferMode(string sourceInstanceId, string targetInstanceId, string exportPath, string importPath, string sourceFilePath = "")
    {
        var hasSource = !string.IsNullOrWhiteSpace(sourceInstanceId);
        var hasSourceFile = !string.IsNullOrWhiteSpace(sourceFilePath);
        var hasTarget = !string.IsNullOrWhiteSpace(targetInstanceId);
        var hasExport = !string.IsNullOrWhiteSpace(exportPath);
        var hasImport = !string.IsNullOrWhiteSpace(importPath);

        if (hasSourceFile)
        {
            if (hasSource)
                throw new ArgumentException("Specify either sourceInstanceId or sourceFilePath, not both.");
            if (hasImport)
                throw new ArgumentException("Specify either sourceFilePath or importPath, not both.");
            return hasExport && !hasTarget ? "file_to_json" : "file_to_instance";
        }

        if (hasImport)
        {
            if (hasSource)
                throw new ArgumentException("Specify either sourceInstanceId or importPath, not both.");
            if (hasExport)
                throw new ArgumentException("exportPath cannot be combined with importPath.");
            return "import_json";
        }

        if (hasSource && hasTarget)
        {
            if (string.Equals(sourceInstanceId.Trim(), targetInstanceId.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("sourceInstanceId and targetInstanceId must refer to two different Navisworks instances.");
            return "instance_to_instance";
        }

        if (hasExport && !hasTarget)
            return "export_json";

        throw new ArgumentException(
            "Specify one transfer mode: (1) sourceInstanceId + targetInstanceId for fast instance-to-instance transfer, " +
            "(2) sourceFilePath (optionally with targetInstanceId or exportPath) to read a closed .nwd/.nwf/.nwc in hidden mode, " +
            "(3) exportPath (optionally with sourceInstanceId) to export a JSON package, or " +
            "(4) importPath (optionally with targetInstanceId) to import a JSON package.");
    }

    internal static SavedViewpointTransferPackage ReadTransferPackage(string fullPath) =>
        ReadJsonPackage<SavedViewpointTransferPackage>(
            fullPath,
            SavedViewpointTransferHelper.ValidatePackage,
            "Transfer package",
            "nodes");

    internal static SelectionSetTransferPackage ReadSelectionSetPackage(string fullPath) =>
        ReadJsonPackage<SelectionSetTransferPackage>(
            fullPath,
            SelectionSetTransferHelper.ValidatePackage,
            "Selection set transfer package",
            "nodes");

    internal static ClashTestTransferSnapshotPackage ReadClashTestPackage(string fullPath) =>
        ReadJsonPackage<ClashTestTransferSnapshotPackage>(
            fullPath,
            ClashTestTransferSnapshotHelper.ValidatePackage,
            "Clash test transfer package",
            "tests");

    private static T ReadJsonPackage<T>(string fullPath, Func<T, string> validator, string label, string collectionField)
    {
        fullPath = ResolveFullPath(fullPath, "importPath", expandEnvironmentVariables: false);
        var info = new FileInfo(fullPath);
        if (!info.Exists)
            throw new FileNotFoundException(label + " JSON file was not found: " + fullPath, fullPath);
        if (info.Length > MaxImportFileBytes)
            throw new InvalidOperationException($"{label} exceeds maximum supported size ({MaxImportFileBytes / (1024 * 1024)} MB).");

        var json = File.ReadAllText(fullPath, Encoding.UTF8);
        ValidateRequiredPackageJsonFields(json, label, collectionField);
        var package = JsonSerializer.Deserialize<T>(json, PackageJsonOptions);
        var error = validator(package);
        if (!string.IsNullOrEmpty(error))
            throw new InvalidOperationException(error);
        return package;
    }

    private static void ValidateRequiredPackageJsonFields(string json, string label, string collectionField)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException(label + " JSON root must be an object.");

        var hasSchema = false;
        var hasVersion = false;
        var hasCollection = false;
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (string.Equals(prop.Name, "schema", StringComparison.OrdinalIgnoreCase)) hasSchema = true;
            else if (string.Equals(prop.Name, "version", StringComparison.OrdinalIgnoreCase)) hasVersion = true;
            else if (string.Equals(prop.Name, collectionField, StringComparison.OrdinalIgnoreCase)) hasCollection = true;
        }
        if (!hasSchema || !hasVersion || !hasCollection)
            throw new InvalidOperationException($"{label} JSON must explicitly declare 'schema', 'version', and '{collectionField}'.");
    }

    // Refuses an import request the host pipe cannot carry before it is sent, instead of a bare
    // transport frame error. Chunked transfer is not supported, so the remedy is a narrower transfer.
    internal static T EnsureFitsHostFrame<T>(T request) where T : class
    {
        EnsureFitsHostFrame(HostRequestBytes(request));
        return request;
    }

    internal static long HostRequestBytes(object value) =>
        JsonSerializer.SerializeToUtf8Bytes(value, value.GetType(), HostBridgeClient.RequestJsonOptions).LongLength;

    private static long EnsureFitsHostFrame(long bytes)
    {
        if (bytes > MaxHostRequestBytes)
            throw new InvalidOperationException(ErrorCodes.SchemaViolation +
                $": the transfer package is {bytes / 1024} KB, over the {MaxHostRequestBytes / 1024} KB one host call can carry. " +
                "Narrow the transfer (folderPath, viewpointNames, fewer sets or tests, lower maxOverrideItemsPerViewpoint/maxExplicitItemsPerSet) and retry.");
        return bytes;
    }

    internal static (long BytesWritten, string Sha256) WriteTransferPackage(string fullPath, SavedViewpointTransferPackage package, bool overwrite) =>
        WriteJsonPackage(fullPath, package, overwrite);

    internal static (long BytesWritten, string Sha256) WriteJsonPackage<T>(string fullPath, T package, bool overwrite)
    {
        fullPath = ResolveFullPath(fullPath, "exportPath", expandEnvironmentVariables: false);
        if (File.Exists(fullPath) && !overwrite)
            throw new IOException("Export file already exists. Pass overwriteExistingExport=true or choose another exportPath.");

        var json = JsonSerializer.Serialize(package, PackageJsonOptions);
        var bytes = new UTF8Encoding(false).GetBytes(json);
        if (bytes.LongLength > MaxImportFileBytes)
            throw new InvalidOperationException($"Serialized transfer package ({bytes.LongLength / (1024 * 1024)} MB) exceeds the {MaxImportFileBytes / (1024 * 1024)} MB limit. Narrow folderPath or reduce maxOverrideItemsPerViewpoint/maxExplicitItemsPerSet.");

        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var tempPath = fullPath + ".partial." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            if (overwrite && File.Exists(fullPath))
                File.Replace(tempPath, fullPath, null);
            else
                File.Move(tempPath, fullPath);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }

        using var sha = SHA256.Create();
        var hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", string.Empty).ToLowerInvariant();
        return (bytes.LongLength, hash);
    }

    private static void CopySelectionSetImportOutcome(TransferSelectionSetsResponse target, SelectionSetsSnapshotImportResponse import)
    {
        if (import == null)
            return;
        target.Applied = import.Applied;
        target.Changed = import.Changed;
        target.Partial = import.Partial;
        target.StopReason = import.StopReason;
        target.TargetDocument = import.TargetDocument ?? string.Empty;
        target.CreatedFolderCount = import.CreatedFolderCount;
        target.CreatedSearchSetCount = import.CreatedSearchSetCount;
        target.CreatedSelectionSetCount = import.CreatedSelectionSetCount;
        target.OverwrittenSetCount = import.OverwrittenSetCount;
        target.SkippedSetCount = import.SkippedSetCount;
        target.FailedSetCount = import.FailedSetCount;
        target.CommentsAppliedCount = import.CommentsAppliedCount;
        target.IdConditionsKeptCount = import.IdConditionsKeptCount;
        target.IdConditionsRemappedCount = import.IdConditionsRemappedCount;
        target.ItemMatchStats = import.ItemMatchStats ?? new TransferItemMatchStats();
        target.TotalRemappedItemsCount = import.TotalRemappedItemsCount;
        target.RemappedItemsTruncated = import.RemappedItemsTruncated;
        target.RemappedItems = import.RemappedItems ?? new List<SelectionSetIdRemapRecord>();
        target.TotalNeedsRemapCount = import.TotalNeedsRemapCount;
        target.NeedsRemapTruncated = import.NeedsRemapTruncated;
        target.NeedsRemap = import.NeedsRemap ?? new List<TransferItemRemapWarning>();
        target.PreviewTruncated = import.PreviewTruncated;
        target.Preview = import.Preview ?? new List<SelectionSetTransferItemOutcome>();
        target.TransferredSetPaths = import.TransferredSetPaths ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        MergeWarnings(target.Warnings, import.Warnings);
        target.Message = import.Message;
    }

    private static void CopyClashTestImportOutcome(TransferClashTestsResponse target, ClashTestsSnapshotImportResponse import)
    {
        if (import == null)
            return;
        target.Applied = import.Applied;
        target.Changed = import.Changed;
        target.TargetDocument = import.TargetDocument ?? string.Empty;
        target.CreatedTestCount = import.CreatedTestCount;
        target.OverwrittenTestCount = import.OverwrittenTestCount;
        target.SkippedTestCount = import.SkippedTestCount;
        target.FailedTestCount = import.FailedTestCount;
        target.CommentsAppliedCount = import.CommentsAppliedCount;
        target.MissingSetPaths = import.MissingSetPaths ?? new List<string>();
        target.ItemMatchStats = import.ItemMatchStats ?? new TransferItemMatchStats();
        target.TotalNeedsRemapCount = import.TotalNeedsRemapCount;
        target.NeedsRemapTruncated = import.NeedsRemapTruncated;
        target.NeedsRemap = import.NeedsRemap ?? new List<TransferItemRemapWarning>();
        target.PreviewTruncated = import.PreviewTruncated;
        target.Preview = import.Preview ?? new List<ClashTestTransferItemOutcome>();
        MergeWarnings(target.Warnings, import.Warnings);
        target.Message = import.Message;
    }

    internal static string ResolveFullPath(string rawPath, string paramName, bool? allowUnc = null, bool expandEnvironmentVariables = true) =>
        HiddenFileTransferRunner.ValidateTransferFilePath(
            rawPath,
            paramName,
            JsonFileExtensions,
            requireExists: false,
            allowUnc: allowUnc,
            expandEnvironmentVariables: expandEnvironmentVariables);

    private static void CopyImportOutcome(TransferSavedViewpointsResponse target, SavedViewpointsSnapshotImportResponse import)
    {
        if (import == null)
            return;
        target.Applied = import.Applied;
        target.Changed = import.Changed;
        target.Partial = import.Partial;
        target.StopReason = import.StopReason;
        target.TargetDocument = import.TargetDocument ?? string.Empty;
        target.CreatedFolderCount = import.CreatedFolderCount;
        target.CreatedViewpointCount = import.CreatedViewpointCount;
        target.OverwrittenViewpointCount = import.OverwrittenViewpointCount;
        target.SkippedViewpointCount = import.SkippedViewpointCount;
        target.FailedViewpointCount = import.FailedViewpointCount;
        target.SectioningAppliedCount = import.SectioningAppliedCount;
        target.RedlinesAppliedCount = import.RedlinesAppliedCount;
        target.CommentsAppliedCount = import.CommentsAppliedCount;
        target.OverridesAppliedViewpointCount = import.OverridesAppliedViewpointCount;
        target.OverrideMatchStats = import.OverrideMatchStats ?? new TransferItemMatchStats();
        target.TotalNeedsRemapCount = import.TotalNeedsRemapCount;
        target.NeedsRemapTruncated = import.NeedsRemapTruncated;
        target.NeedsRemap = import.NeedsRemap ?? new List<TransferItemRemapWarning>();
        target.PreviewTruncated = import.PreviewTruncated;
        target.Preview = import.Preview ?? new List<SavedViewpointTransferItemOutcome>();
        MergeWarnings(target.Warnings, import.Warnings);
        target.Message = import.Message;
    }

    private static void MergeWarnings(List<string> destination, IEnumerable<string> source)
    {
        if (destination == null || source == null)
            return;
        foreach (var warning in source)
        {
            if (!string.IsNullOrWhiteSpace(warning) && !destination.Contains(warning))
                destination.Add(warning);
        }
    }
}
