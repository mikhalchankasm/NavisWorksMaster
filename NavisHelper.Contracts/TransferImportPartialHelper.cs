using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public sealed class DeferredScopeResolutionEntry<TSet> where TSet : class
    {
        public TSet TargetSet { get; set; } public TSet PreviousCopy { get; set; }
        public string FullPath { get; set; } public string SourceRelPath { get; set; }
        public List<string> ScopePaths { get; set; } = new List<string>();
        public bool Overwritten { get; set; } public int CommentsAdded { get; set; }
    }
    public static class TransferImportPartialHelper
    {
        public const string StopReasonCancelled = "cancelled"; public const string StopReasonTimeout = "timeout";
        public static bool HasSelectionSetMutations(SelectionSetsSnapshotImportResponse r) => r != null && (r.CreatedFolderCount > 0 ||
            r.CreatedSearchSetCount > 0 || r.CreatedSelectionSetCount > 0 || r.OverwrittenSetCount > 0);
        public static bool HasViewpointMutations(SavedViewpointsSnapshotImportResponse r) => r != null && (r.CreatedFolderCount > 0 ||
            r.CreatedViewpointCount > 0 || r.OverwrittenViewpointCount > 0);
        public static string ClassifyErrorCode(string errorCode) => string.Equals(errorCode, ErrorCodes.OperationCancelled,
            StringComparison.Ordinal) ? StopReasonCancelled : string.Equals(errorCode, ErrorCodes.RequestTimeout,
            StringComparison.Ordinal) ? StopReasonTimeout : null;
        public static bool ShouldDeferScopeReference(string normPath, ISet<string> deferredSourcePaths, ISet<string> packageSetPaths, IDictionary<string,
            string> transferredSetPaths) => !string.IsNullOrEmpty(normPath) && ((deferredSourcePaths != null && deferredSourcePaths.Contains(normPath)) ||
            (packageSetPaths != null && packageSetPaths.Contains(normPath) && (transferredSetPaths == null || !transferredSetPaths.ContainsKey(normPath))));

        public static void ResolveDeferredScopes<TSet>(
            IList<DeferredScopeResolutionEntry<TSet>> entries, ISet<string> packageSetPaths, bool stoppedEarly,
            Func<string, TSet> resolveByNormalizedPath, Func<DeferredScopeResolutionEntry<TSet>, List<TSet>, bool> applyScope,
            Func<DeferredScopeResolutionEntry<TSet>, string, bool> rollbackEntry, Action<string> addWarning) where TSet : class
        {
            if (entries == null || entries.Count == 0) return;
            var active = entries.Where(e => e != null).ToList();
            var invalidated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rolledBackEntries = new HashSet<DeferredScopeResolutionEntry<TSet>>();
            Dictionary<string, List<DeferredScopeResolutionEntry<TSet>>> dependents = null;
            void CascadeRollback(DeferredScopeResolutionEntry<TSet> root, string rootReason)
            {
                if (dependents == null)
                {
                    dependents = new Dictionary<string, List<DeferredScopeResolutionEntry<TSet>>>(StringComparer.OrdinalIgnoreCase);
                    foreach (var e in active) foreach (var raw in e.ScopePaths ??
                        new List<string>()) { var norm = SavedViewpointTransferHelper.NormalizeRelativePath(raw);
                    if (string.IsNullOrEmpty(norm)) continue;
                    if (!dependents.TryGetValue(norm, out var list)) dependents[norm] = list = new List<DeferredScopeResolutionEntry<TSet>>();
                    list.Add(e);
                    }
                }
                var q = new Queue<Tuple<DeferredScopeResolutionEntry<TSet>, string>>();
                if (rolledBackEntries.Add(root)) q.Enqueue(Tuple.Create(root, rootReason));
                while (q.Count > 0)
                {
                    var cur = q.Dequeue();
                    var reverted = rollbackEntry(cur.Item1, cur.Item2);
                    var key = cur.Item1.SourceRelPath;
                    if (string.IsNullOrEmpty(key) || !invalidated.Add(key) || !dependents.TryGetValue(key, out var deps)) continue;
                    var depStatus = reverted ? "was rolled back" : "could not be finalized";
                    foreach (var dep in deps) if (rolledBackEntries.Add(dep)) q.Enqueue(Tuple.Create(dep,
                        "Search Set '" + dep.FullPath + "' was rolled back because scope reference '" + key + "' " + depStatus + "."));
                }
            }
            if (stoppedEarly)
            {
                var lookupCache = new Dictionary<string, TSet>(StringComparer.OrdinalIgnoreCase);
                TSet CachedResolve(string norm) => lookupCache.TryGetValue(norm, out var v) ? v : (lookupCache[norm] = resolveByNormalizedPath(norm));
                foreach (var entry in active)
                {
                    if (rolledBackEntries.Contains(entry)) continue;
                    var missing = ResolvePaths(entry, packageSetPaths, invalidated, CachedResolve, out var sources, out var missingPkg);
                    if (sources.Count == 0 || missingPkg) CascadeRollback(entry,
                        "Search Set '" + entry.FullPath + "' was rolled back because transfer stopped before scope reference(s) [" + string.Join(", ",
                        missing) + "] were available.");
                }
            }
            foreach (var entry in OrderDependenciesFirst(active.Where(e => !rolledBackEntries.Contains(e)).ToList()))
            {
                if (rolledBackEntries.Contains(entry)) continue;
                var missing = ResolvePaths(entry, packageSetPaths, invalidated, resolveByNormalizedPath, out var sources, out var missingPkg);
                if (stoppedEarly && (sources.Count == 0 || missingPkg))
                {
                    CascadeRollback(entry, "Search Set '" + entry.FullPath + "' was rolled back because scope reference(s) [" + string.Join(", ",
                        missing) + "] could not be resolved after early stop.");
                    continue;
                }
                if (entry.Overwritten && sources.Count == 0)
                {
                    // #1187: an overwritten set must not end up with an empty scope instead of its working one.
                    // Sets that refer to it stay: they find the restored one, unless the restore itself failed.
                    rolledBackEntries.Add(entry);
                    if (!rollbackEntry(entry, "Search Set '" + entry.FullPath + "' was restored because none of its scope reference(s) [" +
                        string.Join(", ", missing) + "] was found in target.") && !string.IsNullOrEmpty(entry.SourceRelPath))
                        invalidated.Add(entry.SourceRelPath);
                    continue;
                }
                foreach (var m in missing) addWarning(MissingScopeReferenceWarning(entry.FullPath, m));
                if (sources.Count > 0 && !applyScope(entry, sources)) CascadeRollback(entry,
                    "Search Set '" + entry.FullPath + "' was rolled back because its deferred scope could not be applied.");
            }
        }

        public static string MissingScopeReferenceWarning(string fullPath, string scopePath) =>
            "Search Set '" + fullPath + "' scope reference '" + scopePath + "' was not found in target; scope remains empty.";

        /// <summary>
        /// Dry-run counterpart of the deferred pass: returns the scope references that neither the package
        /// will create nor the target already holds, so apply=false reports the same missing references.
        /// </summary>
        public static List<string> FindUnresolvableScopeReferences(IEnumerable<string> scopePaths, ISet<string> packageSetPaths,
            Func<string, bool> existsInTarget)
        {
            var missing = new List<string>();
            foreach (var raw in scopePaths ?? Enumerable.Empty<string>())
            {
                var norm = SavedViewpointTransferHelper.NormalizeRelativePath(raw);
                if (!string.IsNullOrEmpty(norm) && packageSetPaths != null && packageSetPaths.Contains(norm))
                    continue;
                if (existsInTarget == null || !existsInTarget(norm))
                    missing.Add(raw);
            }
            return missing;
        }

        private static List<string> ResolvePaths<TSet>(DeferredScopeResolutionEntry<TSet> entry, ISet<string> packageSetPaths, HashSet<string> invalidated,
            Func<string, TSet> resolveByNormalizedPath, out List<TSet> sources, out bool missingBlockedOrPkg) where TSet : class
        {
            sources = new List<TSet>(); missingBlockedOrPkg = false; var missing = new List<string>();
            foreach (var raw in entry.ScopePaths ?? new List<string>()) { var norm = SavedViewpointTransferHelper.NormalizeRelativePath(raw);
            var blocked = !string.IsNullOrEmpty(norm) && invalidated.Contains(norm);
            var found = blocked ? null : resolveByNormalizedPath(norm);
            if (found != null)
            {
                sources.Add(found);
                continue;
            }
            missing.Add(raw);
            if (blocked || (packageSetPaths != null && packageSetPaths.Contains(norm))) missingBlockedOrPkg = true;
            }
            return missing;
        }

        private static List<DeferredScopeResolutionEntry<TSet>> OrderDependenciesFirst<TSet>(List<DeferredScopeResolutionEntry<TSet>> entries) where TSet :
            class
        {
            var byPath = new Dictionary<string, DeferredScopeResolutionEntry<TSet>>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in entries) if (!string.IsNullOrEmpty(e.SourceRelPath) && !byPath.ContainsKey(e.SourceRelPath)) byPath[e.SourceRelPath] = e;
            var result = new List<DeferredScopeResolutionEntry<TSet>>(entries.Count);
            var visited = new HashSet<DeferredScopeResolutionEntry<TSet>>();
            var visiting = new HashSet<DeferredScopeResolutionEntry<TSet>>();
            var stack = new Stack<Tuple<DeferredScopeResolutionEntry<TSet>, bool>>();
            foreach (var root in entries)
            {
                if (visited.Contains(root)) continue;
                stack.Push(Tuple.Create(root, false));
                while (stack.Count > 0)
                {
                    var top = stack.Pop();
                    var cur = top.Item1;
                    if (top.Item2)
                    {
                        visiting.Remove(cur);
                        if (visited.Add(cur)) result.Add(cur);
                        continue;
                    }
                    if (visited.Contains(cur) || !visiting.Add(cur)) continue;
                    stack.Push(Tuple.Create(cur, true));
                    var scopes = cur.ScopePaths;
                    for (var i = (scopes?.Count ?? 0) - 1; i >= 0; i--)
                    {
                        var norm = SavedViewpointTransferHelper.NormalizeRelativePath(scopes[i]);
                        if (!string.IsNullOrEmpty(norm) && byPath.TryGetValue(norm,
                            out var dep) && !visited.Contains(dep) && !visiting.Contains(dep)) stack.Push(Tuple.Create(dep, false));
                    }
                }
            }
            return result;
        }

        public static void ApplyPartialOutcome(SelectionSetsSnapshotImportResponse r, string stopReason, int processedCount, int totalCount)
        {
            if (r == null || string.IsNullOrEmpty(stopReason)) return;
            r.Partial = true;
            r.StopReason = stopReason;
            r.Changed = HasSelectionSetMutations(r);
            r.Message = FormatPartialSummary(stopReason, processedCount, totalCount, r.Message, r.Warnings);
        }
        public static void ApplyPartialOutcome(SavedViewpointsSnapshotImportResponse r, string stopReason, int processedCount, int totalCount)
        {
            if (r == null || string.IsNullOrEmpty(stopReason)) return;
            r.Partial = true;
            r.StopReason = stopReason;
            r.Changed = HasViewpointMutations(r);
            r.Message = FormatPartialSummary(stopReason, processedCount, totalCount, r.Message, r.Warnings);
        }
        private static string FormatPartialSummary(string stopReason, int processedCount, int totalCount, string baseMessage, List<string> warnings)
        {
            var s = string.Format(CultureInfo.InvariantCulture, "Partial transfer ({0}): processed {1}/{2} node(s). {3}", stopReason, processedCount,
                totalCount, baseMessage ?? string.Empty);
            if (warnings != null && !warnings.Contains(s)) warnings.Add(s);
            return s;
        }
    }
}
