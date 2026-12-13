using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public sealed class DuplicateGeometryCandidate
    {
        public int Index { get; set; }
        public string RootKey { get; set; }
        public string ParentKey { get; set; }
        public string DisplayName { get; set; }
        public double MinX { get; set; }
        public double MinY { get; set; }
        public double MinZ { get; set; }
        public double MaxX { get; set; }
        public double MaxY { get; set; }
        public double MaxZ { get; set; }
        public int PrimitiveCount { get; set; }
    }

    public sealed class DuplicateGeometryGroup
    {
        public string Key { get; set; }
        public List<int> ItemIndexes { get; set; } = new List<int>();
        public int RootCount { get; set; }
        public bool SameParentAndName { get; set; }
    }

    public static class DuplicateGeometryModes
    {
        public const string All = "all";
        public const string WithinRoot = "within_root";
        public const string AcrossRoots = "across_roots";

        public static bool TryNormalize(string value, out string mode)
        {
            mode = string.IsNullOrWhiteSpace(value) ? All : value.Trim().ToLowerInvariant();
            return mode == All || mode == WithinRoot || mode == AcrossRoots;
        }
    }

    public static class DuplicateGeometryRules
    {
        public static double ClampGrid(double? value)
        {
            var grid = value ?? 0.01;
            return double.IsNaN(grid) ? 0.01 : Math.Max(0.0001, Math.Min(1.0, grid));
        }

        public static string Key(DuplicateGeometryCandidate c, double grid)
        {
            var coordinates = new[] { c.MinX, c.MinY, c.MinZ, c.MaxX, c.MaxY, c.MaxZ };
            return string.Join(":", coordinates.Select(value =>
                ((long)Math.Round(value / grid, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture)))
                + ":" + c.PrimitiveCount.ToString(CultureInfo.InvariantCulture);
        }

        public static List<DuplicateGeometryGroup> Group(IEnumerable<DuplicateGeometryCandidate> items,
            double grid, string mode, int maxGroups)
        {
            int excludedGroupCount;
            return Group(items, grid, mode, maxGroups, false, out excludedGroupCount);
        }

        public static List<DuplicateGeometryGroup> Group(IEnumerable<DuplicateGeometryCandidate> items,
            double grid, string mode, int maxGroups, bool excludeSameParentAndName, out int excludedGroupCount)
        {
            int total;
            return Group(items, grid, mode, maxGroups, excludeSameParentAndName, out excludedGroupCount, 0, out total);
        }

        public static int PageSize(int? requested, int previewPerGroup)
        {
            // Keep the previous worst-case budget of 100 groups with 20 paths each.
            return Math.Min(2000 / Math.Max(1, Math.Min(20, previewPerGroup)), Math.Max(1, Math.Min(1000, requested ?? 50)));
        }

        public static string ValidateOptions(double? toleranceMm, List<string> patterns)
        {
            if (toleranceMm.HasValue && (!(toleranceMm > 0) || double.IsInfinity(toleranceMm.Value)))
                return "toleranceMm must be finite and positive.";
            if (patterns != null && (patterns.Count > 32 || patterns.Any(p => string.IsNullOrWhiteSpace(p) || p.Length > 128)))
                return "excludeNamePatterns accepts up to 32 non-blank substrings of at most 128 characters.";
            return null;
        }

        public static List<string> NormalizePatterns(List<string> patterns)
        {
            return patterns == null || patterns.Count == 0
                ? null : patterns.Select(p => p.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static bool Excluded(string displayName, List<string> normalizedPatterns)
        {
            if (normalizedPatterns == null || displayName == null) return false;
            foreach (var pattern in normalizedPatterns)
                if (displayName.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        public static List<DuplicateGeometryGroup> Group(IEnumerable<DuplicateGeometryCandidate> items,
            double grid, string mode, int maxGroups, bool excludeSameParentAndName, out int excludedGroupCount, int offset, out int total,
            double? tolerance = null)
        {
            string normalizedMode;
            if (!DuplicateGeometryModes.TryNormalize(mode, out normalizedMode))
                throw new ArgumentException("Mode must be all, within_root or across_roots.", nameof(mode));

            var result = new List<DuplicateGeometryGroup>();
            var index = tolerance.HasValue ? new ToleranceIndex(tolerance.Value, normalizedMode == DuplicateGeometryModes.WithinRoot) : null;
            foreach (var geometryGroup in items.GroupBy(item => index == null ? Key(item, grid) : index.Assign(item), StringComparer.Ordinal))
            {
                if (normalizedMode == DuplicateGeometryModes.WithinRoot)
                {
                    foreach (var rootGroup in geometryGroup.GroupBy(item => item.RootKey, StringComparer.Ordinal))
                        AddGroup(result, geometryGroup.Key, rootGroup.ToList(), false);
                }
                else
                    AddGroup(result, geometryGroup.Key, geometryGroup.ToList(),
                        normalizedMode == DuplicateGeometryModes.AcrossRoots);
            }
            excludedGroupCount = excludeSameParentAndName
                ? result.RemoveAll(group => group.SameParentAndName) : 0;
            total = result.Count;
            if (offset >= total)
                return new List<DuplicateGeometryGroup>();
            return result.OrderByDescending(group => group.ItemIndexes.Count)
                .ThenBy(group => group.Key, StringComparer.Ordinal)
                .ThenBy(group => group.ItemIndexes[0])
                .Skip(Math.Max(0, offset)).Take(maxGroups).ToList();
        }

        // Representatives stay fixed. A chain of nearby boxes must not bridge a gap larger than the tolerance.
        private sealed class ToleranceIndex
        {
            private readonly Dictionary<(string, int, long, long, long), List<int>> _cells =
                new Dictionary<(string, int, long, long, long), List<int>>();
            private readonly List<DuplicateGeometryCandidate> _representatives = new List<DuplicateGeometryCandidate>();
            private readonly double _distance;
            private readonly bool _withinRoot;
            private int _comparisonsLeft = 8000000;

            public ToleranceIndex(double distance, bool withinRoot)
            {
                if (!(distance > 0) || double.IsInfinity(distance))
                    throw new ArgumentException("toleranceMm is outside the range for these document units.");
                _distance = distance;
                _withinRoot = withinRoot;
            }

            private long Cell(double value)
            {
                // Wider bins leave room for rounding at exact tolerance boundaries.
                var cell = Math.Floor(value / _distance * 0.5);
                if (!(Math.Abs(cell) < 1e15))
                    throw new ArgumentException("Invalid bounds or toleranceMm too small for these coordinates.");
                return (long)cell;
            }

            private bool Near(double a, double b)
            {
                // Budget one binary64 rounding step at the scale of the endpoints, including
                // survey coordinates where the subtraction can swamp a very small distance.
                var scale = Math.Max(_distance, Math.Max(Math.Abs(a), Math.Abs(b)));
                return Math.Abs(a - b) - _distance <= scale * 2.220446049250313e-16;
            }

            public string Assign(DuplicateGeometryCandidate item)
            {
                if (double.IsNaN(item.MaxX) || double.IsInfinity(item.MaxX) ||
                    double.IsNaN(item.MaxY) || double.IsInfinity(item.MaxY) ||
                    double.IsNaN(item.MaxZ) || double.IsInfinity(item.MaxZ))
                    throw new ArgumentException("Bounding box coordinates must be finite.");
                var root = _withinRoot ? item.RootKey : null;
                var x = Cell(item.MinX);
                var y = Cell(item.MinY);
                var z = Cell(item.MinZ);
                int first = _representatives.Count;
                List<int> bucket;
                for (var i = x - 1; i <= x + 1; i++)
                for (var j = y - 1; j <= y + 1; j++)
                for (var k = z - 1; k <= z + 1; k++)
                {
                    if (!_cells.TryGetValue((root, item.PrimitiveCount, i, j, k), out bucket)) continue;
                    foreach (var id in bucket)
                    {
                        // IDs increase in scan order, independently of the caller's item indexes.
                        if (id >= first) break;
                        if (--_comparisonsLeft < 0)
                            throw new InvalidOperationException("Duplicate comparison limit reached. Narrow the scope or reduce toleranceMm.");
                        var other = _representatives[id];
                        if (Near(item.MinX, other.MinX) && Near(item.MinY, other.MinY) && Near(item.MinZ, other.MinZ)
                            && Near(item.MaxX, other.MaxX) && Near(item.MaxY, other.MaxY) && Near(item.MaxZ, other.MaxZ))
                        {
                            first = id;
                            break;
                        }
                    }
                }
                if (first == _representatives.Count)
                {
                    var key = (root, item.PrimitiveCount, x, y, z);
                    if (!_cells.TryGetValue(key, out bucket)) _cells[key] = bucket = new List<int>();
                    bucket.Add(first);
                    _representatives.Add(item);
                }
                return first.ToString("D6", CultureInfo.InvariantCulture);
            }
        }

        private static void AddGroup(List<DuplicateGeometryGroup> result, string key,
            List<DuplicateGeometryCandidate> items, bool requireMultipleRoots)
        {
            if (items.Count < 2)
                return;
            var rootCount = items.Select(item => item.RootKey).Distinct(StringComparer.Ordinal).Count();
            if (requireMultipleRoots && rootCount < 2)
                return;
            var first = items[0];
            result.Add(new DuplicateGeometryGroup
            {
                Key = key,
                ItemIndexes = items.Select(item => item.Index).OrderBy(index => index).ToList(),
                RootCount = rootCount,
                SameParentAndName = items.All(item =>
                    string.Equals(item.ParentKey, first.ParentKey, StringComparison.Ordinal) &&
                    string.Equals(item.DisplayName, first.DisplayName, StringComparison.OrdinalIgnoreCase)),
            });
        }
    }

    public sealed class FindDuplicateGeometryRequest
    {
        public List<string> MatchHandles { get; set; } = new List<string>();
        public bool? UseSelection { get; set; }
        public double? GridSize { get; set; }
        public double? ToleranceMm { get; set; }
        public List<string> ExcludeNamePatterns { get; set; }
        public string Mode { get; set; }
        public int? MaxGroups { get; set; }
        public int? Offset { get; set; }
        public int? PreviewPerGroup { get; set; }
        public bool? ExcludeSameParentAndName { get; set; }
    }

    public sealed class DuplicateGeometryGroupInfo
    {
        public int ItemCount { get; set; }
        public int RootCount { get; set; }
        public bool SameParentAndName { get; set; }
        public string MatchHandle { get; set; }
        public List<string> PreviewPaths { get; set; } = new List<string>();
    }

    public sealed class FindDuplicateGeometryResponse
    {
        public double GridSize { get; set; }
        public double? ToleranceMm { get; set; }
        public int ExcludedItemCount { get; set; }
        public string Mode { get; set; }
        public int ScannedItemCount { get; set; }
        public bool ScanTruncated { get; set; }
        public int GroupCount { get; set; }
        public int Offset { get; set; }
        public int NextOffset { get; set; }
        public int TotalGroupCount { get; set; }
        public int ExcludedGroupCount { get; set; }
        public bool GroupsTruncated { get; set; }
        public int DuplicateItemCount { get; set; }
        public List<DuplicateGeometryGroupInfo> Groups { get; set; } = new List<DuplicateGeometryGroupInfo>();
        public List<string> Warnings { get; set; } = new List<string>();
    }
}
