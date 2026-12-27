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

    /// <summary>Finds the group a result belonged to before the rerun among the test's current top-level groups.</summary>
    public sealed class ClashRerunGroupIndex
    {
        private readonly IReadOnlyList<ClashRerunGroupIdentity> _groups;
        private readonly Dictionary<Guid, int> _byGuid = new Dictionary<Guid, int>();
        private readonly HashSet<int> _replaceable = new HashSet<int>();
        private readonly Dictionary<string, int> _byName = new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>saved lists the groups before the rerun: a group that still has its GUID never stands in for another.</summary>
        public ClashRerunGroupIndex(IReadOnlyList<ClashRerunGroupIdentity> groups, IEnumerable<ClashRerunGroupIdentity> saved)
        {
            _groups = groups ?? throw new ArgumentNullException(nameof(groups));
            var survivors = new HashSet<Guid>();
            foreach (var identity in saved ?? throw new ArgumentNullException(nameof(saved)))
                survivors.Add(identity.Guid);
            survivors.Remove(Guid.Empty);
            for (var i = 0; i < groups.Count; i++)
            {
                if (groups[i].Guid != Guid.Empty && !_byGuid.ContainsKey(groups[i].Guid))
                    _byGuid.Add(groups[i].Guid, i);
                if (survivors.Contains(groups[i].Guid))
                    continue;
                _replaceable.Add(i);
                if (!string.IsNullOrWhiteSpace(groups[i].Name) && !_byName.ContainsKey(groups[i].Name))
                    _byName.Add(groups[i].Name, i);
            }
        }

        /// <summary>
        /// Index of the group, or -1. The GUID decides. When no group has it, the literal name does, and
        /// the group the result stands in now (current, or -1) wins among equal names. Names are never split.
        /// </summary>
        public int Find(ClashRerunGroupIdentity saved, int current)
        {
            int index;
            if (_byGuid.TryGetValue(saved.Guid, out index))
                return index;
            if (string.IsNullOrWhiteSpace(saved.Name))
                return -1;
            if (_replaceable.Contains(current) && string.Equals(_groups[current].Name, saved.Name, StringComparison.Ordinal))
                return current;
            return _byName.TryGetValue(saved.Name, out index) ? index : -1;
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
