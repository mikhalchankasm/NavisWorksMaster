using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NavisHelper.Agent.Contracts
{
    /// <summary>
    /// Pure-C# rule-based clash grouping engine (#558):
    /// - Tier 1: clash points within alwaysMergeDistanceMm (default 300mm) merge unconditionally (3D spatial hash).
    /// - Tier 2: clash points within sharedElementMergeDistanceMm (default 400mm) merge if they share a canonical element.
    /// - Tier 3: same canonical element pair merges at any distance.
    /// - Tier 4: same canonical compact element (matching CompactElementPatterns and not ExcludeCompactElementPatterns) merges at any distance.
    /// - Canonical element names strip configured suffixes such as " ИЗОЛ".
    /// - Groups are sorted (default depth_desc), named with templates like "{index:0000}_{testName}",
    ///   and matched against ordered name-mask status/comment rules.
    /// </summary>
    public static class ClashRuleGroupingEngine
    {
        public const double DefaultAlwaysMergeDistanceMm = 300.0;
        public const double DefaultSharedElementMergeDistanceMm = 400.0;
        public const string DefaultGroupNameTemplate = "{index:0000}_{testName}";
        public const string DefaultSortBy = "depth_desc";
        public const int DefaultMaxResults = 20000;
        public const int MaxMaxResults = 100000;
        public const int DefaultPreviewLimit = 200;
        public const int MaxPreviewLimit = 2000;

        public static readonly string[] DefaultStripSuffixes = { " ИЗОЛ" };

        private static readonly TimeSpan PatternMatchTimeout = TimeSpan.FromMilliseconds(200);

        // One pass over the template, so text substituted for a token is never re-scanned for tokens.
        // A format may not contain braces, so "{total:{count}}" still expands the inner {count}
        // and unclosed "{a:" fragments are rejected at the next brace instead of scanning ahead.
        private static readonly Regex GroupNameTokenRegex = new Regex(
            @"\{([A-Za-z0-9]+)(?::([^{}]+))?\}",
            RegexOptions.CultureInvariant,
            PatternMatchTimeout);

        private static readonly HashSet<string> ValidSortModes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "depth_desc", "depth_asc", "count_desc", "z_desc", "z_asc", "name_asc",
        };

        private static readonly HashSet<string> ValidStatuses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "New", "Active", "Reviewed", "Approved", "Resolved",
        };

        private static readonly HashSet<string> ValidDuplicateActions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "none", "approve_duplicates", "skip_duplicates",
        };

        public static string ValidateRequest(ClashGroupByRulesRequest request)
        {
            if (request == null)
                return "Request is required.";

            var alwaysMm = request.AlwaysMergeDistanceMm.GetValueOrDefault(DefaultAlwaysMergeDistanceMm);
            var sharedMm = request.SharedElementMergeDistanceMm.GetValueOrDefault(DefaultSharedElementMergeDistanceMm);
            if (double.IsNaN(alwaysMm) || double.IsInfinity(alwaysMm) || alwaysMm < 0)
                return "alwaysMergeDistanceMm must be a non-negative finite number.";
            if (double.IsNaN(sharedMm) || double.IsInfinity(sharedMm) || sharedMm < 0)
                return "sharedElementMergeDistanceMm must be a non-negative finite number.";

            var sortBy = string.IsNullOrWhiteSpace(request.SortBy) ? DefaultSortBy : request.SortBy.Trim().ToLowerInvariant();
            if (!ValidSortModes.Contains(sortBy))
                return "sortBy must be depth_desc, depth_asc, count_desc, z_desc, z_asc, or name_asc.";

            var dupAction = string.IsNullOrWhiteSpace(request.InsulationDuplicateAction)
                ? "none"
                : request.InsulationDuplicateAction.Trim().ToLowerInvariant();
            if (!ValidDuplicateActions.Contains(dupAction))
                return "insulationDuplicateAction must be none, approve_duplicates, or skip_duplicates.";

            if (!string.IsNullOrWhiteSpace(request.DuplicateStatus) && !ValidStatuses.Contains(request.DuplicateStatus.Trim()))
                return "duplicateStatus must be New, Active, Reviewed, Approved, or Resolved.";

            var startIndex = request.StartIndex.GetValueOrDefault(1);
            if (startIndex < 0)
                return "startIndex must be non-negative.";

            var minGroupSize = request.MinGroupSize.GetValueOrDefault(1);
            if (minGroupSize < 1)
                return "minGroupSize must be at least 1.";

            if (request.StatusRules != null)
            {
                for (var i = 0; i < request.StatusRules.Count; i++)
                {
                    var rule = request.StatusRules[i];
                    if (rule == null || string.IsNullOrWhiteSpace(rule.NamePattern))
                        return "statusRules[" + i.ToString(CultureInfo.InvariantCulture) + "].namePattern is required.";
                    var regexErr = ValidateRegexPattern(rule.NamePattern, "statusRules[" + i.ToString(CultureInfo.InvariantCulture) + "].namePattern");
                    if (regexErr != null)
                        return regexErr;
                    if (!string.IsNullOrWhiteSpace(rule.Status) && !ValidStatuses.Contains(rule.Status.Trim()))
                        return "statusRules[" + i.ToString(CultureInfo.InvariantCulture) + "].status must be New, Active, Reviewed, Approved, or Resolved.";
                    var target = string.IsNullOrWhiteSpace(rule.MatchTarget) ? "any" : rule.MatchTarget.Trim().ToLowerInvariant();
                    if (target != "any" && target != "name" && target != "path" && target != "result_name")
                        return "statusRules[" + i.ToString(CultureInfo.InvariantCulture) + "].matchTarget must be any, name, path, or result_name.";
                }
            }

            var compactErr = ValidateRegexPatternList(request.CompactElementPatterns, "compactElementPatterns");
            if (compactErr != null)
                return compactErr;
            var excludeCompactErr = ValidateRegexPatternList(request.ExcludeCompactElementPatterns, "excludeCompactElementPatterns");
            if (excludeCompactErr != null)
                return excludeCompactErr;
            var excludeNameErr = ValidateRegexPatternList(request.ExcludeNameContains, "excludeNameContains");
            if (excludeNameErr != null)
                return excludeNameErr;

            return null;
        }

        private static string ValidateRegexPatternList(IList<string> patterns, string fieldName)
        {
            if (patterns == null)
                return null;
            for (var i = 0; i < patterns.Count; i++)
            {
                var err = ValidateRegexPattern(patterns[i], fieldName + "[" + i.ToString(CultureInfo.InvariantCulture) + "]");
                if (err != null)
                    return err;
            }
            return null;
        }

        private static string ValidateRegexPattern(string pattern, string fieldName)
        {
            if (string.IsNullOrWhiteSpace(pattern))
                return null;
            var trimmed = pattern.Trim();
            if (!trimmed.StartsWith("regex:", StringComparison.OrdinalIgnoreCase))
                return null;
            var expr = trimmed.Substring(6);
            if (expr.Length == 0)
                return null;
            try
            {
                var _ = new Regex(expr, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
                return null;
            }
            catch (ArgumentException ex)
            {
                return fieldName + " has an invalid regular expression: " + ex.Message;
            }
        }

        public static string NormalizeElementName(string rawName, IList<string> stripSuffixes)
        {
            var value = (rawName ?? string.Empty).Trim();
            if (value.Length == 0)
                return string.Empty;

            var suffixes = stripSuffixes == null ? DefaultStripSuffixes : (IEnumerable<string>)stripSuffixes;
            var suffixList = suffixes
                .Where(s => !string.IsNullOrEmpty(s))
                .ToList();

            var changed = true;
            while (changed && value.Length > 0)
            {
                changed = false;
                for (var i = 0; i < suffixList.Count; i++)
                {
                    var suffix = suffixList[i];
                    var trimmedSuffix = suffix.Trim();
                    if (trimmedSuffix.Length > 0 &&
                        value.Length > trimmedSuffix.Length + 1 &&
                        value.EndsWith(trimmedSuffix, StringComparison.OrdinalIgnoreCase))
                    {
                        var prev = value[value.Length - trimmedSuffix.Length - 1];
                        if (char.IsWhiteSpace(prev) || prev == '_' || prev == '-')
                        {
                            value = value.Substring(0, value.Length - trimmedSuffix.Length - 1).TrimEnd();
                            changed = true;
                            continue;
                        }
                    }

                    if (value.Length > suffix.Length &&
                        value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        value = value.Substring(0, value.Length - suffix.Length).TrimEnd();
                        changed = true;
                    }
                }
            }

            return value;
        }

        public static bool IsCompactElement(
            string normalizedName,
            string fullPath,
            IList<string> compactPatterns,
            IList<string> excludeCompactPatterns)
        {
            if (compactPatterns == null || compactPatterns.Count == 0)
                return false;

            var nameText = normalizedName ?? string.Empty;
            var pathText = fullPath ?? string.Empty;
            if (nameText.Length == 0 && pathText.Length == 0)
                return false;

            if (excludeCompactPatterns != null)
            {
                for (var i = 0; i < excludeCompactPatterns.Count; i++)
                {
                    if (MatchesPattern(nameText, excludeCompactPatterns[i]) ||
                        MatchesPattern(pathText, excludeCompactPatterns[i]))
                        return false;
                }
            }

            for (var i = 0; i < compactPatterns.Count; i++)
            {
                if (MatchesPattern(nameText, compactPatterns[i]) ||
                    MatchesPattern(pathText, compactPatterns[i]))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Matches a "regex:" pattern, a '*'/'?' wildcard mask, or a case-insensitive substring.
        /// A regex or wildcard match that exceeds the 200 ms safety timeout counts as a non-match
        /// instead of failing the whole grouping run. The engine has no per-row warnings channel
        /// (<see cref="ClashRuleTestPlan"/> carries counts only), so the timeout is not reported.
        /// </summary>
        public static bool MatchesPattern(string text, string pattern)
        {
            if (string.IsNullOrWhiteSpace(pattern) || string.IsNullOrEmpty(text))
                return false;

            var trimmed = pattern.Trim();
            if (trimmed.StartsWith("regex:", StringComparison.OrdinalIgnoreCase))
            {
                var expr = trimmed.Substring(6);
                if (expr.Length == 0)
                    return false;
                return IsMatchWithinTimeout(text, expr);
            }

            if (trimmed.IndexOf('*') >= 0 || trimmed.IndexOf('?') >= 0)
            {
                var regexPattern = "^" + Regex.Escape(trimmed).Replace("\\*", ".*").Replace("\\?", ".") + "$";
                return IsMatchWithinTimeout(text, regexPattern);
            }

            return text.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsMatchWithinTimeout(string text, string regexPattern)
        {
            try
            {
                return Regex.IsMatch(text, regexPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, PatternMatchTimeout);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        /// <summary>
        /// takenGroupNames receives the row indices that got a group and returns the names of existing
        /// groups the plan must leave alone; null means there are none.
        /// </summary>
        public static ClashRuleTestPlan PlanForTest(string testName, IList<ClashRuleInputRow> rows, ClashGroupByRulesRequest request,
            Func<IEnumerable<int>, IEnumerable<string>> takenGroupNames = null)
        {
            var plan = new ClashRuleTestPlan();
            if (rows == null || rows.Count == 0)
                return plan;

            request = request ?? new ClashGroupByRulesRequest();
            var alwaysMm = request.AlwaysMergeDistanceMm.GetValueOrDefault(DefaultAlwaysMergeDistanceMm);
            var sharedMm = request.SharedElementMergeDistanceMm.GetValueOrDefault(DefaultSharedElementMergeDistanceMm);
            var mergeSamePair = request.MergeSamePairAnyDistance.GetValueOrDefault(true);
            var compactPatterns = request.CompactElementPatterns ?? new List<string>();
            var excludeCompactPatterns = request.ExcludeCompactElementPatterns ?? new List<string>();
            var mergeCompact = request.MergeSameCompactElementAnyDistance.GetValueOrDefault(compactPatterns.Count > 0);
            var stripSuffixes = request.StripElementNameSuffixes != null && request.StripElementNameSuffixes.Count > 0
                ? request.StripElementNameSuffixes
                : (IList<string>)DefaultStripSuffixes;
            var sortBy = string.IsNullOrWhiteSpace(request.SortBy) ? DefaultSortBy : request.SortBy.Trim().ToLowerInvariant();
            var template = string.IsNullOrWhiteSpace(request.GroupNameTemplate) ? DefaultGroupNameTemplate : request.GroupNameTemplate;
            var startIndex = request.StartIndex.GetValueOrDefault(1);
            var minGroupSize = request.MinGroupSize.GetValueOrDefault(1);

            var n = rows.Count;
            var key1 = new string[n];
            var key2 = new string[n];
            var dedupKey1 = new string[n];
            var dedupKey2 = new string[n];
            var isSuffixed = new bool[n];
            var excludedFromGrouping = new bool[n];
            var hasStatusHit = new bool[n];

            var dupAction = string.IsNullOrWhiteSpace(request.InsulationDuplicateAction)
                ? "none"
                : request.InsulationDuplicateAction.Trim().ToLowerInvariant();
            var dupStatus = string.IsNullOrWhiteSpace(request.DuplicateStatus) ? "Approved" : request.DuplicateStatus.Trim();
            var dupComment = request.DuplicateComment == null ? "Duplicate insulation clash" : request.DuplicateComment.Trim();
            var excludeNameContains = (request.ExcludeNameContains ?? new List<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .ToList();

            var nonSuffixedPairs = dupAction == "none"
                ? null
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < n; i++)
            {
                var row = rows[i];
                var raw1 = (row.Item1Name ?? string.Empty).Trim();
                var raw2 = (row.Item2Name ?? string.Empty).Trim();
                key1[i] = NormalizeElementName(raw1, stripSuffixes);
                key2[i] = NormalizeElementName(raw2, stripSuffixes);
                dedupKey1[i] = NormalizeElementIdentity(raw1, row.Item1Path, stripSuffixes);
                dedupKey2[i] = NormalizeElementIdentity(raw2, row.Item2Path, stripSuffixes);
                isSuffixed[i] = !string.Equals(key1[i], raw1, StringComparison.OrdinalIgnoreCase)
                             || !string.Equals(key2[i], raw2, StringComparison.OrdinalIgnoreCase);

                if (excludeNameContains.Count > 0 && MatchesAnyNameMask(row, excludeNameContains))
                {
                    excludedFromGrouping[i] = true;
                    plan.ExcludedByNameCount++;
                    continue;
                }

                if (nonSuffixedPairs != null && !isSuffixed[i] && dedupKey1[i].Length > 0 && dedupKey2[i].Length > 0)
                    nonSuffixedPairs.Add(BuildCanonicalPairKey(dedupKey1[i], dedupKey2[i]));
            }

            for (var i = 0; i < n; i++)
            {
                if (excludedFromGrouping[i])
                    continue;

                var row = rows[i];
                var matchedRule = MatchFirstStatusRule(row, request.StatusRules);
                if (matchedRule != null)
                {
                    hasStatusHit[i] = true;
                    var exclude = matchedRule.ExcludeFromGrouping == true;
                    excludedFromGrouping[i] = exclude;
                    plan.StatusAssignments.Add(new ClashRuleStatusAssignment
                    {
                        RowIndex = row.Index,
                        Status = (matchedRule.Status ?? string.Empty).Trim(),
                        Comment = (matchedRule.Comment ?? string.Empty).Trim(),
                        AssignedTo = (matchedRule.AssignedTo ?? string.Empty).Trim(),
                        ExcludeFromGrouping = exclude,
                    });
                }

                if (nonSuffixedPairs != null &&
                    isSuffixed[i] &&
                    dedupKey1[i].Length > 0 &&
                    dedupKey2[i].Length > 0 &&
                    nonSuffixedPairs.Contains(BuildCanonicalPairKey(dedupKey1[i], dedupKey2[i])))
                {
                    plan.DeduplicatedCount++;
                    excludedFromGrouping[i] = true;
                    if (dupAction == "approve_duplicates" && !hasStatusHit[i])
                    {
                        hasStatusHit[i] = true;
                        plan.StatusAssignments.Add(new ClashRuleStatusAssignment
                        {
                            RowIndex = row.Index,
                            Status = dupStatus,
                            Comment = dupComment,
                            AssignedTo = string.Empty,
                            ExcludeFromGrouping = true,
                        });
                    }
                }
            }

            var activeIndices = new List<int>(n);
            for (var i = 0; i < n; i++)
            {
                if (!excludedFromGrouping[i])
                    activeIndices.Add(i);
            }

            if (activeIndices.Count == 0)
                return plan;

            var parent = new int[n];
            var rank = new int[n];
            for (var i = 0; i < n; i++)
                parent[i] = i;

            // Tier 1: Spatial hash union for clash points within alwaysMergeDistanceMm.
            if (alwaysMm > 0)
            {
                var cellSize = Math.Max(1.0, alwaysMm);
                var alwaysSq = alwaysMm * alwaysMm;
                var grid = new Dictionary<GridCell, List<int>>();
                for (var a = 0; a < activeIndices.Count; a++)
                {
                    var idx = activeIndices[a];
                    var row = rows[idx];
                    if (!row.XMm.HasValue || !row.YMm.HasValue || !row.ZMm.HasValue)
                        continue;
                    var cell = new GridCell(
                        (long)Math.Floor(row.XMm.Value / cellSize),
                        (long)Math.Floor(row.YMm.Value / cellSize),
                        (long)Math.Floor(row.ZMm.Value / cellSize));
                    List<int> bucket;
                    if (!grid.TryGetValue(cell, out bucket))
                    {
                        bucket = new List<int>();
                        grid[cell] = bucket;
                    }
                    bucket.Add(idx);
                }

                foreach (var kv in grid)
                {
                    var cell = kv.Key;
                    var list = kv.Value;
                    for (var dx = -1; dx <= 1; dx++)
                    for (var dy = -1; dy <= 1; dy++)
                    for (var dz = -1; dz <= 1; dz++)
                    {
                        var neighborCell = new GridCell(cell.X + dx, cell.Y + dy, cell.Z + dz);
                        List<int> neighborList;
                        if (!grid.TryGetValue(neighborCell, out neighborList))
                            continue;

                        for (var ia = 0; ia < list.Count; ia++)
                        {
                            var i = list[ia];
                            var ri = rows[i];
                            for (var ib = 0; ib < neighborList.Count; ib++)
                            {
                                var j = neighborList[ib];
                                if (j <= i)
                                    continue;
                                var rj = rows[j];
                                if (DistanceSquaredMm(ri, rj) <= alwaysSq)
                                    Union(parent, rank, i, j);
                            }
                        }
                    }
                }
            }

            // Tier 2: Shared canonical element within sharedElementMergeDistanceMm (3D spatial hash).
            if (sharedMm > alwaysMm)
            {
                var sharedCellSize = Math.Max(1.0, sharedMm);
                var sharedSq = sharedMm * sharedMm;
                var sharedGrid = new Dictionary<GridCell, List<int>>();
                for (var a = 0; a < activeIndices.Count; a++)
                {
                    var idx = activeIndices[a];
                    var row = rows[idx];
                    if (!row.XMm.HasValue || !row.YMm.HasValue || !row.ZMm.HasValue)
                        continue;
                    if (key1[idx].Length == 0 && key2[idx].Length == 0)
                        continue;
                    var cell = new GridCell(
                        (long)Math.Floor(row.XMm.Value / sharedCellSize),
                        (long)Math.Floor(row.YMm.Value / sharedCellSize),
                        (long)Math.Floor(row.ZMm.Value / sharedCellSize));
                    List<int> bucket;
                    if (!sharedGrid.TryGetValue(cell, out bucket))
                    {
                        bucket = new List<int>();
                        sharedGrid[cell] = bucket;
                    }
                    bucket.Add(idx);
                }

                foreach (var kv in sharedGrid)
                {
                    var cell = kv.Key;
                    var list = kv.Value;
                    for (var dx = -1; dx <= 1; dx++)
                    for (var dy = -1; dy <= 1; dy++)
                    for (var dz = -1; dz <= 1; dz++)
                    {
                        var neighborCell = new GridCell(cell.X + dx, cell.Y + dy, cell.Z + dz);
                        List<int> neighborList;
                        if (!sharedGrid.TryGetValue(neighborCell, out neighborList))
                            continue;

                        for (var ia = 0; ia < list.Count; ia++)
                        {
                            var i = list[ia];
                            var ri = rows[i];
                            for (var ib = 0; ib < neighborList.Count; ib++)
                            {
                                var j = neighborList[ib];
                                if (j <= i)
                                    continue;
                                if (Find(parent, i) == Find(parent, j))
                                    continue;
                                if (!SharesCanonicalElement(key1[i], key2[i], key1[j], key2[j]))
                                    continue;
                                var rj = rows[j];
                                if (DistanceSquaredMm(ri, rj) <= sharedSq)
                                    Union(parent, rank, i, j);
                            }
                        }
                    }
                }
            }

            // Tier 3: Same canonical element pair at any distance.
            if (mergeSamePair)
            {
                var firstByPair = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (var a = 0; a < activeIndices.Count; a++)
                {
                    var idx = activeIndices[a];
                    var pairKey = BuildCanonicalPairKey(key1[idx], key2[idx]);
                    if (string.IsNullOrEmpty(pairKey))
                        continue;
                    int firstIdx;
                    if (firstByPair.TryGetValue(pairKey, out firstIdx))
                        Union(parent, rank, firstIdx, idx);
                    else
                        firstByPair[pairKey] = idx;
                }
            }

            // Tier 4: Same canonical compact element at any distance.
            if (mergeCompact && compactPatterns.Count > 0)
            {
                var firstByCompact = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (var a = 0; a < activeIndices.Count; a++)
                {
                    var idx = activeIndices[a];
                    var row = rows[idx];
                    if (IsCompactElement(key1[idx], row.Item1Path, compactPatterns, excludeCompactPatterns))
                        UnionByKey(firstByCompact, key1[idx], idx, parent, rank);
                    if (IsCompactElement(key2[idx], row.Item2Path, compactPatterns, excludeCompactPatterns))
                        UnionByKey(firstByCompact, key2[idx], idx, parent, rank);
                }
            }

            // Collect clusters.
            var clusters = new Dictionary<int, List<int>>();
            for (var a = 0; a < activeIndices.Count; a++)
            {
                var idx = activeIndices[a];
                var root = Find(parent, idx);
                List<int> members;
                if (!clusters.TryGetValue(root, out members))
                {
                    members = new List<int>();
                    clusters[root] = members;
                }
                members.Add(idx);
            }

            var drafts = new List<ClashRulePlanGroupInternal>();
            foreach (var members in clusters.Values)
            {
                if (members.Count < minGroupSize)
                {
                    plan.SingletonsSkippedCount += members.Count;
                    continue;
                }

                var group = new ClashRulePlanGroupInternal
                {
                    TestName = testName ?? string.Empty,
                };
                double sumX = 0, sumY = 0, sumZ = 0;
                var pointCount = 0;
                double? maxDepth = null;
                var statusHits = 0;

                for (var m = 0; m < members.Count; m++)
                {
                    var idx = members[m];
                    var row = rows[idx];
                    group.RowIndices.Add(row.Index);
                    if (hasStatusHit[idx])
                        statusHits++;
                    if (row.XMm.HasValue && row.YMm.HasValue && row.ZMm.HasValue)
                    {
                        sumX += row.XMm.Value;
                        sumY += row.YMm.Value;
                        sumZ += row.ZMm.Value;
                        pointCount++;
                    }
                    if (row.DistanceMm.HasValue)
                    {
                        // Navisworks hard clash penetration distances are negative; clearances (> 0) have 0 penetration depth.
                        var depth = row.DistanceMm.Value < 0 ? Math.Round(-row.DistanceMm.Value, 3) : 0.0;
                        if (!maxDepth.HasValue || depth > maxDepth.Value)
                            maxDepth = depth;
                    }
                }

                group.MaxDepthMm = maxDepth;
                group.StatusRuleHitCount = statusHits;
                if (pointCount > 0)
                {
                    group.Centroid = new Point3Info
                    {
                        X = Math.Round(sumX / pointCount, 1),
                        Y = Math.Round(sumY / pointCount, 1),
                        Z = Math.Round(sumZ / pointCount, 1),
                    };
                }

                var firstIdx = members[0];
                group.PrimaryItem1 = key1[firstIdx];
                group.PrimaryItem2 = key2[firstIdx];
                drafts.Add(group);
            }

            var sorted = SortGroups(drafts, sortBy, rows);
            var names = new ClashGroupNameAllocator(
                takenGroupNames == null ? null : takenGroupNames(sorted.SelectMany(g => g.RowIndices)));
            var nextIndex = startIndex;
            foreach (var g in sorted)
            {
                g.GroupName = names.Allocate(index =>
                {
                    g.SequenceIndex = index;
                    return FormatGroupName(template, g);
                }, ref nextIndex);
                g.SequenceIndex = nextIndex;
                nextIndex = ClashGroupNameAllocator.Next(nextIndex);
                plan.Groups.Add(g);
            }

            return plan;
        }

        public static string FormatGroupName(string template, ClashRulePlanGroupInternal group)
        {
            var raw = string.IsNullOrWhiteSpace(template) ? DefaultGroupNameTemplate : template;
            string result;
            try
            {
                result = GroupNameTokenRegex.Replace(raw, match =>
                {
                    var value = ResolveGroupNameToken(match.Groups[1].Value, match.Groups[2], group);
                    return value ?? match.Value;
                });
            }
            catch (RegexMatchTimeoutException)
            {
                result = raw;
            }

            return result.Trim();
        }

        /// <summary>
        /// Value of one group-name token, or null to leave the token text unchanged. Only {index}
        /// is case-insensitive and takes a ":format"; the other tokens are exact and format-free.
        /// </summary>
        private static string ResolveGroupNameToken(string token, Group format, ClashRulePlanGroupInternal group)
        {
            var c = CultureInfo.InvariantCulture;
            if (string.Equals(token, "index", StringComparison.OrdinalIgnoreCase))
            {
                if (!format.Success)
                    return group.SequenceIndex.ToString(c);
                try
                {
                    return group.SequenceIndex.ToString(format.Value, c);
                }
                catch (FormatException)
                {
                    return group.SequenceIndex.ToString(c);
                }
            }

            if (format.Success)
                return null;

            switch (token)
            {
                case "testName":
                    return group.TestName ?? string.Empty;
                case "count":
                    return group.RowIndices.Count.ToString(c);
                case "depthMm":
                    return group.MaxDepthMm.HasValue ? Math.Round(group.MaxDepthMm.Value, 1).ToString(c) : "0";
                case "item1":
                    return group.PrimaryItem1 ?? string.Empty;
                case "item2":
                    return group.PrimaryItem2 ?? string.Empty;
                case "x":
                    return group.Centroid == null ? "0" : group.Centroid.X.ToString(c);
                case "y":
                    return group.Centroid == null ? "0" : group.Centroid.Y.ToString(c);
                case "z":
                    return group.Centroid == null ? "0" : group.Centroid.Z.ToString(c);
                default:
                    return null;
            }
        }

        private static List<ClashRulePlanGroupInternal> SortGroups(
            List<ClashRulePlanGroupInternal> drafts,
            string sortBy,
            IList<ClashRuleInputRow> rows)
        {
            switch (sortBy)
            {
                case "depth_asc":
                    return drafts
                        .OrderBy(g => g.MaxDepthMm.GetValueOrDefault(double.MaxValue))
                        .ThenByDescending(g => g.RowIndices.Count)
                        .ThenBy(g => g.RowIndices[0])
                        .ToList();
                case "count_desc":
                    return drafts
                        .OrderByDescending(g => g.RowIndices.Count)
                        .ThenByDescending(g => g.MaxDepthMm.GetValueOrDefault(-1))
                        .ThenBy(g => g.RowIndices[0])
                        .ToList();
                case "z_desc":
                    return drafts
                        .OrderByDescending(g => g.Centroid == null ? double.MinValue : g.Centroid.Z)
                        .ThenByDescending(g => g.MaxDepthMm.GetValueOrDefault(-1))
                        .ThenBy(g => g.RowIndices[0])
                        .ToList();
                case "z_asc":
                    return drafts
                        .OrderBy(g => g.Centroid == null ? double.MaxValue : g.Centroid.Z)
                        .ThenByDescending(g => g.MaxDepthMm.GetValueOrDefault(-1))
                        .ThenBy(g => g.RowIndices[0])
                        .ToList();
                case "name_asc":
                    return drafts
                        .OrderBy(g => g.PrimaryItem1 ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(g => g.PrimaryItem2 ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(g => g.RowIndices[0])
                        .ToList();
                default: // depth_desc
                    return drafts
                        .OrderByDescending(g => g.MaxDepthMm.GetValueOrDefault(-1))
                        .ThenByDescending(g => g.RowIndices.Count)
                        .ThenBy(g => g.RowIndices[0])
                        .ToList();
            }
        }

        private static ClashRuleStatusAction MatchFirstStatusRule(ClashRuleInputRow row, IList<ClashRuleStatusAction> rules)
        {
            if (rules == null || rules.Count == 0)
                return null;

            for (var i = 0; i < rules.Count; i++)
            {
                var rule = rules[i];
                if (rule == null || string.IsNullOrWhiteSpace(rule.NamePattern))
                    continue;

                var target = string.IsNullOrWhiteSpace(rule.MatchTarget) ? "any" : rule.MatchTarget.Trim().ToLowerInvariant();
                var matched = false;
                if (target == "name")
                {
                    matched = MatchesPattern(row.Item1Name, rule.NamePattern) ||
                              MatchesPattern(row.Item2Name, rule.NamePattern);
                }
                else if (target == "path")
                {
                    matched = MatchesPattern(row.Item1Path, rule.NamePattern) ||
                              MatchesPattern(row.Item2Path, rule.NamePattern);
                }
                else if (target == "result_name")
                {
                    matched = MatchesPattern(row.ResultName, rule.NamePattern);
                }
                else
                {
                    matched = MatchesPattern(row.Item1Name, rule.NamePattern) ||
                              MatchesPattern(row.Item2Name, rule.NamePattern) ||
                              MatchesPattern(row.Item1Path, rule.NamePattern) ||
                              MatchesPattern(row.Item2Path, rule.NamePattern) ||
                              MatchesPattern(row.ResultName, rule.NamePattern);
                }

                if (matched)
                    return rule;
            }

            return null;
        }

        private static string NormalizeElementIdentity(string rawName, string rawPath, IList<string> stripSuffixes)
        {
            var normalizedName = NormalizeElementName(rawName, stripSuffixes);
            if (string.IsNullOrWhiteSpace(rawPath))
                return normalizedName;

            var segments = rawPath.Split(new[] { " / " }, StringSplitOptions.None);
            if (segments.Length == 0)
                return normalizedName;
            var lastIdx = segments.Length - 1;
            segments[lastIdx] = NormalizeElementName(segments[lastIdx], stripSuffixes);
            return string.Join(" / ", segments);
        }

        private static bool SharesCanonicalElement(string a1, string a2, string b1, string b2)
        {
            if (a1.Length > 0 && (string.Equals(a1, b1, StringComparison.OrdinalIgnoreCase) || string.Equals(a1, b2, StringComparison.OrdinalIgnoreCase)))
                return true;
            if (a2.Length > 0 && (string.Equals(a2, b1, StringComparison.OrdinalIgnoreCase) || string.Equals(a2, b2, StringComparison.OrdinalIgnoreCase)))
                return true;
            return false;
        }

        private static bool MatchesAnyNameMask(ClashRuleInputRow row, IList<string> patterns)
        {
            if (row == null || patterns == null || patterns.Count == 0)
                return false;
            for (var i = 0; i < patterns.Count; i++)
            {
                var pattern = patterns[i];
                if (MatchesPattern(row.Item1Name, pattern) ||
                    MatchesPattern(row.Item2Name, pattern) ||
                    MatchesPattern(row.Item1Path, pattern) ||
                    MatchesPattern(row.Item2Path, pattern))
                    return true;
            }
            return false;
        }

        private static void AddElementPosting(IDictionary<string, List<int>> map, string key, int idx)
        {
            if (string.IsNullOrEmpty(key))
                return;
            List<int> list;
            if (!map.TryGetValue(key, out list))
            {
                list = new List<int>();
                map[key] = list;
            }
            list.Add(idx);
        }

        private static string BuildCanonicalPairKey(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
                return string.Empty;
            return StringComparer.OrdinalIgnoreCase.Compare(a, b) <= 0
                ? a + "\u001F" + b
                : b + "\u001F" + a;
        }

        private static void UnionByKey(IDictionary<string, int> firstByKey, string key, int idx, int[] parent, int[] rank)
        {
            if (string.IsNullOrEmpty(key))
                return;
            int firstIdx;
            if (firstByKey.TryGetValue(key, out firstIdx))
                Union(parent, rank, firstIdx, idx);
            else
                firstByKey[key] = idx;
        }

        private static double DistanceSquaredMm(ClashRuleInputRow a, ClashRuleInputRow b)
        {
            var dx = a.XMm.Value - b.XMm.Value;
            var dy = a.YMm.Value - b.YMm.Value;
            var dz = a.ZMm.Value - b.ZMm.Value;
            return (dx * dx) + (dy * dy) + (dz * dz);
        }

        private static int Find(int[] parent, int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        private static void Union(int[] parent, int[] rank, int a, int b)
        {
            var ra = Find(parent, a);
            var rb = Find(parent, b);
            if (ra == rb)
                return;
            if (rank[ra] < rank[rb])
                parent[ra] = rb;
            else if (rank[ra] > rank[rb])
                parent[rb] = ra;
            else
            {
                parent[rb] = ra;
                rank[ra]++;
            }
        }

        private struct GridCell : IEquatable<GridCell>
        {
            public readonly long X;
            public readonly long Y;
            public readonly long Z;

            public GridCell(long x, long y, long z)
            {
                X = x;
                Y = y;
                Z = z;
            }

            public bool Equals(GridCell other)
            {
                return X == other.X && Y == other.Y && Z == other.Z;
            }

            public override bool Equals(object obj)
            {
                return obj is GridCell other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    var h = X.GetHashCode();
                    h = (h * 397) ^ Y.GetHashCode();
                    h = (h * 397) ^ Z.GetHashCode();
                    return h;
                }
            }
        }
    }
}
