using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.Agent.Services
{
    internal static class ClashGroupMutationService
    {
        public static string ReadPairProperty(ModelItem item, ModelItemCollection selected, string category, string property)
        {
            if (selected != null && selected.Count > 1) return "ambiguous";
            if (item == null && selected != null && selected.Count == 1) item = selected[0];
            var categories = item?.PropertyCategories?.Cast<PropertyCategory>()
                .Where(c => string.Equals(c.DisplayName, category, StringComparison.Ordinal)).ToList() ?? new List<PropertyCategory>();
            var values = categories.SelectMany(c => c.Properties.Cast<DataProperty>())
                .Where(p => string.Equals(p.DisplayName, property, StringComparison.Ordinal))
                .Select(p => DocumentCommandService.GetSelectionPropertyReportValue(p, out _));
            return ClashPropertyPairPlanner.Resolve(values, categories.Count > 1);
        }

        public static void VerifyMembership(ClashTest test, string name, IList<ClashResult> expected)
        {
            var group = FindGroup(test, name);
            // Resolve the same destination as FindOrCreateGroup, including numbered existing groups.
            if (group == null ||
                !EnumerateClashResultLocations(group).Select(r => r.Result.Guid).OrderBy(g => g)
                    .SequenceEqual(expected.Select(r => r.Guid).OrderBy(g => g)))
                throw new InvalidOperationException("Property pair group membership readback failed.");
        }

        public static ClashResultGroup FindOrCreateGroup(DocumentClashTests testsData, ClashTest test, string groupName)
        {
            if (testsData == null)
                throw new InvalidOperationException("Clash Detective data is not available.");
            if (test == null)
                throw new ArgumentNullException(nameof(test));

            var existing = FindGroup(test, groupName);
            if (existing != null)
                return existing;

            var newGroup = new ClashResultGroup { DisplayName = groupName };
            testsData.TestsInsertCopy(test, 0, newGroup);

            existing = FindGroup(test, groupName);
            if (existing == null)
                throw new InvalidOperationException("Could not create ClashResultGroup.");

            return existing;
        }

        /// <summary>Adds a group with exactly this name, even when a similar name already exists.</summary>
        public static ClashResultGroup CreateGroup(DocumentClashTests testsData, ClashTest test, string groupName)
        {
            testsData.TestsInsertCopy(test, 0, new ClashResultGroup { DisplayName = groupName });
            var created = test.Children.Count == 0 ? null : test.Children[0] as ClashResultGroup;
            if (created == null || !string.Equals(created.DisplayName, groupName, StringComparison.Ordinal))
                throw new InvalidOperationException("Could not create ClashResultGroup.");
            return created;
        }

        public static ClashResultGroup FindGroup(ClashTest test, string groupName)
        {
            if (test == null || test.Children == null || string.IsNullOrWhiteSpace(groupName))
                return null;

            var groups = test.Children
                .OfType<ClashResultGroup>()
                .ToList();
            var matchingName = ClashGroupNameHelper.FindMatchingGroupName(groups.Select(group => group.DisplayName), groupName);
            if (string.IsNullOrWhiteSpace(matchingName))
                return null;

            return groups.FirstOrDefault(group => string.Equals(group.DisplayName, matchingName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Names of top-level groups with a member the plan does not place. Rebuilding such a group would
        /// push that member out to the test root, so its name is not available to the plan (#1183, #1184).
        /// </summary>
        public static List<string> GroupNamesOutsidePlan(ClashTest test, IEnumerable<ClashResult> planned)
        {
            var targets = TargetResultSet.Create(planned);
            return test.Children.OfType<ClashResultGroup>()
                .Where(group => EnumerateClashResultLocations(group).Any(location => !targets.Contains(location.Result)))
                .Select(group => group.DisplayName)
                .ToList();
        }

        public static int RebuildGroup(DocumentClashTests testsData, ClashTest selectedTest, ClashResultGroup group, IList<ClashResult> targetResults)
        {
            if (testsData == null || selectedTest == null || group == null)
                return 0;

            var targets = TargetResultSet.Create(targetResults);
            if (targets.IsEmpty)
                return 0;

            var staleLocations = EnumerateClashResultLocations(group)
                .Where(location => location.Result != null && !targets.Contains(location.Result))
                .GroupBy(location => location.Parent)
                .ToList();
            foreach (var parentGroup in staleLocations)
            {
                foreach (var location in parentGroup.OrderByDescending(item => item.Index))
                    testsData.TestsMove(parentGroup.Key, location.Index, selectedTest, selectedTest.Children.Count);
            }

            return MoveIntoGroup(testsData, selectedTest, group, targets);
        }

        /// <summary>Moves results into the group and leaves its other members where they are.</summary>
        public static int MoveIntoGroup(DocumentClashTests testsData, ClashTest selectedTest, ClashResultGroup group, IList<ClashResult> targetResults)
        {
            return testsData == null || selectedTest == null || group == null
                ? 0
                : MoveIntoGroup(testsData, selectedTest, group, TargetResultSet.Create(targetResults));
        }

        private static int MoveIntoGroup(DocumentClashTests testsData, ClashTest selectedTest, ClashResultGroup group, TargetResultSet targets)
        {
            if (targets.IsEmpty)
                return 0;

            var moved = 0;
            // Parent wrappers are fresh objects on every Children access, so the target
            // group is recognised by Equals/Guid. Results already in it must stay put:
            // moving them to index 0 would also shift the indices of the remaining ones.
            var groupGuid = TryGetSavedItemGuid(group);
            var locations = EnumerateClashResultLocations(selectedTest)
                .Where(location => location.Result != null && targets.Contains(location.Result))
                .GroupBy(location => location.Parent)
                .Where(parentGroup => !IsSameSavedItem(parentGroup.Key, group, groupGuid))
                .ToList();

            foreach (var parentGroup in locations)
            {
                foreach (var location in parentGroup.OrderByDescending(item => item.Index))
                {
                    testsData.TestsMove(parentGroup.Key, location.Index, group, 0);
                    moved++;
                }
            }

            return moved;
        }

        public static void RemoveExistingGroups(DocumentClashTests testsData, ClashTest test, string side, string groupNamePrefix)
        {
            if (testsData == null || test == null || test.Children == null)
                return;

            var groups = test.Children
                .OfType<ClashResultGroup>()
                .Where(group => ClashGroupNameHelper.ShouldRemoveExistingGroup(group.DisplayName, side, groupNamePrefix))
                .ToList();

            foreach (var group in groups)
                RemoveGroup(testsData, test, group);
        }

        public static int RemoveEmptyGroups(DocumentClashTests testsData, ClashTest test, string side, IEnumerable<string> plannedGroupNames)
        {
            if (testsData == null || test == null || test.Children == null)
                return 0;

            var plannedKeys = ClashGroupNameHelper.BuildMatchKeySet(plannedGroupNames ?? new List<string>());

            var emptyGroups = test.Children
                .OfType<ClashResultGroup>()
                .Where(group =>
                    group.Children != null &&
                    group.Children.Count == 0 &&
                    ClashGroupNameHelper.ShouldRemoveEmptyGroup(group.DisplayName, side, plannedKeys))
                .ToList();

            foreach (var group in emptyGroups)
                RemoveGroup(testsData, test, group);

            return emptyGroups.Count;
        }

        public static int UngroupGroup(DocumentClashTests testsData, ClashTest test, ClashResultGroup group)
        {
            if (testsData == null || test == null || group == null)
                return 0;

            var resultCount = EnumerateClashResultLocations(group).Count();
            RemoveGroup(testsData, test, group);
            return resultCount;
        }

        private static void RemoveGroup(DocumentClashTests testsData, ClashTest test, ClashResultGroup group)
        {
            GroupItem parent;
            int index;
            if (!TryFindSavedItemLocation(test, group, out parent, out index))
                return;

            var persistentGroup = parent.Children[index] as ClashResultGroup;
            if (persistentGroup == null)
                return;

            var insertIndex = Math.Min(index + 1, parent.Children.Count);
            for (var childIndex = persistentGroup.Children.Count - 1; childIndex >= 0; childIndex--)
                testsData.TestsMove(persistentGroup, childIndex, parent, insertIndex);

            if (TryFindSavedItemLocation(test, persistentGroup, out parent, out index))
                testsData.TestsRemoveAt(parent, index);
        }

        private static IEnumerable<ClashResultLocation> EnumerateClashResultLocations(GroupItem parent)
        {
            if (parent == null || parent.Children == null)
                yield break;

            for (var i = 0; i < parent.Children.Count; i++)
            {
                var child = parent.Children[i];
                var result = child as ClashResult;
                if (result != null)
                {
                    yield return new ClashResultLocation
                    {
                        Parent = parent,
                        Index = i,
                        Result = result,
                    };
                    continue;
                }

                var group = child as GroupItem;
                if (group == null)
                    continue;

                foreach (var nested in EnumerateClashResultLocations(group))
                    yield return nested;
            }
        }

        private static SavedItemIdentity CreateSavedItemIdentity(SavedItem item)
        {
            if (item == null)
                return null;

            return new SavedItemIdentity
            {
                Guid = TryGetSavedItemGuid(item),
                Reference = item,
            };
        }

        private static bool IsSameSavedItem(SavedItem item, SavedItem expected, Guid expectedGuid)
        {
            if (item == null || expected == null)
                return false;
            if (object.ReferenceEquals(item, expected) || item.Equals(expected))
                return true;

            return expectedGuid != Guid.Empty && TryGetSavedItemGuid(item) == expectedGuid;
        }

        private static bool MatchesSavedItemIdentity(SavedItem item, SavedItemIdentity identity)
        {
            if (item == null || identity == null)
                return false;

            if (object.ReferenceEquals(item, identity.Reference))
                return true;

            var itemGuid = TryGetSavedItemGuid(item);
            if (itemGuid != Guid.Empty && identity.Guid != Guid.Empty)
                return itemGuid == identity.Guid;

            return false;
        }

        private static Guid TryGetSavedItemGuid(SavedItem item)
        {
            if (item == null)
                return Guid.Empty;

            try
            {
                return item.Guid;
            }
            catch
            {
                return Guid.Empty;
            }
        }

        private static bool TryFindSavedItemLocation(GroupItem parent, SavedItem target, out GroupItem targetParent, out int targetIndex)
        {
            targetParent = null;
            targetIndex = -1;
            if (parent == null || parent.Children == null || target == null)
                return false;

            var targetIdentity = CreateSavedItemIdentity(target);
            for (var i = 0; i < parent.Children.Count; i++)
            {
                var child = parent.Children[i];
                if (MatchesSavedItemIdentity(child, targetIdentity))
                {
                    targetParent = parent;
                    targetIndex = i;
                    return true;
                }

                var childGroup = child as GroupItem;
                if (childGroup != null && TryFindSavedItemLocation(childGroup, target, out targetParent, out targetIndex))
                    return true;
            }

            return false;
        }

        private sealed class ClashResultLocation
        {
            public GroupItem Parent;
            public int Index;
            public ClashResult Result;
        }

        private sealed class SavedItemIdentity
        {
            public Guid Guid;
            public SavedItem Reference;
        }

        // Target results indexed once per rebuild: each candidate's Guid is read a single
        // time and looked up in a hash set instead of being compared with every target.
        private sealed class TargetResultSet
        {
            private readonly HashSet<Guid> _guids = new HashSet<Guid>();
            private readonly List<SavedItem> _guidlessReferences = new List<SavedItem>();

            public bool IsEmpty
            {
                get { return _guids.Count == 0 && _guidlessReferences.Count == 0; }
            }

            public static TargetResultSet Create(IEnumerable<ClashResult> results)
            {
                var set = new TargetResultSet();
                foreach (var result in results ?? Enumerable.Empty<ClashResult>())
                {
                    if (result == null)
                        continue;

                    var guid = TryGetSavedItemGuid(result);
                    if (guid != Guid.Empty)
                        set._guids.Add(guid);
                    else
                        set._guidlessReferences.Add(result);
                }

                return set;
            }

            public bool Contains(SavedItem item)
            {
                if (item == null)
                    return false;

                var guid = TryGetSavedItemGuid(item);
                if (guid != Guid.Empty)
                    return _guids.Contains(guid);

                // Same fallback as before: an item without a Guid matches only by reference.
                return _guidlessReferences.Any(reference => object.ReferenceEquals(reference, item));
            }
        }
    }
}
