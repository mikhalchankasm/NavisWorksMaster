using System;
using System.Collections.Generic;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public static class ClashTestTransferSnapshotConstants
    {
        public const string Schema = "navishelper_clash_tests_v1";
        public const int Version = 1;
        public const int DefaultMaxExplicitItemsPerSide = 5000;
        public const int HardMaxExplicitItemsPerSide = 50000;
        public const int DefaultPreviewLimit = 200;
        public const int MaxPreviewLimit = 1000;
        public const int MaxNeedsRemapEntries = 200;
        public const string SideKindSelectionSets = "selection_sets";
        public const string SideKindExplicit = "explicit";
        public const string SideKindEmpty = "empty";
    }

    public sealed class ClashTestTransferSideSnapshot
    {
        public string Kind { get; set; } = ClashTestTransferSnapshotConstants.SideKindEmpty;
        public bool SelfIntersect { get; set; }
        public int PrimitiveTypes { get; set; }
        public List<string> SelectionSetPaths { get; set; } = new List<string>();
        public List<TransferModelItemRef> ExplicitItems { get; set; } = new List<TransferModelItemRef>();
        public bool ExplicitItemsTruncated { get; set; }
    }

    public sealed class ClashTestTransferSnapshotItem
    {
        public string Name { get; set; }
        public string TestType { get; set; }
        public string CustomTestName { get; set; }
        public double ToleranceMm { get; set; }
        public bool MergeComposites { get; set; }
        public int Priority { get; set; }
        public string DefaultAssignee { get; set; }
        public List<string> EnabledIgnoreRuleNames { get; set; } = new List<string>();
        public ClashTestTransferSideSnapshot SideA { get; set; } = new ClashTestTransferSideSnapshot();
        public ClashTestTransferSideSnapshot SideB { get; set; } = new ClashTestTransferSideSnapshot();
        public List<SavedViewpointTransferComment> Comments { get; set; } = new List<SavedViewpointTransferComment>();
    }

    public sealed class ClashTestTransferSnapshotPackage
    {
        public string Schema { get; set; } = ClashTestTransferSnapshotConstants.Schema;
        public int Version { get; set; } = ClashTestTransferSnapshotConstants.Version;
        public DateTime CreatedAtUtc { get; set; }
        public string SourceDocument { get; set; }
        public string SourceUnits { get; set; }
        public int TestCount { get; set; }
        public List<string> ReferencedSetPaths { get; set; } = new List<string>();
        public SelectionSetTransferPackage ReferencedSetsPackage { get; set; }
        public List<ClashTestTransferSnapshotItem> Tests { get; set; } = new List<ClashTestTransferSnapshotItem>();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class ClashTestsSnapshotExportRequest
    {
        public List<string> TestNames { get; set; } = new List<string>();
        public string NamePrefix { get; set; }
        public bool? IncludeComments { get; set; }
        public int? MaxExplicitItemsPerSide { get; set; }
    }

    public sealed class ClashTestsSnapshotExportResponse
    {
        public bool Truncated { get; set; }
        public string SourceDocument { get; set; }
        public int TestCount { get; set; }
        public int ReferencedSetCount { get; set; }
        public List<string> ReferencedSetPaths { get; set; } = new List<string>();
        public ClashTestTransferSnapshotPackage Package { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class ClashTestsSnapshotImportRequest
    {
        public bool RootsOnly { get; set; }
        public ClashTestTransferSnapshotPackage Package { get; set; }
        public string TargetSetFolderPath { get; set; }
        public List<string> PlannedAvailableSetPaths { get; set; } = new List<string>();
        public Dictionary<string, string> RemappedSetPaths { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string ConflictPolicy { get; set; }
        public bool? IncludeComments { get; set; }
        public bool? Apply { get; set; }
        public int? PreviewLimit { get; set; }
    }

    public sealed class ClashTestTransferItemOutcome
    {
        public string Name { get; set; }
        public string TargetName { get; set; }
        public string Action { get; set; }
        public string TestType { get; set; }
        public double ToleranceMm { get; set; }
        public string SideAKind { get; set; }
        public string SideBKind { get; set; }
        public int MissingSetCount { get; set; }
        public int NeedsRemapCount { get; set; }
        public int IgnoreRulesAppliedCount { get; set; }
        public string Warning { get; set; }
    }

    public sealed class ClashTestsSnapshotImportResponse
    {
        public bool Apply { get; set; }
        public bool Applied { get; set; }
        public bool? Changed { get; set; }
        public string TargetDocument { get; set; }
        public string ConflictPolicy { get; set; }
        public int PlannedTestCount { get; set; }
        public int CreatedTestCount { get; set; }
        public int OverwrittenTestCount { get; set; }
        public int SkippedTestCount { get; set; }
        public int FailedTestCount { get; set; }
        public int CommentsAppliedCount { get; set; }
        public List<string> MissingSetPaths { get; set; } = new List<string>();
        public TransferItemMatchStats ItemMatchStats { get; set; } = new TransferItemMatchStats();
        public int TotalNeedsRemapCount { get; set; }
        public bool NeedsRemapTruncated { get; set; }
        public List<TransferItemRemapWarning> NeedsRemap { get; set; } = new List<TransferItemRemapWarning>();
        public bool PreviewTruncated { get; set; }
        public List<ClashTestTransferItemOutcome> Preview { get; set; } = new List<ClashTestTransferItemOutcome>();
        public List<string> Warnings { get; set; } = new List<string>();
        public string Message { get; set; }
    }

    public sealed class TransferClashTestsResponse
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
        public string ConflictPolicy { get; set; }
        public bool AutoTransferReferencedSets { get; set; }
        public int ExportedTestCount { get; set; }
        public int ReferencedSetCount { get; set; }
        public TransferSelectionSetsResponse ReferencedSetsTransfer { get; set; }
        public int CreatedTestCount { get; set; }
        public int OverwrittenTestCount { get; set; }
        public int SkippedTestCount { get; set; }
        public int FailedTestCount { get; set; }
        public int CommentsAppliedCount { get; set; }
        public List<string> MissingSetPaths { get; set; } = new List<string>();
        public TransferItemMatchStats ItemMatchStats { get; set; } = new TransferItemMatchStats();
        public int TotalNeedsRemapCount { get; set; }
        public bool NeedsRemapTruncated { get; set; }
        public List<TransferItemRemapWarning> NeedsRemap { get; set; } = new List<TransferItemRemapWarning>();
        public bool PreviewTruncated { get; set; }
        public List<ClashTestTransferItemOutcome> Preview { get; set; } = new List<ClashTestTransferItemOutcome>();
        public List<string> Warnings { get; set; } = new List<string>();
        public string Message { get; set; }
    }

    public sealed class TransferProjectDataResponse
    {
        public string Mode { get; set; }
        public bool Apply { get; set; }
        public bool Applied { get; set; }
        public bool? Changed { get; set; }
        public bool Partial { get; set; }
        public string StopReason { get; set; }
        public string SourceInstanceId { get; set; }
        public string SourceFilePath { get; set; }
        public string TargetInstanceId { get; set; }
        public List<string> ExecutedOrder { get; set; } = new List<string>();
        public TransferSelectionSetsResponse SelectionSets { get; set; }
        public TransferClashTestsResponse ClashTests { get; set; }
        public TransferSavedViewpointsResponse Viewpoints { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
        public string Message { get; set; }
    }

    public static class ClashTestTransferSnapshotHelper
    {
        public static string ValidatePackage(ClashTestTransferSnapshotPackage package)
        {
            if (package == null)
                return "Clash test transfer package is required.";
            if (!string.Equals(package.Schema, ClashTestTransferSnapshotConstants.Schema, StringComparison.Ordinal))
                return "Unsupported clash test transfer schema '" + (package.Schema ?? string.Empty) + "'. Expected '" + ClashTestTransferSnapshotConstants.Schema + "'.";
            if (package.Version != ClashTestTransferSnapshotConstants.Version)
                return "Unsupported clash test transfer version " + package.Version + ". Expected " + ClashTestTransferSnapshotConstants.Version + ".";
            if (package.Tests == null)
                return "Clash test transfer package tests collection is missing.";
            for (var i = 0; i < package.Tests.Count; i++)
            {
                var test = package.Tests[i];
                if (test == null) continue;
                var sideAError = ValidateSideKind(test.SideA, test.Name, "sideA");
                if (sideAError != null) return sideAError;
                var sideBError = ValidateSideKind(test.SideB, test.Name, "sideB");
                if (sideBError != null) return sideBError;
            }
            if (package.ReferencedSetsPackage != null)
            {
                var setsError = SelectionSetTransferHelper.ValidatePackage(package.ReferencedSetsPackage);
                if (!string.IsNullOrEmpty(setsError))
                    return "Embedded referencedSetsPackage is invalid: " + setsError;
            }
            return null;
        }

        private static string ValidateSideKind(ClashTestTransferSideSnapshot side, string testName, string sideField)
        {
            if (side == null || string.IsNullOrWhiteSpace(side.Kind))
                return null;
            var kind = side.Kind.Trim();
            if (string.Equals(kind, ClashTestTransferSnapshotConstants.SideKindEmpty, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(kind, ClashTestTransferSnapshotConstants.SideKindSelectionSets, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(kind, ClashTestTransferSnapshotConstants.SideKindExplicit, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            return "Clash test '" + (testName ?? string.Empty) + "' has unsupported " + sideField + ".kind '" + kind + "'. Expected 'selection_sets', 'explicit', or 'empty'.";
        }

        public static List<string> CollectReferencedSetPaths(IEnumerable<ClashTestTransferSnapshotItem> tests)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (tests == null)
                return result;

            foreach (var test in tests)
            {
                if (test == null) continue;
                AddSideSetPaths(test.SideA, seen, result);
                AddSideSetPaths(test.SideB, seen, result);
            }
            return result;
        }

        public static List<string> ResolveProjectDataOrder(IEnumerable<string> include)
        {
            var requested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = include == null ? new List<string>() : include.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            if (list.Count == 0)
            {
                return new List<string> { "selection_sets", "clash_tests", "viewpoints" };
            }

            foreach (var raw in list)
            {
                var norm = raw.Trim().ToLowerInvariant();
                if (norm == "sets" || norm == "selection_sets" || norm == "search_sets")
                    requested.Add("selection_sets");
                else if (norm == "clash" || norm == "clash_tests" || norm == "clashes")
                    requested.Add("clash_tests");
                else if (norm == "viewpoints" || norm == "saved_viewpoints")
                    requested.Add("viewpoints");
                else
                    return null;
            }

            // Always execute in strict dependency order: sets -> clash_tests -> viewpoints.
            var ordered = new List<string>(3);
            if (requested.Contains("selection_sets")) ordered.Add("selection_sets");
            if (requested.Contains("clash_tests")) ordered.Add("clash_tests");
            if (requested.Contains("viewpoints")) ordered.Add("viewpoints");
            return ordered;
        }

        public static string ResolveDuplicateTestName(string baseName, ICollection<string> existingNames)
        {
            var clean = string.IsNullOrWhiteSpace(baseName) ? "Transferred Clash Test" : baseName.Trim();
            if (existingNames == null || !existingNames.Contains(clean))
                return clean;
            for (var n = 2; n < 10000; n++)
            {
                var candidate = clean + " (" + n + ")";
                if (!existingNames.Contains(candidate))
                    return candidate;
            }
            return clean + " (" + Guid.NewGuid().ToString("N").Substring(0, 6) + ")";
        }

        private static void AddSideSetPaths(ClashTestTransferSideSnapshot side, HashSet<string> seen, List<string> result)
        {
            if (side == null || side.SelectionSetPaths == null)
                return;
            foreach (var raw in side.SelectionSetPaths)
            {
                var norm = SavedViewpointTransferHelper.NormalizeRelativePath(raw);
                if (!string.IsNullOrEmpty(norm) && seen.Add(norm))
                    result.Add(norm);
            }
        }
    }
}
