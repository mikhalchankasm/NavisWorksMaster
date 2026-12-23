using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    public static class FindItemsNamedScope
    {
        public static List<T> Resolve<T>(
            string name,
            IEnumerable<T> roots,
            Func<T, IEnumerable<T>> children,
            Func<T, string> displayName,
            Func<IEnumerable<T>> fullTree,
            Action checkBudget) where T : class
        {
            // Only bare filenames get shallow precedence. A slash can be part of
            // an E3D display name. Source File aliases can be inherited by layers.
            if (RootSearchFilterRules.HasKnownModelExtension(name) &&
                name.IndexOf('/') < 0 && name.IndexOf('\\') < 0)
            {
                var files = Matches(TopLevels(roots, children), name, displayName, checkBudget);
                if (files.Count != 0)
                    return files;
            }

            return Matches(fullTree(), name, displayName, checkBudget);
        }

        private static IEnumerable<T> TopLevels<T>(IEnumerable<T> roots, Func<T, IEnumerable<T>> children) where T : class
        {
            foreach (var root in roots)
            {
                if (root == null)
                    continue;
                yield return root;
                foreach (var child in children(root))
                    yield return child;
            }
        }

        private static List<T> Matches<T>(IEnumerable<T> items, string name, Func<T, string> displayName, Action checkBudget) where T : class
        {
            var matches = new List<T>(2);
            foreach (var item in items)
            {
                checkBudget();
                if (item == null || !string.Equals(displayName(item), name, StringComparison.OrdinalIgnoreCase) || matches.Contains(item))
                    continue;

                matches.Add(item);
                if (matches.Count == 2)
                    break;
            }
            checkBudget();
            return matches;
        }
    }
}
