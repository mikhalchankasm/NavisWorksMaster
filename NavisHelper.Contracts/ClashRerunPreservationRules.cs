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

        /// <summary>
        /// Index of the group a result belonged to before the rerun, or -1. The GUID decides; the literal
        /// name is used only when no current group has that GUID. The name is never split.
        /// </summary>
        public static int FindSavedGroup(Guid savedGuid, string savedName, IReadOnlyList<ClashRerunGroupIdentity> groups)
        {
            if (groups == null)
                return -1;
            if (savedGuid != Guid.Empty)
            {
                for (var i = 0; i < groups.Count; i++)
                    if (groups[i].Guid == savedGuid)
                        return i;
            }
            if (string.IsNullOrWhiteSpace(savedName))
                return -1;
            for (var i = 0; i < groups.Count; i++)
                if (string.Equals(groups[i].Name, savedName, StringComparison.Ordinal))
                    return i;
            return -1;
        }

        private static bool Is(string value, string expected) =>
            string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);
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
