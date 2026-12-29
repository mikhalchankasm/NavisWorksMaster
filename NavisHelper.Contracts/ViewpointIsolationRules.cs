using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    /// <summary>Picks what to hide so that only the kept items stay visible; the items are generic so tests need no Navisworks.</summary>
    public static class ViewpointIsolationRules
    {
        /// <param name="path">Every ancestor of a kept item: shown, but only as the way to it.</param>
        /// <param name="wasHidden">Kept items and ancestors that were hidden before the isolation showed them.</param>
        public static void CollectOutside<T>(T item, Func<T, IEnumerable<T>> children, Func<T, bool> isHidden,
            ISet<T> kept, ISet<T> path, ISet<T> wasHidden, Action<T> hide, Action throwIfStopped)
        {
            Collect(item, false);

            void Collect(T current, bool insideKept)
            {
                throwIfStopped();
                var isKept = kept.Contains(current);
                // Nothing was revealed, so nothing under a kept item can need hiding.
                if (isKept && wasHidden.Count == 0)
                    return;
                if (!path.Contains(current))
                {
                    // Already hidden branches are left alone, so the restore does not reveal them.
                    if (!isKept && !insideKept && !isHidden(current))
                        hide(current);
                    return;
                }
                // A hidden branch inside a kept item is shown only for the kept item under it: its other objects stay hidden (#1256).
                var childrenKept = isKept || (insideKept && !wasHidden.Contains(current));
                foreach (var child in children(current))
                    Collect(child, childrenKept);
            }
        }
    }
}
