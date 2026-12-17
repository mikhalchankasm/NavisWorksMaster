using System;
using System.Collections.Generic;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public static class SavedViewpointTransferConstants
    {
        public const string Schema = "navishelper_viewpoints_v1";
        public const int Version = 1;
        public const int DefaultMaxOverrideItemsPerViewpoint = 2000;
        public const int HardMaxOverrideItemsPerViewpoint = 20000;
        public const int DefaultPreviewLimit = 200;
        public const int MaxPreviewLimit = 1000;
        public const int MaxNeedsRemapWarnings = 200;
        public const string ConflictSkip = "skip";
        public const string ConflictOverwrite = "overwrite";
        public const string ConflictDuplicate = "duplicate";
    }

    public static class TransferItemMatchKinds
    {
        public const string Guid = "guid";
        public const string ElementId = "element_id";
        public const string Path = "path";
        public const string Name = "name";
        public const string NameAndClass = "name_and_class";
        public const string AmbiguousName = "ambiguous_name";
        public const string NotFound = "not_found";
        // The dry-run target index ran out of its budget, so the reference was never looked up (#656).
        public const string NotEvaluated = "not_evaluated";
    }

    public sealed class TransferModelItemRef
    {
        public string InstanceGuid { get; set; }
        public string ElementId { get; set; }
        public string Path { get; set; }
        public string Name { get; set; }
        public string ClassName { get; set; }
    }

    public sealed class TransferItemCandidate<T>
    {
        public string InstanceGuid { get; set; }
        public string ElementId { get; set; }
        public string Path { get; set; }
        public string Name { get; set; }
        public string ClassName { get; set; }
        public T Item { get; set; }
    }

    public sealed class TransferItemResolution<T>
    {
        public bool Matched { get; set; }
        public string MatchKind { get; set; }
        public T MatchedItem { get; set; }
        public string MatchedName { get; set; }
        public string MatchedPath { get; set; }
        public int CandidateCount { get; set; }
    }

    public sealed class TransferItemMatchStats
    {
        public int MatchedByGuid { get; set; }
        public int MatchedByElementId { get; set; }
        public int MatchedByPath { get; set; }
        public int MatchedByName { get; set; }
        public int AmbiguousCount { get; set; }
        public int NotFoundCount { get; set; }
        public int NotEvaluatedCount { get; set; }

        public void Record(string matchKind)
        {
            switch (matchKind)
            {
                case TransferItemMatchKinds.Guid: MatchedByGuid++; break;
                case TransferItemMatchKinds.ElementId: MatchedByElementId++; break;
                case TransferItemMatchKinds.Path: MatchedByPath++; break;
                case TransferItemMatchKinds.Name:
                case TransferItemMatchKinds.NameAndClass: MatchedByName++; break;
                case TransferItemMatchKinds.AmbiguousName: AmbiguousCount++; break;
                case TransferItemMatchKinds.NotEvaluated: NotEvaluatedCount++; break;
                default: NotFoundCount++; break;
            }
        }
    }

    public sealed class TransferItemRemapWarning
    {
        public string OwnerPath { get; set; }
        public string Context { get; set; }
        public string Reason { get; set; }
        public string SourceGuid { get; set; }
        public string SourceElementId { get; set; }
        public string SourcePath { get; set; }
        public string SourceName { get; set; }
        public int CandidateCount { get; set; }
    }

    /// <summary>
    /// Reusable cross-document ModelItem matcher: GUID -> ElementId -> Path -> unique Name (+ClassName).
    /// Ambiguous name matches are never guessed blindly; they return AmbiguousName so callers can warn.
    /// </summary>
    public sealed class TransferItemIndex<T>
    {
        private bool _rootsOnly;

        // Only callers enumerating document roots may create this strict path-only index.
        public static TransferItemIndex<T> CreateRootsOnly(IEnumerable<T> roots,
            Func<T, TransferItemCandidate<T>> describe, Action checkDeadline)
        {
            var index = new TransferItemIndex<T> { _rootsOnly = true };
            var steps = 0;
            checkDeadline();
            foreach (var root in roots)
            {
                if (++steps % TransferItemIndexBudget.DeadlineCheckInterval == 0) checkDeadline();
                var candidate = describe(root);
                if (candidate != null && IsRootPath(candidate.Path) &&
                    string.Equals(candidate.Path, candidate.Name, StringComparison.OrdinalIgnoreCase)) index.Add(candidate);
            }
            checkDeadline();
            return index;
        }

        private static bool IsRootPath(string path) =>
            !string.IsNullOrWhiteSpace(path) && path.IndexOfAny(new[] { '/', '\\' }) < 0;

        private readonly Dictionary<string, List<TransferItemCandidate<T>>> _byGuid = new Dictionary<string, List<TransferItemCandidate<T>>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<TransferItemCandidate<T>>> _byElementId = new Dictionary<string, List<TransferItemCandidate<T>>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<TransferItemCandidate<T>>> _byPath = new Dictionary<string, List<TransferItemCandidate<T>>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<TransferItemCandidate<T>>> _byName = new Dictionary<string, List<TransferItemCandidate<T>>>(StringComparer.OrdinalIgnoreCase);

        public int Count { get; private set; }

        /// <summary>False for an index that was never built: every lookup answers not_evaluated.</summary>
        public bool IsEvaluated { get; private set; } = true;

        public static TransferItemIndex<T> CreateNotEvaluated()
        {
            return new TransferItemIndex<T> { IsEvaluated = false };
        }

        public void Add(TransferItemCandidate<T> candidate)
        {
            if (candidate == null)
                return;
            Count++;
            AddKey(_byGuid, candidate.InstanceGuid, candidate);
            AddKey(_byElementId, candidate.ElementId, candidate);
            AddKey(_byPath, candidate.Path, candidate, _rootsOnly);
            AddKey(_byName, candidate.Name, candidate);
        }

        public TransferItemResolution<T> Resolve(TransferModelItemRef reference, bool includeElementId = true)
        {
            if (reference == null)
                return NotFound(0);
            if (!IsEvaluated)
                return new TransferItemResolution<T> { Matched = false, MatchKind = TransferItemMatchKinds.NotEvaluated };

            if (_rootsOnly)
            {
                if (!IsRootPath(reference.Path) || !_byPath.TryGetValue(reference.Path, out var roots)) return NotFound(0);
                return roots.Count == 1 ? Matched(roots[0], TransferItemMatchKinds.Path, 1)
                    : new TransferItemResolution<T> { MatchKind = TransferItemMatchKinds.AmbiguousName, CandidateCount = roots.Count };
            }

            if (TryResolveExact(_byGuid, reference.InstanceGuid, reference, TransferItemMatchKinds.Guid, out var byGuid))
                return byGuid;
            if (includeElementId && TryResolveExact(_byElementId, reference.ElementId, reference, TransferItemMatchKinds.ElementId, out var byId))
                return byId;
            if (TryResolveExact(_byPath, reference.Path, reference, TransferItemMatchKinds.Path, out var byPath))
                return byPath;

            if (!string.IsNullOrWhiteSpace(reference.Name) &&
                _byName.TryGetValue(reference.Name.Trim(), out var nameMatches) &&
                nameMatches.Count > 0)
            {
                if (nameMatches.Count == 1)
                    return Matched(nameMatches[0], TransferItemMatchKinds.Name, 1);

                if (!string.IsNullOrWhiteSpace(reference.ClassName))
                {
                    var classMatches = nameMatches
                        .Where(c => string.Equals(c.ClassName, reference.ClassName.Trim(), StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (classMatches.Count == 1)
                        return Matched(classMatches[0], TransferItemMatchKinds.NameAndClass, 1);
                }

                return new TransferItemResolution<T>
                {
                    Matched = false,
                    MatchKind = TransferItemMatchKinds.AmbiguousName,
                    CandidateCount = nameMatches.Count,
                };
            }

            return NotFound(0);
        }

        private static bool TryResolveExact(
            Dictionary<string, List<TransferItemCandidate<T>>> map,
            string rawKey,
            TransferModelItemRef reference,
            string matchKind,
            out TransferItemResolution<T> resolution)
        {
            resolution = null;
            if (string.IsNullOrWhiteSpace(rawKey))
                return false;
            if (!map.TryGetValue(rawKey.Trim(), out var matches) || matches.Count == 0)
                return false;
            if (matches.Count == 1)
            {
                resolution = Matched(matches[0], matchKind, 1);
                return true;
            }

            // Narrow collisions by path, then name, then className before falling through.
            if (!string.IsNullOrWhiteSpace(reference.Path))
            {
                var pathMatches = matches.Where(c => string.Equals(c.Path, reference.Path.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                if (pathMatches.Count == 1)
                {
                    resolution = Matched(pathMatches[0], matchKind, 1);
                    return true;
                }
            }
            if (!string.IsNullOrWhiteSpace(reference.Name))
            {
                var nameMatches = matches.Where(c => string.Equals(c.Name, reference.Name.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                if (nameMatches.Count == 1)
                {
                    resolution = Matched(nameMatches[0], matchKind, 1);
                    return true;
                }
            }
            if (!string.IsNullOrWhiteSpace(reference.ClassName))
            {
                var classMatches = matches.Where(c => string.Equals(c.ClassName, reference.ClassName.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                if (classMatches.Count == 1)
                {
                    resolution = Matched(classMatches[0], matchKind, 1);
                    return true;
                }
            }

            return false;
        }

        private static TransferItemResolution<T> Matched(TransferItemCandidate<T> c, string kind, int count)
        {
            return new TransferItemResolution<T>
            {
                Matched = true,
                MatchKind = kind,
                MatchedItem = c.Item,
                MatchedName = c.Name,
                MatchedPath = c.Path,
                CandidateCount = count,
            };
        }

        private static TransferItemResolution<T> NotFound(int count)
        {
            return new TransferItemResolution<T>
            {
                Matched = false,
                MatchKind = TransferItemMatchKinds.NotFound,
                CandidateCount = count,
            };
        }

        private static void AddKey(Dictionary<string, List<TransferItemCandidate<T>>> map, string rawKey, TransferItemCandidate<T> candidate, bool exact = false)
        {
            if (string.IsNullOrWhiteSpace(rawKey))
                return;
            var key = exact ? rawKey : rawKey.Trim();
            if (!map.TryGetValue(key, out var list))
            {
                list = new List<TransferItemCandidate<T>>(1);
                map[key] = list;
            }
            list.Add(candidate);
        }
    }

    public sealed class SavedViewpointTransferCamera
    {
        public double PositionX { get; set; }
        public double PositionY { get; set; }
        public double PositionZ { get; set; }
        public double RotationA { get; set; }
        public double RotationB { get; set; }
        public double RotationC { get; set; }
        public double RotationD { get; set; }
        public string Projection { get; set; }
        public double? NearPlaneDistance { get; set; }
        public double? FarPlaneDistance { get; set; }
        public double? AspectRatio { get; set; }
        public double? HeightField { get; set; }
        public double? FocalDistance { get; set; }
        public double? LinearSpeed { get; set; }
        public double? AngularSpeed { get; set; }
        public bool HasWorldUpVector { get; set; }
        public double WorldUpX { get; set; }
        public double WorldUpY { get; set; }
        public double WorldUpZ { get; set; }
        public string RenderStyle { get; set; }
        public string Lighting { get; set; }
        public string ViewerCameraMode { get; set; }
        public string ViewerAvatar { get; set; }
    }

    public sealed class SavedViewpointTransferComment
    {
        public string Body { get; set; }
        public string Status { get; set; }
        public string Author { get; set; }
        public DateTime? CreationDateUtc { get; set; }
    }

    public sealed class SavedViewpointTransferMaterialOverride
    {
        public TransferModelItemRef Item { get; set; }
        public bool HasColor { get; set; }
        public double ColorR { get; set; }
        public double ColorG { get; set; }
        public double ColorB { get; set; }
        public double? Transparency { get; set; }
    }

    public sealed class SavedViewpointTransferNode
    {
        public string Type { get; set; }
        public string Name { get; set; }
        public string RelativeFolderPath { get; set; }
        public string RelativePath { get; set; }
        public SavedViewpointTransferCamera Camera { get; set; }
        public string ClipPlanesJson { get; set; }
        public string RedlinesJson { get; set; }
        public List<SavedViewpointTransferComment> Comments { get; set; } = new List<SavedViewpointTransferComment>();
        public bool ContainsVisibilityOverrides { get; set; }
        public bool ContainsAppearanceOverrides { get; set; }
        public List<TransferModelItemRef> HiddenItems { get; set; } = new List<TransferModelItemRef>();
        public List<SavedViewpointTransferMaterialOverride> MaterialOverrides { get; set; } = new List<SavedViewpointTransferMaterialOverride>();
        public bool OverridesTruncated { get; set; }
    }

    public sealed class SavedViewpointTransferPackage
    {
        public string Schema { get; set; } = SavedViewpointTransferConstants.Schema;
        public int Version { get; set; } = SavedViewpointTransferConstants.Version;
        public DateTime CreatedAtUtc { get; set; }
        public string SourceDocument { get; set; }
        public string SourceUnits { get; set; }
        public int FolderCount { get; set; }
        public int ViewpointCount { get; set; }
        public List<SavedViewpointTransferNode> Nodes { get; set; } = new List<SavedViewpointTransferNode>();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class SavedViewpointsSnapshotExportRequest
    {
        public string FolderPath { get; set; }
        public List<string> ViewpointNames { get; set; } = new List<string>();
        public string NamePrefix { get; set; }
        public bool? IncludeSectioning { get; set; }
        public bool? IncludeRedlines { get; set; }
        public bool? IncludeComments { get; set; }
        public bool? IncludeOverrides { get; set; }
        public int? MaxOverrideItemsPerViewpoint { get; set; }
    }

    public sealed class SavedViewpointsSnapshotExportResponse
    {
        public bool Truncated { get; set; }
        public string SourceDocument { get; set; }
        public int FolderCount { get; set; }
        public int ViewpointCount { get; set; }
        public int ViewpointsWithSectioning { get; set; }
        public int ViewpointsWithRedlines { get; set; }
        public int ViewpointsWithComments { get; set; }
        public int ViewpointsWithOverrides { get; set; }
        public SavedViewpointTransferPackage Package { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public sealed class SavedViewpointsSnapshotImportRequest
    {
        public SavedViewpointTransferPackage Package { get; set; }
        public string TargetFolderPath { get; set; }
        public string ConflictPolicy { get; set; }
        public bool? IncludeSectioning { get; set; }
        public bool? IncludeRedlines { get; set; }
        public bool? IncludeComments { get; set; }
        public bool? IncludeOverrides { get; set; }
        public bool? Apply { get; set; }
        public int? PreviewLimit { get; set; }
    }

    public sealed class SavedViewpointTransferItemOutcome
    {
        public string Type { get; set; }
        public string Name { get; set; }
        public string SourcePath { get; set; }
        public string TargetPath { get; set; }
        public string Action { get; set; }
        public bool HasSectioning { get; set; }
        public bool HasRedlines { get; set; }
        public int CommentCount { get; set; }
        public bool HasOverrides { get; set; }
        public string Warning { get; set; }
    }

    public sealed class SavedViewpointsSnapshotImportResponse
    {
        public bool Apply { get; set; }
        public bool Applied { get; set; }
        public bool? Changed { get; set; }
        public bool Partial { get; set; }
        public string StopReason { get; set; }
        public string TargetDocument { get; set; }
        public string TargetFolderPath { get; set; }
        public string ConflictPolicy { get; set; }
        public int PlannedFolderCount { get; set; }
        public int PlannedViewpointCount { get; set; }
        public int CreatedFolderCount { get; set; }
        public int CreatedViewpointCount { get; set; }
        public int OverwrittenViewpointCount { get; set; }
        public int SkippedViewpointCount { get; set; }
        public int FailedViewpointCount { get; set; }
        public int SectioningAppliedCount { get; set; }
        public int RedlinesAppliedCount { get; set; }
        public int CommentsAppliedCount { get; set; }
        public int OverridesAppliedViewpointCount { get; set; }
        public TransferItemMatchStats OverrideMatchStats { get; set; } = new TransferItemMatchStats();
        public int TotalNeedsRemapCount { get; set; }
        public bool NeedsRemapTruncated { get; set; }
        public List<TransferItemRemapWarning> NeedsRemap { get; set; } = new List<TransferItemRemapWarning>();
        public bool PreviewTruncated { get; set; }
        public List<SavedViewpointTransferItemOutcome> Preview { get; set; } = new List<SavedViewpointTransferItemOutcome>();
        public List<string> Warnings { get; set; } = new List<string>();
        public string Message { get; set; }
    }

    public sealed class TransferSavedViewpointsResponse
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
        public int ExportedFolderCount { get; set; }
        public int ExportedViewpointCount { get; set; }
        public int ViewpointsWithSectioning { get; set; }
        public int ViewpointsWithRedlines { get; set; }
        public int ViewpointsWithComments { get; set; }
        public int ViewpointsWithOverrides { get; set; }
        public int CreatedFolderCount { get; set; }
        public int CreatedViewpointCount { get; set; }
        public int OverwrittenViewpointCount { get; set; }
        public int SkippedViewpointCount { get; set; }
        public int FailedViewpointCount { get; set; }
        public int SectioningAppliedCount { get; set; }
        public int RedlinesAppliedCount { get; set; }
        public int CommentsAppliedCount { get; set; }
        public int OverridesAppliedViewpointCount { get; set; }
        public TransferItemMatchStats OverrideMatchStats { get; set; } = new TransferItemMatchStats();
        public int TotalNeedsRemapCount { get; set; }
        public bool NeedsRemapTruncated { get; set; }
        public List<TransferItemRemapWarning> NeedsRemap { get; set; } = new List<TransferItemRemapWarning>();
        public bool PreviewTruncated { get; set; }
        public List<SavedViewpointTransferItemOutcome> Preview { get; set; } = new List<SavedViewpointTransferItemOutcome>();
        public List<string> Warnings { get; set; } = new List<string>();
        public string Message { get; set; }
    }

    public static class SavedViewpointTransferHelper
    {
        public static string NormalizeConflictPolicy(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return SavedViewpointTransferConstants.ConflictSkip;
            var normalized = value.Trim().ToLowerInvariant();
            if (normalized == SavedViewpointTransferConstants.ConflictSkip ||
                normalized == SavedViewpointTransferConstants.ConflictOverwrite ||
                normalized == SavedViewpointTransferConstants.ConflictDuplicate)
            {
                return normalized;
            }
            return null;
        }

        public static string NormalizeRelativePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return string.Empty;
            var segments = path
                .Replace('\\', '/')
                .Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => !string.IsNullOrEmpty(s));
            return string.Join("/", segments);
        }

        public static string CombinePath(string left, string right)
        {
            var a = NormalizeRelativePath(left);
            var b = NormalizeRelativePath(right);
            if (string.IsNullOrEmpty(a)) return b;
            if (string.IsNullOrEmpty(b)) return a;
            return a + "/" + b;
        }

        public static bool MatchesViewpointFilter(string name, string relativePath, ICollection<string> viewpointNames, string namePrefix)
        {
            var hasNames = viewpointNames != null && viewpointNames.Count > 0;
            var hasPrefix = !string.IsNullOrWhiteSpace(namePrefix);
            if (!hasNames && !hasPrefix)
                return true;

            if (hasNames)
            {
                foreach (var candidate in viewpointNames)
                {
                    if (string.IsNullOrWhiteSpace(candidate))
                        continue;
                    var trimmed = candidate.Trim();
                    if (string.Equals(name, trimmed, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(relativePath, NormalizeRelativePath(trimmed), StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            if (hasPrefix && !string.IsNullOrEmpty(name) &&
                name.StartsWith(namePrefix.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        public static string ValidatePackage(SavedViewpointTransferPackage package)
        {
            if (package == null)
                return "Transfer package is required.";
            if (!string.Equals(package.Schema, SavedViewpointTransferConstants.Schema, StringComparison.Ordinal))
                return "Unsupported viewpoint transfer package schema '" + (package.Schema ?? string.Empty) + "'. Expected '" + SavedViewpointTransferConstants.Schema + "'.";
            if (package.Version != SavedViewpointTransferConstants.Version)
                return "Unsupported viewpoint transfer package version " + package.Version + ". Expected " + SavedViewpointTransferConstants.Version + ".";
            if (package.Nodes == null)
                return "Transfer package nodes collection is missing.";
            return null;
        }
    }
}
