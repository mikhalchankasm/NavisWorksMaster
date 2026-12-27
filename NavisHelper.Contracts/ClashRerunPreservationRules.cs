using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    /// <summary>What a rerun of a clash test may put back over the state Navisworks assigned (#1182, #1185).</summary>
    public static class ClashRerunPreservationRules
    {
        /// <summary>
        /// A rerun moves statuses on its own: New ages to Active, a fixed clash becomes Resolved, a clash
        /// that reappears becomes New. Only the reviewer's decision (Reviewed, Approved) is put back, and
        /// Active over New when Navisworks recreated the result; and only over an open native status, so
        /// a native Resolved always stays.
        /// </summary>
        public static bool ShouldRestoreStatus(string savedStatus, string nativeStatus)
        {
            if (Is(nativeStatus, "New"))
                return Is(savedStatus, "Reviewed") || Is(savedStatus, "Approved") || Is(savedStatus, "Active");
            return Is(nativeStatus, "Active") && (Is(savedStatus, "Reviewed") || Is(savedStatus, "Approved"));
        }

        private static bool Is(string value, string expected) =>
            string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Pairs the test's top-level groups before a rerun with those after it, one to one: by GUID, then a
    /// group that lost its GUID with the next new group of the same literal name. Names are never split.
    /// </summary>
    public sealed class ClashRerunGroupIndex
    {
        private readonly Dictionary<ClashRerunGroupIdentity, int> _currentBySaved = new Dictionary<ClashRerunGroupIdentity, int>();

        /// <summary>saved must list every group before the rerun, empty ones too: a survivor never stands in for another group.</summary>
        public ClashRerunGroupIndex(IReadOnlyList<ClashRerunGroupIdentity> current, IReadOnlyList<ClashRerunGroupIdentity> saved)
        {
            if (current == null)
                throw new ArgumentNullException(nameof(current));
            if (saved == null)
                throw new ArgumentNullException(nameof(saved));

            var byGuid = new Dictionary<Guid, int>();
            for (var i = 0; i < current.Count; i++)
                if (current[i].Guid != Guid.Empty && !byGuid.ContainsKey(current[i].Guid))
                    byGuid.Add(current[i].Guid, i);

            var used = new HashSet<int>();
            foreach (var identity in saved)
            {
                int index;
                if (!byGuid.TryGetValue(identity.Guid, out index))
                    continue;
                _currentBySaved[identity] = index;
                used.Add(index);
            }

            var newByName = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
            for (var i = 0; i < current.Count; i++)
            {
                if (used.Contains(i) || string.IsNullOrWhiteSpace(current[i].Name))
                    continue;
                Queue<int> sameName;
                if (!newByName.TryGetValue(current[i].Name, out sameName))
                    newByName.Add(current[i].Name, sameName = new Queue<int>());
                sameName.Enqueue(i);
            }
            foreach (var identity in saved)
            {
                Queue<int> sameName;
                if (!_currentBySaved.ContainsKey(identity) && newByName.TryGetValue(identity.Name, out sameName) && sameName.Count > 0)
                    _currentBySaved.Add(identity, sameName.Dequeue());
            }
        }

        /// <summary>Index of the saved group among the current ones, or -1 when the rerun lost it.</summary>
        public int Find(ClashRerunGroupIdentity saved)
        {
            int index;
            return _currentBySaved.TryGetValue(saved, out index) ? index : -1;
        }
    }

    public readonly struct ClashRerunGroupIdentity : IEquatable<ClashRerunGroupIdentity>
    {
        public ClashRerunGroupIdentity(Guid guid, string name)
        {
            Guid = guid;
            Name = name ?? string.Empty;
        }

        public Guid Guid { get; }
        public string Name { get; }

        public bool Equals(ClashRerunGroupIdentity other) =>
            Guid == other.Guid && string.Equals(Name, other.Name, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is ClashRerunGroupIdentity other && Equals(other);

        public override int GetHashCode() => Guid.GetHashCode() ^ StringComparer.Ordinal.GetHashCode(Name ?? string.Empty);
    }
}
