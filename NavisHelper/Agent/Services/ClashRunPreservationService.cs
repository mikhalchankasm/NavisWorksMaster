using System;
using System.Threading;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using NavisHelper.Agent.Contracts;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    internal static class ClashRunPreservationService
    {
        private const double MatchToleranceMm = 10.0;
        private const int NoGroup = -1;

        public static void RunTestPreservingReviewState(
            DocumentClashTests testsData,
            ClashTest test,
            ICollection<string> warnings = null)
        {
            if (testsData == null || test == null)
                throw new ArgumentNullException(testsData == null ? nameof(testsData) : nameof(test));

            var savedGroups = new List<ClashRerunGroupIdentity>();
            var snapshots = Capture(test, savedGroups);
            var testGuid = SafeGuid(test);
            var testName = SafeName(test);
            testsData.TestsRunTest(test);

            var refreshed = ResolveTest(testsData, testGuid, testName) ?? test;
            Restore(testsData, refreshed, snapshots, savedGroups);

            List<ClashIgnoreRule> ignoreRules = null;
            string loadError = null;
            bool loaded;
            try
            {
                loaded = ClashIgnoreRuleStore.TryLoad(
                    Autodesk.Navisworks.Api.Application.ActiveDocument,
                    out ignoreRules,
                    out loadError);
            }
            catch (Exception ex)
            {
                loaded = false;
                loadError = ex.Message;
            }

            if (!loaded)
            {
                string warning;
                if (ClashIgnoreRulePayloadRules.AddRunSkipWarning(warnings, loadError, out warning))
                    Logger.Warn(warning, "ClashMcp");
                return;
            }

            if (ignoreRules != null && ignoreRules.Count > 0)
                ClashIgnoreRuleStore.ApplyRules(testsData, refreshed, ignoreRules);
        }

        private static List<ResultSnapshot> Capture(ClashTest test, IList<ClashRerunGroupIdentity> savedGroups)
        {
            var snapshots = new List<ResultSnapshot>();
            AddSnapshots(test, NoGroup, savedGroups, snapshots);
            return snapshots;
        }

        private static void AddSnapshots(
            GroupItem parent, int topGroup, IList<ClashRerunGroupIdentity> savedGroups, ICollection<ResultSnapshot> snapshots)
        {
            if (parent == null || parent.Children == null)
                return;
            foreach (SavedItem child in parent.Children)
            {
                var result = child as ClashResult;
                if (result != null)
                {
                    snapshots.Add(new ResultSnapshot
                    {
                        PairKey = BuildPairKey(result),
                        X = result.Center == null ? (double?)null : result.Center.X,
                        Y = result.Center == null ? (double?)null : result.Center.Y,
                        Z = result.Center == null ? (double?)null : result.Center.Z,
                        Status = result.Status,
                        AssignedTo = ReadAssignee(result.AssignedTo),
                        Comments = result.Comments == null ? null : new CommentCollection(result.Comments),
                        TopGroup = topGroup,
                    });
                    continue;
                }
                var group = child as GroupItem;
                if (group == null)
                    continue;
                // Nested groups count as part of their top-level group; empty groups are listed too.
                if (topGroup == NoGroup)
                    savedGroups.Add(Identify(group));
                AddSnapshots(group, topGroup == NoGroup ? savedGroups.Count - 1 : topGroup, savedGroups, snapshots);
            }
        }

        private static void Restore(
            DocumentClashTests testsData, ClashTest test, IList<ResultSnapshot> snapshots, IReadOnlyList<ClashRerunGroupIdentity> savedGroups)
        {
            if (test == null || snapshots == null || snapshots.Count == 0)
                return;

            var byPair = snapshots
                .GroupBy(snapshot => snapshot.PairKey ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);
            var matchedSnapshots = new List<MatchedResult>();
            var maxDistance = Math.Max(1e-9, SectionBoxHelper.MmToDocUnits(MatchToleranceMm));
            foreach (var pair in PlacedResults(test).GroupBy(placed => BuildPairKey(placed.Result), StringComparer.OrdinalIgnoreCase))
            {
                List<ResultSnapshot> candidates;
                if (!byPair.TryGetValue(pair.Key, out candidates))
                    continue;
                var results = pair.ToList();
                var olds = candidates.Select(snapshot => snapshot.X.HasValue && snapshot.Y.HasValue && snapshot.Z.HasValue
                    ? (RerunPoint?)new RerunPoint(snapshot.X.Value, snapshot.Y.Value, snapshot.Z.Value) : null).ToList();
                var news = results.Select(placed => placed.Result.Center == null ? (RerunPoint?)null
                    : new RerunPoint(placed.Result.Center.X, placed.Result.Center.Y, placed.Result.Center.Z)).ToList();
                var matches = ClashRerunResultMatcher.Match(olds, news, maxDistance);
                for (var i = 0; i < matches.Length; i++)
                {
                    if (matches[i] < 0)
                        continue;
                    results[i].Snapshot = candidates[matches[i]];
                    matchedSnapshots.Add(results[i]);
                }
            }
            var savedComments = new Lazy<HashSet<ClashRerunCommentKey>>(() => new HashSet<ClashRerunCommentKey>(
                snapshots.Where(snapshot => snapshot.Comments != null).SelectMany(snapshot => snapshot.Comments).Select(CommentKey)));
            foreach (var match in matchedSnapshots)
            {
                var result = match.Result;
                var snapshot = match.Snapshot;
                if (ClashRerunPreservationRules.ShouldRestoreStatus(snapshot.Status.ToString(), result.Status.ToString()))
                    ClashWorkflowService.EditStatus(testsData, result, snapshot.Status);
                if (!string.IsNullOrWhiteSpace(snapshot.AssignedTo))
                    ClashWorkflowService.EditAssignedTo(testsData, result, snapshot.AssignedTo);
                if (snapshot.Comments != null && snapshot.Comments.Count > 0)
                    testsData.TestsEditResultComments(result, WithCommentsOfTheRun(snapshot.Comments, result.Comments, savedComments));
            }

            RestoreGroups(testsData, test, savedGroups, matchedSnapshots);
        }

        // The saved comments matter more than the note of the run: when it cannot be read, they return alone.
        private static CommentCollection WithCommentsOfTheRun(
            CommentCollection saved, CommentCollection current, Lazy<HashSet<ClashRerunCommentKey>> savedInTest)
        {
            var comments = new CommentCollection(saved);
            if (current == null)
                return comments;
            try
            {
                foreach (var added in ClashRerunPreservationRules.CommentsAddedByRun(current, savedInTest.Value, CommentKey))
                    comments.Add(new Comment(added));
                return comments;
            }
            catch (Exception ex)
            {
                Logger.Warn("Comments added by the clash run were not kept: " + ex.Message, "ClashMcp");
                return new CommentCollection(saved);
            }
        }

        // Author is a string up to 2026 and an Assignee in 2027.
        private static ClashRerunCommentKey CommentKey(Comment comment) =>
            new ClashRerunCommentKey(comment.Body, ReadAssignee(comment.Author), comment.CreationDate);

        // Navisworks normally keeps a rerun result in its group; only results that left it are put back.
        private static void RestoreGroups(
            DocumentClashTests testsData, ClashTest test, IReadOnlyList<ClashRerunGroupIdentity> savedGroups,
            IEnumerable<MatchedResult> matchedSnapshots)
        {
            var moves = matchedSnapshots.Where(match => match.Snapshot.TopGroup != NoGroup)
                .Select(match => Tuple.Create(match.Result, new ClashRerunPlacement(match.Snapshot.TopGroup, match.CurrentGroup))).ToList();
            var index = new ClashRerunGroupIndex(savedGroups, TopGroups(test).Select(Identify).ToList(), moves.Select(move => move.Item2));
            var existing = new Dictionary<int, List<ClashResult>>();
            var missing = new Dictionary<int, List<ClashResult>>();
            foreach (var move in moves)
            {
                var saved = move.Item2.Saved;
                var target = index.Find(saved);
                if (target >= 0 && target != move.Item2.Current)
                    AddTo(existing, target, move.Item1);
                else if (target < 0 && !string.IsNullOrWhiteSpace(savedGroups[saved].Name))
                    AddTo(missing, saved, move.Item1);
            }

            // Moving results does not reorder the groups, so the index stays valid; the wrapper is read afresh.
            foreach (var entry in existing)
                ClashGroupMutationService.MoveIntoGroup(testsData, test, TopGroups(test)[entry.Key], entry.Value);
            // One new group per saved group, so two lost groups with the same name stay two.
            foreach (var entry in missing)
            {
                var group = ClashGroupMutationService.CreateGroup(testsData, test, savedGroups[entry.Key].Name);
                ClashGroupMutationService.MoveIntoGroup(testsData, test, group, entry.Value);
            }
        }

        private static void AddTo<TKey>(IDictionary<TKey, List<ClashResult>> map, TKey key, ClashResult result)
        {
            List<ClashResult> results;
            if (!map.TryGetValue(key, out results))
                map.Add(key, results = new List<ClashResult>());
            results.Add(result);
        }

        // Results may have no GUID, so each one's group is noted while walking the test, not looked up later.
        private static IEnumerable<MatchedResult> PlacedResults(ClashTest test)
        {
            var group = NoGroup;
            foreach (SavedItem child in test.Children)
            {
                var result = child as ClashResult;
                if (result != null)
                    yield return new MatchedResult { Result = result, CurrentGroup = NoGroup };
                var resultGroup = child as ClashResultGroup;
                if (resultGroup == null)
                    continue;
                group++;
                foreach (var nested in ClashWorkflowService.EnumerateResults(resultGroup))
                    yield return new MatchedResult { Result = nested, CurrentGroup = group };
            }
        }

        private static List<ClashResultGroup> TopGroups(ClashTest test) => test.Children.OfType<ClashResultGroup>().ToList();

        private static ClashRerunGroupIdentity Identify(SavedItem group) =>
            new ClashRerunGroupIdentity(SafeGuid(group), SafeName(group));

        private static string BuildPairKey(ClashResult result)
        {
            if (result == null)
                return string.Empty;
            return BuildModelItemIdentity(result.Item1) + "||" + BuildModelItemIdentity(result.Item2);
        }

        private static int _modelItemIdentityFailureLogged;

        private static string BuildModelItemIdentity(ModelItem item)
        {
            if (item == null)
                return "null";
            foreach (var propertyName in new[] { "InstanceGuid", "Guid", "InstanceId", "Id" })
            {
                try
                {
                    var property = item.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
                    var value = property == null ? null : property.GetValue(item, null);
                    var text = Convert.ToString(value, CultureInfo.InvariantCulture);
                    if (!string.IsNullOrWhiteSpace(text) && text != "0" && text != Guid.Empty.ToString("D"))
                        return propertyName + ":" + text.Trim();
                }
                catch (Exception ex)
                {
                    // Log only the first failure per process; later failures are not logged.
                    if (Interlocked.Exchange(ref _modelItemIdentityFailureLogged, 1) == 0)
                        Logger.Warn("Could not read clash model item identity property: " + ex.Message, "ClashMcp");
                }
            }

            var segments = new List<string>();
            var current = item;
            while (current != null)
            {
                var name = SafeModelItemName(current);
                if (!string.IsNullOrWhiteSpace(name))
                    segments.Add(name);
                try { current = current.Parent; }
                catch { current = null; }
            }
            segments.Reverse();
            return "path:" + string.Join("/", segments);
        }

        private static ClashTest ResolveTest(DocumentClashTests testsData, Guid guid, string name)
        {
            if (testsData == null || testsData.Value == null || testsData.Value.TestsRoot == null)
                return null;
            return EnumerateTests(testsData.Value.TestsRoot).FirstOrDefault(test => guid != Guid.Empty && SafeGuid(test) == guid)
                ?? EnumerateTests(testsData.Value.TestsRoot).FirstOrDefault(test => string.Equals(SafeName(test), name, StringComparison.OrdinalIgnoreCase));
        }

        private static IEnumerable<ClashTest> EnumerateTests(GroupItem parent)
        {
            if (parent == null || parent.Children == null)
                yield break;
            foreach (SavedItem child in parent.Children)
            {
                var test = child as ClashTest;
                if (test != null)
                {
                    yield return test;
                    continue;
                }
                var group = child as GroupItem;
                if (group == null)
                    continue;
                foreach (var nested in EnumerateTests(group))
                    yield return nested;
            }
        }

        private static string ReadAssignee(object assignee)
        {
            if (assignee == null)
                return string.Empty;
            var text = assignee as string;
            if (text != null)
                return text;
            try
            {
                var property = assignee.GetType().GetProperty("DisplayName", BindingFlags.Public | BindingFlags.Instance);
                return Convert.ToString(property == null ? assignee : property.GetValue(assignee, null), CultureInfo.InvariantCulture) ?? string.Empty;
            }
            catch { return string.Empty; }
        }

        private static string SafeName(SavedItem item)
        {
            try { return item == null ? string.Empty : item.DisplayName ?? string.Empty; }
            catch { return string.Empty; }
        }

        private static string SafeModelItemName(ModelItem item)
        {
            try { return item == null ? string.Empty : item.DisplayName ?? string.Empty; }
            catch { return string.Empty; }
        }

        private static Guid SafeGuid(SavedItem item)
        {
            try { return item == null ? Guid.Empty : item.Guid; }
            catch { return Guid.Empty; }
        }

        private sealed class MatchedResult
        {
            public ClashResult Result;
            public int CurrentGroup;
            public ResultSnapshot Snapshot;
        }

        private sealed class ResultSnapshot
        {
            public string PairKey;
            public double? X;
            public double? Y;
            public double? Z;
            public ClashResultStatus Status;
            public string AssignedTo;
            public CommentCollection Comments;
            public int TopGroup;
        }
    }
}
