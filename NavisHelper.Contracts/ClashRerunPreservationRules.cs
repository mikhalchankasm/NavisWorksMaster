using System;
using System.Collections.Generic;
using System.Linq;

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
        /// An ignore rule approves a matching result, but never one Navisworks resolved. One that already has
        /// the ignore comment is approved again only when it came back as New (#1207); any other status it
        /// has by now is somebody's decision.
        /// </summary>
        public static bool ShouldApplyIgnoreRule(string nativeStatus, bool alreadyIgnored) =>
            !Is(nativeStatus, "Resolved") && (!alreadyIgnored || Is(nativeStatus, "New"));

        /// <summary>
        /// A result gets its saved comments back, followed by the ones the run itself added, such as the note
        /// Navisworks leaves on a clash it resolved (#1227). A comment that any result of the test had before
        /// the run is not new: Navisworks may have carried it over to another result.
        /// </summary>
        public static List<T> CommentsAfterRun<T>(
            IEnumerable<T> saved, IEnumerable<T> current, ICollection<ClashRerunCommentKey> savedInTest, Func<T, ClashRerunCommentKey> keyOf) =>
            saved.Concat(current.Where(comment => !savedInTest.Contains(keyOf(comment)))).ToList();

        private static bool Is(string value, string expected) =>
            string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Tells one comment from another; the time counts in whole seconds, as a document stores it.</summary>
    public readonly struct ClashRerunCommentKey : IEquatable<ClashRerunCommentKey>
    {
        private readonly string _body;
        private readonly string _author;
        private readonly long _second;

        public ClashRerunCommentKey(string body, string author, DateTime created)
        {
            _body = body ?? string.Empty;
            _author = author ?? string.Empty;
            _second = created.Ticks / TimeSpan.TicksPerSecond;
        }

        public bool Equals(ClashRerunCommentKey other) => _second == other._second &&
            string.Equals(_body, other._body, StringComparison.Ordinal) && string.Equals(_author, other._author, StringComparison.Ordinal);
        public override bool Equals(object obj) => obj is ClashRerunCommentKey other && Equals(other);
        public override int GetHashCode() => unchecked(_second.GetHashCode() * 397 ^ (_body ?? string.Empty).GetHashCode());
    }

    /// <summary>
    /// Pairs the test's top-level groups before a rerun with those after it, one to one: by GUID, then a
    /// group that lost its GUID with a new group of the same literal name, first the one that already holds
    /// most of its results. Names are never split. Groups are addressed by their position in the lists.
    /// </summary>
    public sealed class ClashRerunGroupIndex
    {
        private readonly int[] _currentBySaved;

        /// <param name="saved">Every group before the rerun, empty ones too: a survivor never stands in for another group.</param>
        /// <param name="current">Every group after it.</param>
        /// <param name="placements">For each result that was in a group: that saved group, and its current group or -1.</param>
        public ClashRerunGroupIndex(
            IReadOnlyList<ClashRerunGroupIdentity> saved, IReadOnlyList<ClashRerunGroupIdentity> current, IEnumerable<ClashRerunPlacement> placements)
        {
            if (saved == null)
                throw new ArgumentNullException(nameof(saved));
            if (current == null)
                throw new ArgumentNullException(nameof(current));
            if (placements == null)
                throw new ArgumentNullException(nameof(placements));

            _currentBySaved = Enumerable.Repeat(-1, saved.Count).ToArray();
            var used = new HashSet<int>();
            var byGuid = new Dictionary<Guid, int>();
            for (var i = 0; i < current.Count; i++)
                if (current[i].Guid != Guid.Empty && !byGuid.ContainsKey(current[i].Guid))
                    byGuid.Add(current[i].Guid, i);
            for (var i = 0; i < saved.Count; i++)
            {
                int index;
                if (byGuid.TryGetValue(saved[i].Guid, out index) && used.Add(index))
                    _currentBySaved[i] = index;
            }

            var byVotes = placements.GroupBy(placement => placement).OrderByDescending(group => group.Count())
                .ThenBy(group => group.Key.Saved).ThenBy(group => group.Key.Current).Select(group => group.Key).ToList();
            foreach (var placement in byVotes)
                if (placement.Current >= 0 && _currentBySaved[placement.Saved] < 0 &&
                    SameName(saved[placement.Saved], current[placement.Current]) && used.Add(placement.Current))
                    _currentBySaved[placement.Saved] = placement.Current;

            var newByName = Enumerable.Range(0, current.Count).Where(i => !used.Contains(i))
                .GroupBy(i => current[i].Name, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => new Queue<int>(group), StringComparer.Ordinal);
            foreach (var index in byVotes.Select(placement => placement.Saved).Distinct().OrderBy(index => index))
            {
                Queue<int> sameName;
                if (_currentBySaved[index] < 0 && !string.IsNullOrWhiteSpace(saved[index].Name) &&
                    newByName.TryGetValue(saved[index].Name, out sameName) && sameName.Count > 0)
                    _currentBySaved[index] = sameName.Dequeue();
            }
        }

        /// <summary>Position of the saved group among the current ones, or -1 when the rerun lost it.</summary>
        public int Find(int saved) => _currentBySaved[saved];

        private static bool SameName(ClashRerunGroupIdentity saved, ClashRerunGroupIdentity current) =>
            !string.IsNullOrWhiteSpace(saved.Name) && string.Equals(saved.Name, current.Name, StringComparison.Ordinal);
    }

    public readonly struct ClashRerunGroupIdentity
    {
        public ClashRerunGroupIdentity(Guid guid, string name)
        {
            Guid = guid;
            Name = name ?? string.Empty;
        }

        public Guid Guid { get; }
        public string Name { get; }
    }

    public readonly struct ClashRerunPlacement : IEquatable<ClashRerunPlacement>
    {
        public ClashRerunPlacement(int saved, int current)
        {
            Saved = saved;
            Current = current;
        }

        public int Saved { get; }
        public int Current { get; }

        public bool Equals(ClashRerunPlacement other) => Saved == other.Saved && Current == other.Current;
        public override bool Equals(object obj) => obj is ClashRerunPlacement other && Equals(other);
        public override int GetHashCode() => unchecked(Saved * 397 ^ Current);
    }
}
