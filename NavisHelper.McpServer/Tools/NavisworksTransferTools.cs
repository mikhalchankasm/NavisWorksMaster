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
    private const long MaxImportFileBytes = 50L * 1024 * 1024;
    private static readonly JsonSerializerOptions PackageJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public NavisworksTransferTools(NavisworksToolContext context)
        : base(context)
    {
    }

    [McpServerTool]
    [Description("Fast structured transfer of Saved Viewpoints (folders, cameras, sectioning/clip planes, redlines, comments, and optional hide/color overrides with GUID->ElementId->path->name remapping) between two open Navisworks instances or via a portable navishelper_viewpoints_v1 JSON package. Dry-run by default; pass apply=true to mutate target or write exportPath.")]
    [ToolCapabilities(ToolEffects.Document | ToolEffects.Files, RequiresHost = true, RequiresDocument = true)]
    public async Task<TransferSavedViewpointsResponse> TransferSavedViewpoints(
        [Description("Source Navisworks instance_id from list_navisworks_hosts for instance-to-instance transfer or JSON export.")] string sourceInstanceId = "",
        [Description("Target Navisworks instance_id from list_navisworks_hosts for instance-to-instance transfer or JSON import.")] string targetInstanceId = "",
        [Description("Optional absolute JSON path to write a full navishelper_viewpoints_v1 snapshot (export-only or side-car copy during transfer).")] string exportPath = "",
        [Description("Optional absolute JSON path of a navishelper_viewpoints_v1 snapshot to import into targetInstanceId (or active host).")] string importPath = "",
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
        [Description("Optional source Navisworks version when sourceInstanceId is empty.")] string sourceNavisworksVersion = "",
        [Description("Optional target Navisworks version when targetInstanceId is empty.")] string targetNavisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        var mode = ResolveTransferMode(sourceInstanceId, targetInstanceId, exportPath, importPath);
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
            var resolvedImport = ResolveFullPath(importPath, nameof(importPath));
            package = ReadTransferPackage(resolvedImport);
            result.ImportPath = resolvedImport;
            result.SourceDocument = package.SourceDocument ?? string.Empty;
            result.ExportedFolderCount = package.FolderCount;
            result.ExportedViewpointCount = package.ViewpointCount;
        }
        else
        {
            var sourceTarget = CreateTarget(sourceInstanceId, sourceNavisworksVersion);
            var exportResponse = await _hostBridgeClient.SavedViewpointsSnapshotExportAsync(
                new SavedViewpointsSnapshotExportRequest
                {
                    FolderPath = folderPath,
                    ViewpointNames = viewpointNames ?? new List<string>(),
                    NamePrefix = namePrefix,
                    IncludeSectioning = includeSectioning,
                    IncludeRedlines = includeRedlines,
                    IncludeComments = includeComments,
                    IncludeOverrides = includeOverrides,
                    MaxOverrideItemsPerViewpoint = maxOverrideItemsPerViewpoint,
                },
                cancellationToken,
                sourceTarget,
                TransferHostTimeoutMs).ConfigureAwait(false);

            package = exportResponse.Package;
            result.SourceDocument = exportResponse.SourceDocument ?? string.Empty;
            result.ExportedFolderCount = exportResponse.FolderCount;
            result.ExportedViewpointCount = exportResponse.ViewpointCount;
            result.ViewpointsWithSectioning = exportResponse.ViewpointsWithSectioning;
            result.ViewpointsWithRedlines = exportResponse.ViewpointsWithRedlines;
            result.ViewpointsWithComments = exportResponse.ViewpointsWithComments;
            result.ViewpointsWithOverrides = exportResponse.ViewpointsWithOverrides;
            MergeWarnings(result.Warnings, exportResponse.Warnings);

            if (!string.IsNullOrWhiteSpace(exportPath))
            {
                var resolvedExport = ResolveFullPath(exportPath, nameof(exportPath));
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

        if (mode == "export_json")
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
            new SavedViewpointsSnapshotImportRequest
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
            },
            cancellationToken,
            targetHost,
            TransferHostTimeoutMs).ConfigureAwait(false);

        CopyImportOutcome(result, importResponse);
        return result;
    }

    [McpServerTool]
    [Description("Fast structured transfer of Search Sets and Selection Sets (folders, full SearchConditions with OR-groups/scope, explicit items, comments, and automatic ID->name remapping when IDs change between files) between two open Navisworks instances or via a portable navishelper_selection_sets_v1 JSON package. Dry-run by default; pass apply=true to mutate target or write exportPath.")]
    [ToolCapabilities(ToolEffects.Document | ToolEffects.Files, RequiresHost = true, RequiresDocument = true)]
    public async Task<TransferSelectionSetsResponse> TransferSelectionSets(
        [Description("Source Navisworks instance_id from list_navisworks_hosts for instance-to-instance transfer or JSON export.")] string sourceInstanceId = "",
        [Description("Target Navisworks instance_id from list_navisworks_hosts for instance-to-instance transfer or JSON import.")] string targetInstanceId = "",
        [Description("Optional absolute JSON path to write a navishelper_selection_sets_v1 snapshot.")] string exportPath = "",
        [Description("Optional absolute JSON path of a navishelper_selection_sets_v1 snapshot to import.")] string importPath = "",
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
        [Description("Optional source Navisworks version when sourceInstanceId is empty.")] string sourceNavisworksVersion = "",
        [Description("Optional target Navisworks version when targetInstanceId is empty.")] string targetNavisworksVersion = "",
        CancellationToken cancellationToken = default)
    {
        var mode = ResolveTransferMode(sourceInstanceId, targetInstanceId, exportPath, importPath);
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
            var resolvedImport = ResolveFullPath(importPath, nameof(importPath));
            package = ReadSelectionSetPackage(resolvedImport);
            result.ImportPath = resolvedImport;
            result.SourceDocument = package.SourceDocument ?? string.Empty;
            result.ExportedFolderCount = package.FolderCount;
            result.ExportedSearchSetCount = package.SearchSetCount;
            result.ExportedSelectionSetCount = package.SelectionSetCount;
        }
        else
        {
            var sourceTarget = CreateTarget(sourceInstanceId, sourceNavisworksVersion);
            var exportResponse = await _hostBridgeClient.SelectionSetsSnapshotExportAsync(
                new SelectionSetsSnapshotExportRequest
                {
                    FolderPath = folderPath,
                    SetNames = setNames ?? new List<string>(),
                    NamePrefix = namePrefix,
                    IncludeSearchSets = includeSearchSets,
                    IncludeSelectionSets = includeSelectionSets,
                    IncludeComments = includeComments,
                    DetectIdConditions = detectIdConditions,
                    MaxExplicitItemsPerSet = maxExplicitItemsPerSet,
                },
                cancellationToken,
                sourceTarget,
                TransferHostTimeoutMs).ConfigureAwait(false);

            package = exportResponse.Package;
            result.SourceDocument = exportResponse.SourceDocument ?? string.Empty;
            result.ExportedFolderCount = exportResponse.FolderCount;
            result.ExportedSearchSetCount = exportResponse.SearchSetCount;
            result.ExportedSelectionSetCount = exportResponse.SelectionSetCount;
            result.IdConditionAnchorCount = exportResponse.IdConditionAnchorCount;
            MergeWarnings(result.Warnings, exportResponse.Warnings);

            if (!string.IsNullOrWhiteSpace(exportPath))
            {
                var resolvedExport = ResolveFullPath(exportPath, nameof(exportPath));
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

        if (mode == "export_json")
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
            new SelectionSetsSnapshotImportRequest
            {
                Package = package,
                TargetFolderPath = targetFolderPath,
                ConflictPolicy = normalizedConflict,
                RemapIdMode = normalizedRemap,
                IncludeComments = includeComments,
                Apply = apply,
                PreviewLimit = previewLimit,
            },
            cancellationToken,
            targetHost,
            TransferHostTimeoutMs).ConfigureAwait(false);

        CopySelectionSetImportOutcome(result, importResponse);
        return result;
    }

    internal static string ResolveTransferMode(string sourceInstanceId, string targetInstanceId, string exportPath, string importPath)
    {
        var hasSource = !string.IsNullOrWhiteSpace(sourceInstanceId);
        var hasTarget = !string.IsNullOrWhiteSpace(targetInstanceId);
        var hasExport = !string.IsNullOrWhiteSpace(exportPath);
        var hasImport = !string.IsNullOrWhiteSpace(importPath);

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
            "(2) exportPath (optionally with sourceInstanceId) to export a JSON package, or " +
            "(3) importPath (optionally with targetInstanceId) to import a JSON package.");
    }

    internal static SavedViewpointTransferPackage ReadTransferPackage(string fullPath) =>
        ReadJsonPackage<SavedViewpointTransferPackage>(
            fullPath,
            SavedViewpointTransferHelper.ValidatePackage,
            "Transfer package");

    internal static SelectionSetTransferPackage ReadSelectionSetPackage(string fullPath) =>
        ReadJsonPackage<SelectionSetTransferPackage>(
            fullPath,
            SelectionSetTransferHelper.ValidatePackage,
            "Selection set transfer package");

    private static T ReadJsonPackage<T>(string fullPath, Func<T, string> validator, string label)
    {
        var info = new FileInfo(fullPath);
        if (!info.Exists)
            throw new FileNotFoundException(label + " JSON file was not found: " + fullPath, fullPath);
        if (info.Length > MaxImportFileBytes)
            throw new InvalidOperationException($"{label} exceeds maximum supported size ({MaxImportFileBytes / (1024 * 1024)} MB).");

        var json = File.ReadAllText(fullPath, Encoding.UTF8);
        ValidateRequiredPackageJsonFields(json, label);
        var package = JsonSerializer.Deserialize<T>(json, PackageJsonOptions);
        var error = validator(package);
        if (!string.IsNullOrEmpty(error))
            throw new InvalidOperationException(error);
        return package;
    }

    private static void ValidateRequiredPackageJsonFields(string json, string label)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException(label + " JSON root must be an object.");

        var hasSchema = false;
        var hasVersion = false;
        var hasNodes = false;
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (string.Equals(prop.Name, "schema", StringComparison.OrdinalIgnoreCase)) hasSchema = true;
            else if (string.Equals(prop.Name, "version", StringComparison.OrdinalIgnoreCase)) hasVersion = true;
            else if (string.Equals(prop.Name, "nodes", StringComparison.OrdinalIgnoreCase)) hasNodes = true;
        }
        if (!hasSchema || !hasVersion || !hasNodes)
            throw new InvalidOperationException(label + " JSON must explicitly declare 'schema', 'version', and 'nodes'.");
    }

    internal static (long BytesWritten, string Sha256) WriteTransferPackage(string fullPath, SavedViewpointTransferPackage package, bool overwrite) =>
        WriteJsonPackage(fullPath, package, overwrite);

    internal static (long BytesWritten, string Sha256) WriteJsonPackage<T>(string fullPath, T package, bool overwrite)
    {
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
        MergeWarnings(target.Warnings, import.Warnings);
        target.Message = import.Message;
    }

    private static string ResolveFullPath(string rawPath, string paramName)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            throw new ArgumentException(paramName + " is required.", paramName);
        var expanded = Environment.ExpandEnvironmentVariables(rawPath.Trim());
        if (!Path.IsPathRooted(expanded))
            throw new ArgumentException(paramName + " must be an absolute path.", paramName);
        return Path.GetFullPath(expanded);
    }

    private static void CopyImportOutcome(TransferSavedViewpointsResponse target, SavedViewpointsSnapshotImportResponse import)
    {
        if (import == null)
            return;
        target.Applied = import.Applied;
        target.Changed = import.Changed;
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
