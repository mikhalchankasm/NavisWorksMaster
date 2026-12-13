using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Session;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    internal sealed partial class SearchService
    {
        /// <summary>
        /// Resolves exactly one model item the way list_item_children resolves its parent:
        /// a match handle, or an exact path traversed segment by segment without a full scan.
        /// </summary>
        public ModelItem ResolveSingleItem(Document document, string matchHandle, string path, MatchSessionStore sessionStore)
        {
            return ResolveListChildrenParent(document, new ListItemChildrenRequest
            {
                ParentMatchHandle = matchHandle,
                ParentPath = path,
                Comparison = FindItemsComparisons.Equal,
            }, sessionStore);
        }

        internal List<ModelItem> ResolveExactPathCandidates(Document document, string path)
        {
            return ResolveListChildrenParentsByPath(document, path);
        }

        /// <summary>The printed path list_item_children reports for an item.</summary>
        public static string PrintItemPath(ModelItem item)
        {
            return BuildItemPath(item);
        }

        private ModelItem ResolveListChildrenParent(Document document, ListItemChildrenRequest request, MatchSessionStore sessionStore)
        {
            var parentMatchHandle = (request.ParentMatchHandle ?? string.Empty).Trim();
            if (!string.IsNullOrWhiteSpace(parentMatchHandle))
                return ResolveListChildrenParentByHandle(parentMatchHandle, sessionStore);

            return ResolveListChildrenParentWithoutHandle(document, request);
        }

        private static ModelItem ResolveListChildrenParentByHandle(string parentMatchHandle, MatchSessionStore sessionStore)
        {
            if (sessionStore == null)
                throw new ArgumentNullException(nameof(sessionStore));

            IList<ModelItem> items;
            string reason;
            if (!sessionStore.TryGet(parentMatchHandle, out items, out reason) || items == null || items.Count == 0)
            {
                if (string.IsNullOrEmpty(reason))
                    reason = "This match handle contains no items.";
                throw new AgentCommandException(ErrorCodes.StaleMatchReference,
                    "parentMatchHandle is stale or was not found. " + reason + " Re-run find_items/list_item_children and retry.");
            }

            // Group by item identity, not by the display-name path: a handle can
            // legitimately hold two distinct siblings that share a name, and that
            // is an ambiguous parent rather than one parent.
            var distinct = items
                .Where(item => item != null)
                .Distinct()
                .ToList();
            if (distinct.Count != 1)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "parentMatchHandle must resolve to exactly one parent item; it resolved to " + distinct.Count.ToString(CultureInfo.InvariantCulture) + ".");

            return distinct[0];
        }

        private ModelItem ResolveListChildrenParentWithoutHandle(Document document, ListItemChildrenRequest request)
        {
            var parentPath = (request.ParentPath ?? string.Empty).Trim();
            var parentName = (request.ParentName ?? string.Empty).Trim();
            var sourceFile = (request.SourceFile ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(parentPath) && string.IsNullOrWhiteSpace(parentName) && string.IsNullOrWhiteSpace(sourceFile))
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "parentPath, parentName, or sourceFile is required.");

            var comparison = NormalizeComparison(request.Comparison);
            if (!string.Equals(comparison, FindItemsComparisons.Equal, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(comparison, FindItemsComparisons.Contains, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(comparison, FindItemsComparisons.Wildcard, StringComparison.OrdinalIgnoreCase))
            {
                throw new AgentCommandException(ErrorCodes.SchemaViolation, "comparison must be equals, contains, or wildcard.");
            }

            List<ModelItem> matches;
            if (!string.IsNullOrWhiteSpace(parentPath))
            {
                if (!string.Equals(comparison, FindItemsComparisons.Equal, StringComparison.OrdinalIgnoreCase))
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "list_item_children parentPath uses fast exact path traversal only. Use comparison=equals, or find the parent with find_items and pass parentMatchHandle.");

                matches = ResolveListChildrenParentsByPath(document, parentPath);
            }
            else
            {
                matches = ResolveListChildrenParentsFromRootIndex(document, parentName, sourceFile, comparison);
            }

            var pathHint = string.IsNullOrWhiteSpace(parentPath) ? string.Empty : " " + FindItemsPathSegments.SlashPathHint;
            if (matches.Count == 0)
                throw new AgentCommandException(ErrorCodes.CommandFailed, "Parent item was not found by fast path. For nested/ambiguous nodes, first call find_items and pass parentMatchHandle." + pathHint);

            if (matches.Count > 1)
            {
                var paths = matches.Take(10).Select(BuildItemPath).ToList();
                var preview = string.Join("; ", paths.ToArray());

                // When the matches print the same text, a more specific parentPath
                // cannot exist and a handle will not help either: find_items returns
                // such siblings in one handle, and a handle holding two items is
                // refused as an ambiguous parent. Saying "be more specific" there
                // would send the caller somewhere that cannot work.
                var everyPathIsTheSame = paths.Count > 1 &&
                    paths.All(path => string.Equals(path, paths[0], StringComparison.OrdinalIgnoreCase));
                if (everyPathIsTheSame)
                {
                    throw new AgentCommandException(
                        ErrorCodes.CommandFailed,
                        "The path " + paths[0] + " addresses " + matches.Count.ToString(CultureInfo.InvariantCulture) +
                        " distinct nodes that print identically, so it does not identify one parent. A more specific " +
                        "parentPath does not exist for these nodes and a match handle holds them together. List the " +
                        "children of a node above them and work down by index, or scope a find_items search under the " +
                        "one you want." + pathHint);
                }

                throw new AgentCommandException(ErrorCodes.CommandFailed, "More than one parent item matched. Use a more specific parentPath or pass parentMatchHandle from find_items. Matches: " + preview + pathHint);
            }

            return matches[0];
        }

        private static List<ModelItem> ResolveListChildrenParentsByPath(Document document, string parentPath)
        {
            var result = new List<ModelItem>();
            if (document == null || document.Models == null)
                return result;

            var printed = (parentPath ?? string.Empty).Trim();
            if (printed.Length == 0)
                return result;

            // A path containing the printed separator is resolved against the tree
            // one node at a time, because a DisplayName may itself contain " / " and
            // splitting up front would guess the boundaries wrong. A path without it
            // is a caller-authored slash path and keeps the old segment behaviour.
            var segments = printed.IndexOf(FindItemsPathSegments.Separator, StringComparison.Ordinal) >= 0
                ? null
                : FindItemsPathSegments.SplitSlashPath(printed).ToList();
            if (segments != null && segments.Count == 0)
                return result;

            var seen = new HashSet<ModelItem>();
            var slashMatches = new List<KeyValuePair<ModelItem, PathSegmentMatch>>();
            var budget = new[] { MaxPrintedPathNodesVisited };
            foreach (Model model in document.Models)
            {
                if (model == null || model.RootItem == null)
                    continue;

                ResolveFrom(result, seen, model.RootItem, printed, segments, budget, slashMatches);
                foreach (ModelItem child in model.RootItem.Children)
                    ResolveFrom(result, seen, child, printed, segments, budget, slashMatches);
            }

            return segments == null ? result : FindItemsPathSegments.KeepBestMatches(slashMatches).Distinct().ToList();
        }

        private List<ModelItem> ResolveListChildrenParentsFromRootIndex(Document document, string parentName, string sourceFile, string comparison)
        {
            var result = new List<ModelItem>();
            if (document == null)
                return result;

            var index = GetRootSearchIndex(document);
            var seen = new HashSet<ModelItem>();
            foreach (var candidate in index.Candidates)
            {
                if (candidate == null || candidate.Item == null)
                    continue;

                var matched = false;
                if (!string.IsNullOrWhiteSpace(parentName))
                    matched = RootCandidateMatches(candidate, parentName, comparison);
                if (!matched && !string.IsNullOrWhiteSpace(sourceFile))
                    matched = RootCandidateMatches(candidate, sourceFile, comparison);
                if (matched)
                    AddResolvedPathCandidate(result, seen, candidate.Item);
            }

            return result;
        }

        /// <summary>
        /// Upper bound on nodes examined while resolving one printed path across every
        /// root. The walk is anchored -- a child is entered only when one of its names
        /// is a prefix of what is left of the path -- so in practice it visits a
        /// handful. The bound exists because collecting every resolution no longer
        /// stops at the first success, and a pathological path should fail rather than
        /// crawl through the model.
        ///
        /// Exhausting it raises an error rather than returning what was collected. It
        /// is shared by `list_item_children` with `parentPath` and by `find_items` with
        /// `scope=under_named_node`, both of which refuse more than one match, so a
        /// silent truncation would let either accept a single match that only looks
        /// unique because the walk stopped early.
        /// </summary>
        private const int MaxPrintedPathNodesVisited = 20000;

        private static void ResolveFrom(
            ICollection<ModelItem> result,
            ISet<ModelItem> seen,
            ModelItem start,
            string printedPath,
            IList<string> segments,
            int[] budget,
            ICollection<KeyValuePair<ModelItem, PathSegmentMatch>> slashMatches)
        {
            if (segments == null)
            {
                CollectPrintedPathResolutions(result, seen, start, printedPath, budget);
                return;
            }

            // The caller-authored slash path keeps its first-match behaviour. Its
            // segments were chosen by the caller rather than printed by a tool, so it
            // does not carry the same "this text was printed for exactly one node"
            // promise that the ambiguity check exists to protect.
            PathSegmentMatch grade;
            var resolved = TryResolveChildPath(start, segments, 0, out grade);
            if (resolved != null)
                slashMatches.Add(new KeyValuePair<ModelItem, PathSegmentMatch>(resolved, grade));
        }

        /// <summary>
        /// Collects every node a printed path can legitimately address, consuming one
        /// node at a time so a node whose own name contains the separator resolves
        /// instead of being split in two.
        ///
        /// It used to return the first success. An external review pointed out what
        /// that costs: when a parent holds both a node named `Supply / Return` and a
        /// node `Supply` whose child is `Return`, `BuildItemPath` prints the same text
        /// for two different nodes, so the path resolved according to model child
        /// order. A path printed for one node then silently answered about the other,
        /// which is the failure the printed-path work exists to prevent, not a corner
        /// of it.
        ///
        /// The ambiguity check lives in ResolveListChildrenParentWithoutHandle, which
        /// already refuses more than one match. This only has to stop hiding the
        /// second one. That check depends on the candidate set being keyed by item
        /// identity rather than by path -- two nodes in this situation have
        /// byte-identical paths -- so AddResolvedPathCandidate's identity keying is
        /// load-bearing here, not a tidy-up.
        /// </summary>
        private static void CollectPrintedPathResolutions(
            ICollection<ModelItem> result,
            ISet<ModelItem> seen,
            ModelItem start,
            string remainingPath,
            int[] budget)
        {
            if (result == null || start == null || string.IsNullOrEmpty(remainingPath))
                return;

            if (budget != null)
            {
                if (budget[0] <= 0)
                {
                    // Never return a partial result. An external review found that
                    // stopping quietly recreates the defect this method exists to
                    // prevent: if one matching node was collected before the cutoff
                    // and an identically addressed node lies after it, the caller
                    // sees exactly one match, accepts it, and answers about a node
                    // the path does not uniquely name. A refusal is recoverable; a
                    // confident wrong node is not.
                    throw new AgentCommandException(
                        ErrorCodes.CommandFailed,
                        "Resolving this path examined more than " +
                        MaxPrintedPathNodesVisited.ToString(CultureInfo.InvariantCulture) +
                        " nodes without finishing, so the result cannot be known to be complete or unique. " +
                        "Pass a match handle from find_items, or address a node closer to the one you want.");
                }

                budget[0]--;
            }

            foreach (var rest in FindItemsPathSegments.Continuations(ItemPathCandidateNames(start), remainingPath))
            {
                if (rest.Length == 0)
                {
                    AddResolvedPathCandidate(result, seen, start);
                    continue;
                }

                foreach (ModelItem child in start.Children)
                    CollectPrintedPathResolutions(result, seen, child, rest, budget);
            }
        }

        /// <summary>
        /// Every name a path segment may legitimately address for this item. Kept in
        /// step with ItemNameMatchesSegment, which the segment path still uses.
        /// </summary>
        private static IEnumerable<string> ItemPathCandidateNames(ModelItem item)
        {
            if (item == null)
                yield break;

            var sourceFile = TryGetSourceFile(item);
            yield return item.DisplayName;
            yield return item.ClassDisplayName;
            yield return sourceFile;
            yield return GetRootCandidateFileName(item.DisplayName, sourceFile);
        }

        private static ModelItem TryResolveChildPath(ModelItem start, IList<string> segments, int segmentIndex, out PathSegmentMatch grade)
        {
            grade = PathSegmentMatch.None;
            if (start == null || segments == null || segmentIndex >= segments.Count)
                return null;
            var segmentGrade = ItemNameMatchesSegment(start, segments[segmentIndex]);
            if (segmentGrade == PathSegmentMatch.None)
                return null;
            if (segmentIndex == segments.Count - 1)
            {
                grade = segmentGrade;
                return start;
            }

            // Every child that resolves is weighed before one is chosen: siblings `/Pipes`
            // and `Pipes` both answer the segment `Pipes`, and stopping at the first would
            // let the slash-stripped reading hide the exact name (review of #358). Among
            // equal grades the first still wins, as the slash path always did.
            var candidates = new List<KeyValuePair<ModelItem, PathSegmentMatch>>();
            foreach (ModelItem child in start.Children)
            {
                PathSegmentMatch childGrade;
                var resolved = TryResolveChildPath(child, segments, segmentIndex + 1, out childGrade);
                if (resolved == null)
                    continue;

                var combined = FindItemsPathSegments.CombineSegments(new[] { segmentGrade, childGrade });
                candidates.Add(new KeyValuePair<ModelItem, PathSegmentMatch>(resolved, combined));
                // Nothing below this node can beat its own grade, and ties keep the first.
                if (combined == segmentGrade)
                    break;
            }

            var best = FindItemsPathSegments.KeepBestMatches(candidates).FirstOrDefault();
            if (best == null)
                return null;

            grade = candidates.First(candidate => ReferenceEquals(candidate.Key, best)).Value;
            return best;
        }

        private static PathSegmentMatch ItemNameMatchesSegment(ModelItem item, string segment)
        {
            if (item == null || string.IsNullOrWhiteSpace(segment))
                return PathSegmentMatch.None;

            var sourceFile = TryGetSourceFile(item);
            return FindItemsPathSegments.MatchSegment(segment, item.DisplayName, item.ClassDisplayName,
                sourceFile, GetRootCandidateFileName(item.DisplayName, sourceFile));
        }

        // Dedup by item identity. ResolveListChildrenParent already reports more
        // than one match as an error, so a path key did not merge two same-named
        // roots into one answer -- it picked one of them and hid the ambiguity,
        // while the parentMatchHandle path, which keys on Distinct(), reported it.
        private static void AddResolvedPathCandidate(ICollection<ModelItem> result, ISet<ModelItem> seen, ModelItem item)
        {
            if (result == null || item == null)
                return;

            if (seen != null && !seen.Add(item))
                return;

            result.Add(item);
        }

        private static string NormalizeRootNameComparison(string comparison)
        {
            var normalized = NormalizeComparison(comparison);
            if (string.Equals(normalized, FindItemsComparisons.Equal, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normalized, FindItemsComparisons.Contains, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normalized, FindItemsComparisons.Wildcard, StringComparison.OrdinalIgnoreCase))
                return normalized;

            throw new AgentCommandException(
                ErrorCodes.SchemaViolation,
                "find_root_items_by_name supports only equals, contains, and wildcard comparisons.");
        }

        private static int GetNextSearchDeadlineMilliseconds(int requestTimeoutMs)
        {
            if (requestTimeoutMs <= 0)
                return 0;

            var deadline = requestTimeoutMs - RequestTimeoutSafetyMarginMilliseconds;
            return deadline < 1 ? 1 : deadline;
        }

        private static void EnsureCanStartNextSearch(Stopwatch requestStarted, int nextSearchDeadlineMs)
        {
            if (requestStarted == null || nextSearchDeadlineMs <= 0)
                return;

            if (requestStarted.ElapsedMilliseconds < nextSearchDeadlineMs)
                return;

            throw new AgentCommandException(
                ErrorCodes.RequestTimeout,
                "The find_items request is close to its timeout. Run exactly one search/query per find_items call.");
        }

        private RootSearchIndex GetRootSearchIndex(Document document)
        {
            var cacheKey = GetRootSearchCacheKey(document);
            lock (_rootSearchIndexLock)
            {
                if (_rootSearchIndex != null && string.Equals(_rootSearchIndex.CacheKey, cacheKey, StringComparison.Ordinal))
                    return _rootSearchIndex;

                _rootSearchIndex = BuildRootSearchIndex(document, cacheKey);
                return _rootSearchIndex;
            }
        }

        private static RootSearchIndex BuildRootSearchIndex(Document document, string cacheKey)
        {
            var result = new List<RootSearchCandidate>();
            if (document == null || document.Models == null)
                return new RootSearchIndex(cacheKey, 0, result);

            // Dedup by item identity, not by the display-name path. Two appended
            // files that share a display name produce the same path, so a path key
            // drops the second root from the index that every root tool reads.
            var seenItems = new HashSet<ModelItem>();
            var modelCount = 0;

            foreach (Model model in document.Models)
            {
                modelCount++;
                if (model == null || model.RootItem == null)
                    continue;

                AddRootSearchCandidate(result, model.RootItem, 0, seenItems);
                foreach (ModelItem child in model.RootItem.Children)
                    AddRootSearchCandidate(result, child, 1, seenItems);
            }

            return new RootSearchIndex(cacheKey, modelCount, result);
        }

        private static string GetRootSearchCacheKey(Document document)
        {
            if (document == null)
                return "<null>";

            var fileName = document.FileName ?? string.Empty;
            var modelCount = 0;
            var modelFingerprint = 17;

            if (document.Models != null)
            {
                foreach (Model model in document.Models)
                {
                    modelCount++;
                    modelFingerprint = unchecked((modelFingerprint * 31) + (model == null ? 0 : model.GetHashCode()));
                    modelFingerprint = unchecked((modelFingerprint * 31) + (model != null && model.RootItem != null ? model.RootItem.GetHashCode() : 0));
                }
            }

            return fileName + "|" +
                   modelCount.ToString(CultureInfo.InvariantCulture) + "|" +
                   modelFingerprint.ToString(CultureInfo.InvariantCulture);
        }

        private static void AddRootSearchCandidate(
            ICollection<RootSearchCandidate> candidates,
            ModelItem item,
            int depth,
            ISet<ModelItem> seenItems)
        {
            if (candidates == null || item == null)
                return;

            if (seenItems != null && !seenItems.Add(item))
                return;

            var path = BuildItemPath(item);
            var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sourceFile = TryGetSourceFile(item);
            var displayName = item.DisplayName ?? string.Empty;
            AddRootAlias(aliases, displayName);
            AddRootAlias(aliases, sourceFile);

            foreach (var alias in aliases.ToList())
                AddRootAlias(aliases, GetModelContentFileName(alias));

            var hasModel = false;
            try
            {
                hasModel = item.HasModel;
            }
            catch (Exception ex)
            {
                Logger.Warn("RootSearchCandidate HasModel probe failed: " + ex.Message, "SearchService");
            }

            var isModelFile = RootSearchFilterRules.IsModelFileCandidate(depth, displayName, sourceFile, hasModel);
            candidates.Add(new RootSearchCandidate(
                item,
                displayName,
                sourceFile ?? string.Empty,
                GetRootCandidateFileName(displayName, sourceFile),
                path,
                depth,
                isModelFile,
                aliases.OrderBy(alias => alias, StringComparer.OrdinalIgnoreCase).ToList()));
        }

        private static bool RootCandidateMatches(RootSearchCandidate candidate, string query, string comparison)
        {
            if (candidate == null || candidate.Aliases == null || string.IsNullOrWhiteSpace(query))
                return false;

            foreach (var alias in candidate.Aliases)
            {
                if (string.IsNullOrWhiteSpace(alias))
                    continue;

                if (string.Equals(comparison, FindItemsComparisons.Equal, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(alias, query, StringComparison.OrdinalIgnoreCase))
                    return true;

                if (string.Equals(comparison, FindItemsComparisons.Contains, StringComparison.OrdinalIgnoreCase) &&
                    alias.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;

                if (string.Equals(comparison, FindItemsComparisons.Wildcard, StringComparison.OrdinalIgnoreCase) &&
                    WildcardMatches(alias, query))
                    return true;
            }

            return false;
        }

        private static void AddRootAlias(ICollection<string> aliases, string value)
        {
            if (aliases == null || string.IsNullOrWhiteSpace(value))
                return;

            aliases.Add(value.Trim());
        }

        private static string GetRootCandidateFileName(string displayName, string sourceFile)
        {
            if (!string.IsNullOrWhiteSpace(sourceFile))
                return GetModelContentFileName(sourceFile);

            if (string.IsNullOrWhiteSpace(displayName))
                return string.Empty;

            var trimmed = displayName.Trim();
            return trimmed.EndsWith(".rvm", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.EndsWith(".nwd", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.EndsWith(".nwf", StringComparison.OrdinalIgnoreCase)
                ? trimmed
                : string.Empty;
        }

        private static string GetModelContentFileName(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            var trimmed = value.Trim();
            var lastSeparator = trimmed.LastIndexOfAny(new[] { '\\', '/' });
            return lastSeparator >= 0 && lastSeparator + 1 < trimmed.Length
                ? trimmed.Substring(lastSeparator + 1)
                : trimmed;
        }

        private static RootItemInfo ToRootItemInfo(RootSearchCandidate candidate, bool includeAliases)
        {
            var childCount = 0;
            var hasGeometry = false;
            if (candidate != null && candidate.Item != null)
            {
                try
                {
                    if (candidate.Item.Children != null)
                        childCount = candidate.Item.Children.Count();
                    hasGeometry = candidate.Item.HasGeometry;
                }
                catch (Exception ex)
                {
                    Logger.Warn("RootItemInfo child/geometry probe failed: " + ex.Message, "SearchService");
                }
            }

            return new RootItemInfo
            {
                DisplayName = candidate == null ? string.Empty : candidate.DisplayName,
                SourceFile = candidate == null ? string.Empty : candidate.SourceFile,
                FileName = candidate == null ? string.Empty : candidate.FileName,
                Path = candidate == null ? string.Empty : candidate.Path,
                Depth = candidate == null ? 0 : candidate.Depth,
                IsModelFile = candidate != null && candidate.IsModelFile,
                ChildCount = childCount,
                IsEmpty = childCount == 0 && !hasGeometry,
                Aliases = includeAliases && candidate != null
                    ? candidate.Aliases.ToList()
                    : new List<string>(),
            };
        }

        private static string GetDocumentTitle(Document document)
        {
            if (document == null || string.IsNullOrWhiteSpace(document.FileName))
                return string.Empty;

            return Path.GetFileName(document.FileName);
        }

        private static string TryGetSourceFile(ModelItem item)
        {
            var current = item;
            while (current != null)
            {
                var sourceFileProperty = NativePropertyLookup.FindSourceFileProperty(current);
                if (sourceFileProperty != null)
                    return GetPropertyDisplayValue(sourceFileProperty);

                current = current.Parent;
            }

            return string.Empty;
        }

        private static string BuildItemPath(ModelItem item)
        {
            if (item == null)
                return string.Empty;

            var stack = new Stack<string>();
            var current = item;

            while (current != null)
            {
                stack.Push(string.IsNullOrWhiteSpace(current.DisplayName)
                    ? current.ClassDisplayName
                    : current.DisplayName);
                current = current.Parent;
            }

            return string.Join(" / ", stack.ToArray());
        }

        private static string GetCachedPath(ModelItem item, IDictionary<ModelItem, string> pathCache)
        {
            string path;
            if (pathCache.TryGetValue(item, out path))
                return path;

            path = BuildItemPath(item);
            pathCache[item] = path;
            return path;
        }
    }
}
