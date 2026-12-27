using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace NavisHelper.Agent.Contracts
{
    public static class ClashGroupNameHelper
    {
        public const string SideTagA = " [NH:A]";
        public const string SideTagB = " [NH:B]";
        public const string GroupNameModeOwnerName = "owner_name";
        public const string GroupNameModeOwnerPath = "owner_path";

        public static string ExtractSideTag(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            var trimmed = value.TrimEnd();
            if (trimmed.EndsWith(SideTagA, StringComparison.OrdinalIgnoreCase))
                return SideTagA;
            if (trimmed.EndsWith(SideTagB, StringComparison.OrdinalIgnoreCase))
                return SideTagB;
            return string.Empty;
        }

        public static string RemoveSideTag(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            var trimmed = value.TrimEnd();
            var tag = ExtractSideTag(trimmed);
            if (string.IsNullOrEmpty(tag))
                return value.Trim();

            return trimmed.Substring(0, trimmed.Length - tag.Length).Trim();
        }

        public static string StripLeadingNumber(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            return Regex.Replace(value.Trim(), @"^\d+\s+-\s+", string.Empty).Trim();
        }

        public static string BuildMatchKey(string groupName)
        {
            return BuildMatchKey(groupName, stripExistingNumber: true);
        }

        internal static string BuildMatchKey(string groupName, bool stripExistingNumber)
        {
            if (string.IsNullOrWhiteSpace(groupName))
                return string.Empty;

            var tag = ExtractSideTag(groupName);
            var cleanName = RemoveSideTag(groupName);
            if (stripExistingNumber)
                cleanName = StripLeadingNumber(cleanName);
            return NormalizeKey(cleanName) + "|" + NormalizeKey(tag);
        }

        public static string FindMatchingGroupName(IEnumerable<string> existingGroupNames, string requestedGroupName)
        {
            if (existingGroupNames == null || string.IsNullOrWhiteSpace(requestedGroupName))
                return null;

            var names = existingGroupNames
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .ToList();
            var exact = names.FirstOrDefault(name => string.Equals(name, requestedGroupName, StringComparison.OrdinalIgnoreCase));
            if (exact != null)
                return exact;

            var expectedKey = BuildMatchKey(requestedGroupName, stripExistingNumber: false);
            if (string.IsNullOrWhiteSpace(expectedKey))
                return null;

            return names.FirstOrDefault(name => string.Equals(BuildMatchKey(name), expectedKey, StringComparison.OrdinalIgnoreCase));
        }

        public static bool MatchesPrefix(string groupName, string groupNamePrefix)
        {
            if (string.IsNullOrWhiteSpace(groupNamePrefix))
                return true;
            if (string.IsNullOrWhiteSpace(groupName))
                return false;

            var cleanName = StripLeadingNumber(RemoveSideTag(groupName));
            return cleanName.StartsWith(groupNamePrefix.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        public static string BuildGroupKey(string groupNameMode, string ownerName, string ownerPath)
        {
            return NormalizeKey(SelectGroupSource(groupNameMode, ownerName, ownerPath, string.Empty));
        }

        public static string BuildCleanName(string groupNameMode, string prefix, string ownerName, string ownerPath)
        {
            var source = SelectGroupSource(groupNameMode, ownerName, ownerPath, "Group");
            var name = ClashRenumberNameHelper.SanitizeNamePart(source, 180);
            if (!string.IsNullOrWhiteSpace(prefix))
                name = ClashRenumberNameHelper.SanitizeNamePart(prefix, 40) + " " + name;

            return ClashRenumberNameHelper.SanitizeNamePart(name, 220);
        }

        /// <summary>
        /// Clean names for the planned groups of one test, one per distinct owner, in plan order (#654).
        /// In owner_name mode, owners that share a display name are told apart by the shortest tail of
        /// their parent path, as in "Facet Group (STWALL 1)". Names still equal after that, in either
        /// mode, get an ordinal " (2)". An owner whose name no other owner shares keeps its plain name.
        /// An owner with a positive ownerPositions entry (its 1-based place among its siblings) whose name
        /// is still shared takes that number as its ordinal, so its name does not depend on which other
        /// owners are planned. Other ordinals are given in the order of ownerKeys (a stable owner
        /// identity), then path, so the same owner gets the same name whatever the input order.
        /// </summary>
        public static IList<string> BuildDistinctCleanNames(
            string groupNameMode,
            string prefix,
            IList<string> ownerNames,
            IList<string> ownerPaths,
            IList<string> ownerKeys = null,
            IList<int> ownerPositions = null)
        {
            var count = ownerNames == null ? 0 : ownerNames.Count;
            var names = new string[count];
            var buckets = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (var index = 0; index < count; index++)
            {
                names[index] = BuildCleanName(groupNameMode, prefix, ownerNames[index], ItemAt(ownerPaths, index));
                List<int> bucket;
                var key = NormalizeKey(names[index]);
                if (!buckets.TryGetValue(key, out bucket))
                    buckets[key] = bucket = new List<int>();
                bucket.Add(index);
            }

            var shared = buckets.Values.Where(candidate => candidate.Count > 1).ToList();
            if (!string.Equals(groupNameMode, GroupNameModeOwnerPath, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var bucket in shared)
                {
                    var contexts = DistinguishingParentTails(
                        bucket.Select(index => ParentSegments(ItemAt(ownerPaths, index), ownerNames[index])).ToList());
                    for (var position = 0; position < bucket.Count; position++)
                    {
                        var index = bucket[position];
                        if (string.IsNullOrWhiteSpace(ownerNames[index]) || contexts[position].Length == 0)
                            continue;
                        var label = ownerNames[index].Trim() + " (" + contexts[position] + ")";
                        names[index] = BuildCleanName(GroupNameModeOwnerName, prefix, label, ItemAt(ownerPaths, index));
                    }
                }
            }

            // Plain names of unshared owners are reserved first, so a generated name never takes one.
            var taken = new HashSet<string>(
                buckets.Values.Where(candidate => candidate.Count == 1).Select(candidate => NormalizeKey(names[candidate[0]])),
                StringComparer.Ordinal);
            var nextOrdinal = new Dictionary<string, int>(StringComparer.Ordinal);
            // Ordinals follow the owners' stable keys and paths, never the input order, which depends on
            // result and group order and changes once the grouping itself has been applied.
            var stillShared = new HashSet<string>(
                shared
                    .SelectMany(candidate => candidate)
                    .GroupBy(candidate => NormalizeKey(names[candidate]), StringComparer.Ordinal)
                    .Where(group => group.Count() > 1)
                    .Select(group => group.Key),
                StringComparer.Ordinal);
            Func<int, int> positionOf = candidate =>
                ownerPositions != null && candidate < ownerPositions.Count ? ownerPositions[candidate] : 0;
            var ordinalOrder = shared
                .SelectMany(candidate => candidate)
                .OrderBy(candidate => positionOf(candidate) > 0 ? 0 : 1)
                .ThenBy(candidate => ItemAt(ownerKeys, candidate), StringComparer.Ordinal)
                .ThenBy(candidate => NormalizeKey(ItemAt(ownerPaths, candidate)), StringComparer.Ordinal)
                .ThenBy(candidate => candidate);
            foreach (var index in ordinalOrder)
            {
                var key = NormalizeKey(names[index]);
                if (positionOf(index) > 0 && stillShared.Contains(key))
                {
                    var positioned = WithOrdinal(names[index], positionOf(index));
                    if (taken.Add(NormalizeKey(positioned)))
                    {
                        names[index] = positioned;
                        continue;
                    }
                }

                if (taken.Add(key))
                    continue;
                int ordinal;
                if (!nextOrdinal.TryGetValue(key, out ordinal))
                    ordinal = 2;
                string name;
                do
                {
                    name = WithOrdinal(names[index], ordinal++);
                }
                while (!taken.Add(NormalizeKey(name)));
                nextOrdinal[key] = ordinal;
                names[index] = name;
            }

            return names;
        }

        // For each parent-segment list, the shortest tail no other distinct path in the set shares.
        // Owners with identical paths cannot be told apart here; they get their direct parent and,
        // later, an ordinal. Each tail length is checked in one pass, so a large bucket stays linear.
        private static string[] DistinguishingParentTails(IList<string[]> parents)
        {
            var contexts = new string[parents.Count];
            var fullKeys = parents.Select(segments => TailKey(segments, segments.Length)).ToArray();
            var depth = parents.Count == 0 ? 0 : parents.Max(segments => segments.Length);
            var unresolved = parents.Count;
            for (var take = 1; take <= depth && unresolved > 0; take++)
            {
                var keys = new string[parents.Count];
                var pathsByTail = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                for (var position = 0; position < parents.Count; position++)
                {
                    var segments = parents[position];
                    keys[position] = segments.Length >= take ? "t:" + TailKey(segments, take) : "s:" + fullKeys[position];
                    HashSet<string> paths;
                    if (!pathsByTail.TryGetValue(keys[position], out paths))
                        pathsByTail[keys[position]] = paths = new HashSet<string>(StringComparer.Ordinal);
                    paths.Add(fullKeys[position]);
                }

                for (var position = 0; position < parents.Count; position++)
                {
                    var segments = parents[position];
                    if (contexts[position] != null || segments.Length < take || pathsByTail[keys[position]].Count != 1)
                        continue;
                    contexts[position] = string.Join(" - ", segments.Skip(segments.Length - take));
                    unresolved--;
                }
            }

            for (var position = 0; position < parents.Count; position++)
                contexts[position] = contexts[position] ?? string.Join(" - ", parents[position]);
            return contexts;
        }

        private static string TailKey(string[] segments, int take)
        {
            return string.Join("\u001f", segments.Skip(segments.Length - take).Select(NormalizeKey));
        }

        // The owner's own name may contain " / ", so as many trailing segments as it has are dropped.
        private static string[] ParentSegments(string ownerPath, string ownerName)
        {
            var segments = (ownerPath ?? string.Empty)
                .Split(new[] { " / " }, StringSplitOptions.None)
                .Select(segment => segment.Trim())
                .ToList();
            var own = Math.Min(segments.Count, (ownerName ?? string.Empty).Split(new[] { " / " }, StringSplitOptions.None).Length);
            segments.RemoveRange(segments.Count - own, own);
            return segments.Where(segment => segment.Length > 0).ToArray();
        }

        private static string WithOrdinal(string name, int ordinal)
        {
            var suffix = " (" + ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
            var head = name ?? string.Empty;
            if (head.Length + suffix.Length > 220)
                head = head.Substring(0, 220 - suffix.Length).TrimEnd();
            return head + suffix;
        }

        private static string ItemAt(IList<string> values, int index)
        {
            return values != null && index < values.Count ? values[index] ?? string.Empty : string.Empty;
        }

        public static string BuildGroupName(string side, string cleanName, bool includeNavisHelperSideTag)
        {
            var value = ClashRenumberNameHelper.SanitizeNamePart(cleanName, 220);
            if (!includeNavisHelperSideTag)
                return value;

            return value + GetSideTag(side);
        }

        public static string GetSideTag(string side)
        {
            return string.Equals(side, "A", StringComparison.OrdinalIgnoreCase) ? SideTagA : SideTagB;
        }

        public static bool IsTaggedSideGroup(string groupName, string side)
        {
            if (string.IsNullOrWhiteSpace(groupName))
                return false;

            return groupName.EndsWith(GetSideTag(side), StringComparison.OrdinalIgnoreCase);
        }

        public static bool ShouldRemoveExistingGroup(string groupName, string side, string groupNamePrefix)
        {
            return IsTaggedSideGroup(groupName, side) && MatchesPrefix(groupName, groupNamePrefix);
        }

        public static HashSet<string> BuildMatchKeySet(IEnumerable<string> groupNames)
        {
            return new HashSet<string>(
                (groupNames ?? Enumerable.Empty<string>())
                    .Select(BuildMatchKey)
                    .Where(key => !string.IsNullOrWhiteSpace(key)),
                StringComparer.OrdinalIgnoreCase);
        }

        public static bool ShouldRemoveEmptyGroup(string groupName, string side, ISet<string> plannedMatchKeys)
        {
            if (!IsTaggedSideGroup(groupName, side))
                return false;

            var key = BuildMatchKey(groupName);
            if (string.IsNullOrWhiteSpace(key))
                return false;

            return plannedMatchKeys == null || !plannedMatchKeys.Contains(key);
        }

        public static string NormalizeKey(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            return string.Join(" ", value.Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
        }

        private static string SelectGroupSource(string groupNameMode, string ownerName, string ownerPath, string fallback)
        {
            var source = string.Equals(groupNameMode, GroupNameModeOwnerPath, StringComparison.OrdinalIgnoreCase)
                ? ownerPath
                : ownerName;
            if (string.IsNullOrWhiteSpace(source))
                source = ownerPath;
            if (string.IsNullOrWhiteSpace(source))
                source = fallback;

            return source ?? string.Empty;
        }
    }
}
