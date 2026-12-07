using System;
using System.Collections.Generic;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public static class SelectionSetTransferConstants
    {
        public const string Schema = "navishelper_selection_sets_v1";
        public const int Version = 1;
        public const int DefaultMaxExplicitItemsPerSet = 5000;
        public const int HardMaxExplicitItemsPerSet = 50000;
        public const int DefaultPreviewLimit = 200;
        public const int MaxPreviewLimit = 1000;
        public const int MaxRemapEntries = 200;
        public const string RemapIdAuto = "auto";
        public const string RemapIdWarn = "warn";
        public const string RemapIdOff = "off";
        public const string ScopeAll = "all";
        public const string ScopeEmpty = "empty";
        public const string ScopeExplicit = "explicit";
        public const string ScopeSelectionSets = "selection_sets";
    }

    public sealed class TransferVariantData
    {
        public string DataType { get; set; }
        public string StringValue { get; set; }
        public double? DoubleValue { get; set; }
        public long? Int64Value { get; set; }
        public ulong? UInt64Value { get; set; }
        public bool? BoolValue { get; set; }
        public DateTime? DateTimeUtc { get; set; }
        public string NamedConstantName { get; set; }
        public string NamedConstantDisplayName { get; set; }
        public double? PointX { get; set; }
        public double? PointY { get; set; }
        public double? PointZ { get; set; }
    }

    public sealed class TransferSearchCondition
    {
        public string CategoryName { get; set; }
        public string CategoryDisplayName { get; set; }
        public string PropertyName { get; set; }
        public string PropertyDisplayName { get; set; }
        public int Options { get; set; }
        public string Comparison { get; set; }
        public TransferVariantData Value { get; set; }
        public bool IsIdCondition { get; set; }
        public TransferModelItemRef IdAnchor { get; set; }
    }

    public sealed class TransferSearchDefinition
    {
        public string Locations { get; set; }
        public bool PruneBelowMatch { get; set; }
        public string ScopeKind { get; set; } = SelectionSetTransferConstants.ScopeAll;
        public List<TransferModelItemRef> ScopeItems { get; set; } = new List<TransferModelItemRef>();
        public List<string> ScopeSetPaths { get; set; } = new List<string>();
        public List<TransferSearchCondition> Conditions { get; set; } = new List<TransferSearchCondition>();
    }

    public sealed class SelectionSetTransferNode
    {
        public string Type { get; set; }
        public string Name { get; set; }
        public string RelativeFolderPath { get; set; }
        public string RelativePath { get; set; }
        public TransferSearchDefinition Search { get; set; }
        public List<TransferModelItemRef> ExplicitItems { get; set; } = new List<TransferModelItemRef>();
        public bool ExplicitItemsTruncated { get; set; }
        public List<SavedViewpointTransferComment> Comments { get; set; } = new List<SavedViewpointTransferComment>();
    }

    public sealed class SelectionSetTransferPackage
    {
        public string Schema { get; set; } = SelectionSetTransferConstants.Schema;
        public int Version { get; set; } = SelectionSetTransferConstants.Version;
        public DateTime CreatedAtUtc { get; set; }
        public string SourceDocument { get; set; }
        public string SourceUnits { get; set; }
        public int FolderCount { get; set; }
        public int SearchSetCount { get; set; }
        public int SelectionSetCount { get; set; }
        public List<SelectionSetTransferNode> Nodes { get; set; } = new List<SelectionSetTransferNode>();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class SelectionSetIdRemapRecord
    {
        public string SetPath { get; set; }
        public int ConditionIndex { get; set; }
        public string PropertyDisplayName { get; set; }
        public string OldValue { get; set; }
        public string NewValue { get; set; }
        public string MatchKind { get; set; }
        public string MatchedItemName { get; set; }
        public string MatchedItemPath { get; set; }
        public bool Applied { get; set; }
    }

    public sealed class SelectionSetTransferItemOutcome
    {
        public string Type { get; set; }
        public string Name { get; set; }
        public string SourcePath { get; set; }
        public string TargetPath { get; set; }
        public string Action { get; set; }
        public int ConditionCount { get; set; }
        public int ExplicitItemCount { get; set; }
        public int MatchedExplicitItemCount { get; set; }
        public int RemappedIdConditionCount { get; set; }
        public int NeedsRemapCount { get; set; }
        public string Warning { get; set; }
    }

    public sealed class SelectionSetsSnapshotExportRequest
    {
        public string FolderPath { get; set; }
        public List<string> SetNames { get; set; } = new List<string>();
        public string NamePrefix { get; set; }
        public bool? IncludeSearchSets { get; set; }
        public bool? IncludeSelectionSets { get; set; }
        public bool? IncludeComments { get; set; }
        public bool? DetectIdConditions { get; set; }
        public int? MaxExplicitItemsPerSet { get; set; }
    }

    public sealed class SelectionSetsSnapshotExportResponse
    {
        public bool Truncated { get; set; }
        public string SourceDocument { get; set; }
        public int FolderCount { get; set; }
        public int SearchSetCount { get; set; }
        public int SelectionSetCount { get; set; }
        public int IdConditionAnchorCount { get; set; }
        public SelectionSetTransferPackage Package { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class SelectionSetsSnapshotImportRequest
    {
        public SelectionSetTransferPackage Package { get; set; }
        public string TargetFolderPath { get; set; }
        public string ConflictPolicy { get; set; }
        public string RemapIdMode { get; set; }
        public bool? IncludeComments { get; set; }
        public bool? Apply { get; set; }
        public int? PreviewLimit { get; set; }
    }

    public sealed class SelectionSetsSnapshotImportResponse
    {
        public bool Apply { get; set; }
        public bool Applied { get; set; }
        public bool? Changed { get; set; }
        public bool Partial { get; set; }
        public string StopReason { get; set; }
        public string TargetDocument { get; set; }
        public string TargetFolderPath { get; set; }
        public string ConflictPolicy { get; set; }
        public string RemapIdMode { get; set; }
        public int PlannedFolderCount { get; set; }
        public int PlannedSearchSetCount { get; set; }
        public int PlannedSelectionSetCount { get; set; }
        public int CreatedFolderCount { get; set; }
        public int CreatedSearchSetCount { get; set; }
        public int CreatedSelectionSetCount { get; set; }
        public int OverwrittenSetCount { get; set; }
        public int SkippedSetCount { get; set; }
        public int FailedSetCount { get; set; }
        public int CommentsAppliedCount { get; set; }
        public int IdConditionsKeptCount { get; set; }
        public int IdConditionsRemappedCount { get; set; }
        public TransferItemMatchStats ItemMatchStats { get; set; } = new TransferItemMatchStats();
        public int TotalRemappedItemsCount { get; set; }
        public bool RemappedItemsTruncated { get; set; }
        public List<SelectionSetIdRemapRecord> RemappedItems { get; set; } = new List<SelectionSetIdRemapRecord>();
        public int TotalNeedsRemapCount { get; set; }
        public bool NeedsRemapTruncated { get; set; }
        public List<TransferItemRemapWarning> NeedsRemap { get; set; } = new List<TransferItemRemapWarning>();
        public bool PreviewTruncated { get; set; }
        public List<SelectionSetTransferItemOutcome> Preview { get; set; } = new List<SelectionSetTransferItemOutcome>();
        public Dictionary<string, string> TransferredSetPaths { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<string> Warnings { get; set; } = new List<string>();
        public string Message { get; set; }
    }

    public sealed class TransferSelectionSetsResponse
    {
        public string Mode { get; set; }
        public bool Apply { get; set; }
        public bool Applied { get; set; }
        public bool? Changed { get; set; }
        public bool Partial { get; set; }
        public string StopReason { get; set; }
        public string SourceInstanceId { get; set; }
        public string TargetInstanceId { get; set; }
        public string SourceDocument { get; set; }
        public string TargetDocument { get; set; }
        public string ExportPath { get; set; }
        public bool ExportWritten { get; set; }
        public long? ExportBytesWritten { get; set; }
        public string ExportSha256 { get; set; }
        public string ImportPath { get; set; }
        public string TargetFolderPath { get; set; }
        public string ConflictPolicy { get; set; }
        public string RemapIdMode { get; set; }
        public int ExportedFolderCount { get; set; }
        public int ExportedSearchSetCount { get; set; }
        public int ExportedSelectionSetCount { get; set; }
        public int IdConditionAnchorCount { get; set; }
        public int CreatedFolderCount { get; set; }
        public int CreatedSearchSetCount { get; set; }
        public int CreatedSelectionSetCount { get; set; }
        public int OverwrittenSetCount { get; set; }
        public int SkippedSetCount { get; set; }
        public int FailedSetCount { get; set; }
        public int CommentsAppliedCount { get; set; }
        public int IdConditionsKeptCount { get; set; }
        public int IdConditionsRemappedCount { get; set; }
        public TransferItemMatchStats ItemMatchStats { get; set; } = new TransferItemMatchStats();
        public int TotalRemappedItemsCount { get; set; }
        public bool RemappedItemsTruncated { get; set; }
        public List<SelectionSetIdRemapRecord> RemappedItems { get; set; } = new List<SelectionSetIdRemapRecord>();
        public int TotalNeedsRemapCount { get; set; }
        public bool NeedsRemapTruncated { get; set; }
        public List<TransferItemRemapWarning> NeedsRemap { get; set; } = new List<TransferItemRemapWarning>();
        public bool PreviewTruncated { get; set; }
        public List<SelectionSetTransferItemOutcome> Preview { get; set; } = new List<SelectionSetTransferItemOutcome>();
        public Dictionary<string, string> TransferredSetPaths { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<string> Warnings { get; set; } = new List<string>();
        public string Message { get; set; }
    }

    public static class SelectionSetTransferHelper
    {
        private static readonly HashSet<string> IdPropertyTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "id",
            "element id",
            "elementid",
            "lcrevitpropertyelementid",
            "entity handle",
            "lcopdwgentityhandle",
            "guid",
            "lcoanodeguid",
            "uniqueid",
            "unique id",
            "globalid",
            "global id",
            "ifcguid",
            "objectid",
            "object id",
            "refno",
            "reference number",
            "handle",
        };

        public static string NormalizeRemapIdMode(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return SelectionSetTransferConstants.RemapIdAuto;
            var normalized = value.Trim().ToLowerInvariant();
            if (normalized == SelectionSetTransferConstants.RemapIdAuto ||
                normalized == SelectionSetTransferConstants.RemapIdWarn ||
                normalized == SelectionSetTransferConstants.RemapIdOff)
            {
                return normalized;
            }
            return null;
        }

        public static string ResolveDuplicateSetName(string baseName, ICollection<string> existingSiblingNames)
        {
            var clean = string.IsNullOrWhiteSpace(baseName) ? "Transferred Set" : baseName.Trim();
            if (existingSiblingNames == null || !existingSiblingNames.Contains(clean))
                return clean;
            for (var n = 2; n < 10000; n++)
            {
                var candidate = clean + " (" + n + ")";
                if (!existingSiblingNames.Contains(candidate))
                    return candidate;
            }
            return clean + " (" + Guid.NewGuid().ToString("N").Substring(0, 6) + ")";
        }

        public static bool IsIdLikeCondition(
            string categoryName,
            string categoryDisplayName,
            string propertyName,
            string propertyDisplayName,
            string comparison)
        {
            if (!string.Equals(comparison, "Equal", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(comparison, "DisplayStringContains", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(comparison, "DisplayStringWildcard", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (MatchesIdToken(propertyName) || MatchesIdToken(propertyDisplayName))
                return true;

            if ((string.Equals(categoryDisplayName, "Element ID", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(categoryName, "LcRevitData_Element", StringComparison.OrdinalIgnoreCase)) &&
                string.Equals(propertyDisplayName, "Value", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        public static string ValidatePackage(SelectionSetTransferPackage package)
        {
            if (package == null)
                return "Selection set transfer package is required.";
            if (!string.Equals(package.Schema, SelectionSetTransferConstants.Schema, StringComparison.Ordinal))
                return "Unsupported selection set transfer schema '" + (package.Schema ?? string.Empty) + "'. Expected '" + SelectionSetTransferConstants.Schema + "'.";
            if (package.Version != SelectionSetTransferConstants.Version)
                return "Unsupported selection set transfer version " + package.Version + ". Expected " + SelectionSetTransferConstants.Version + ".";
            if (package.Nodes == null)
                return "Selection set transfer package nodes collection is missing.";
            return null;
        }

        public static string RebaseScopePath(string fullSetPath, string sourceFolderFilter)
        {
            var normalizedSet = SavedViewpointTransferHelper.NormalizeRelativePath(fullSetPath);
            var normalizedFolder = SavedViewpointTransferHelper.NormalizeRelativePath(sourceFolderFilter);
            if (string.IsNullOrEmpty(normalizedFolder) || string.IsNullOrEmpty(normalizedSet))
                return normalizedSet;
            var prefix = normalizedFolder + "/";
            if (normalizedSet.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return normalizedSet.Substring(prefix.Length);
            return normalizedSet;
        }

        /// <summary>
        /// Keeps the first <paramref name="sampleLimit"/> matches as a sample, but keeps scanning past the
        /// sample until <paramref name="anchor"/> is seen, so the anchor membership check never depends on the cap.
        /// </summary>
        public static List<T> SampleMatchesWithAnchor<T>(IEnumerable<T> matches, int sampleLimit, T anchor, out bool anchorMatched)
            where T : class
        {
            var sample = new List<T>();
            anchorMatched = false;
            if (matches == null)
                return sample;
            var comparer = EqualityComparer<T>.Default;
            foreach (var item in matches)
            {
                if (sample.Count < sampleLimit)
                    sample.Add(item);
                if (anchor != null && !anchorMatched && comparer.Equals(item, anchor))
                    anchorMatched = true;
                if (sample.Count >= sampleLimit && (anchor == null || anchorMatched))
                    break;
            }
            return sample;
        }

        private static bool MatchesIdToken(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return false;
            return IdPropertyTokens.Contains(value.Trim());
        }
    }
}
