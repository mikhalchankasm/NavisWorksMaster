using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    // A partial index is safe only if every lookup in this transfer is exact.
    public static class TransferPathIndex
    {
        public static TransferItemIndex<T> TryBuild<T>(IEnumerable<TransferModelItemRef> references,
            IEnumerable<T> roots, Func<T, IEnumerable<T>> children, Func<T, string> name,
            Func<T, string, TransferItemCandidate<T>> describe, Action checkDeadline) where T : class
        {
            var steps = 0;
            var pending = new List<TransferModelItemRef>();
            foreach (var reference in references)
            {
                if (++steps % TransferItemIndexBudget.DeadlineCheckInterval == 0) checkDeadline();
                var path = reference?.Path;
                if (string.IsNullOrWhiteSpace(path) || path != path.Trim() || path[0] == '/' ||
                    path[path.Length - 1] == '/' || path.Contains("//")) return null;
                pending.Add(reference);
            }
            var levels = new Dictionary<string, Dictionary<string, T>>(StringComparer.OrdinalIgnoreCase);
            var prefixes = new Dictionary<Dictionary<string, T>, Dictionary<string, string>>();
            var resolved = new Dictionary<string, TransferItemCandidate<T>>(StringComparer.OrdinalIgnoreCase);
            foreach (var reference in pending)
            {
                if (++steps % TransferItemIndexBudget.DeadlineCheckInterval == 0) checkDeadline();
                var path = reference.Path;
                if (!resolved.TryGetValue(path, out var candidate))
                {
                    var prefix = string.Empty;
                    T item = null;
                    foreach (var segment in path.Split('/'))
                    {
                        if (++steps % TransferItemIndexBudget.DeadlineCheckInterval == 0) checkDeadline();
                        if (string.IsNullOrEmpty(segment)) return null;
                        if (!levels.TryGetValue(prefix, out var siblings))
                        {
                            siblings = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
                            foreach (var node in item == null ? roots : children(item))
                            {
                                if (++steps % TransferItemIndexBudget.DeadlineCheckInterval == 0) checkDeadline();
                                var key = name(node);
                                // A slash in a display name makes the serialized hierarchy ambiguous.
                                if (string.IsNullOrEmpty(key) || key.IndexOf('/') >= 0 || key != key.Trim()) return null;
                                siblings[key] = siblings.ContainsKey(key) ? null : node;
                            }
                            levels.Add(prefix, siblings);
                            prefixes.Add(siblings, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
                        }
                        if (!siblings.TryGetValue(segment, out item) || item == null) return null;
                        if (!prefixes[siblings].TryGetValue(segment, out var canonical))
                        {
                            canonical = prefix.Length == 0 ? name(item) : prefix + "/" + name(item);
                            prefixes[siblings].Add(segment, canonical);
                        }
                        prefix = canonical;
                    }
                    candidate = describe(item, prefix);
                    resolved.Add(path, candidate);
                }

                // A renamed/moved object with stronger identifiers must use the full matcher.
                if (!Compatible(reference.InstanceGuid, candidate.InstanceGuid)
                    || !Compatible(reference.ElementId, candidate.ElementId)) return null;
            }

            if (resolved.Count == 0) return null;
            checkDeadline();
            var index = new TransferItemIndex<T>();
            foreach (var candidate in resolved.Values)
            {
                if (++steps % TransferItemIndexBudget.DeadlineCheckInterval == 0) checkDeadline();
                index.Add(candidate);
            }
            return index;
        }

        private static bool Compatible(string source, string target)
        {
            return string.IsNullOrWhiteSpace(source) || string.Equals(source.Trim(), target, StringComparison.OrdinalIgnoreCase);
        }
    }
}
