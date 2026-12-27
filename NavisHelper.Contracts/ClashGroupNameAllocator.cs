using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    /// <summary>
    /// Gives planned clash groups names that are free in the test and unique in the plan (#1183, #1184).
    /// A taken name advances {index}; a template without {index} gets an ordinal " (2)". Names compare
    /// the way ClashGroupNameHelper.FindMatchingGroupName looks a group up, so a planned name can never
    /// resolve to another group.
    /// </summary>
    public sealed class ClashGroupNameAllocator
    {
        private readonly HashSet<string> _keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _unnumberedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Existing names that are freed when exactly this name is planned, by both of their keys.
        private readonly Dictionary<string, List<string>> _dissolvable = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<string>> _dissolvableUnnumbered = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, int> _nextOrdinals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public ClashGroupNameAllocator(IEnumerable<string> takenNames)
        {
            foreach (var name in takenNames ?? new string[0])
                Take(name);
        }

        /// <summary>Formats from index upwards until the name is free; index is left at the value used.</summary>
        public string Allocate(Func<int, string> format, ref int index)
        {
            if (format == null)
                throw new ArgumentNullException(nameof(format));

            var name = format(index);
            while (!IsFree(name))
            {
                if (index == int.MaxValue)
                    throw new InvalidOperationException("No free clash group number is left after " + name + ".");
                var next = format(index + 1);
                if (string.Equals(next, name, StringComparison.Ordinal))
                {
                    name = AddOrdinal(name);
                    break;
                }
                index++;
                name = next;
            }
            Take(name);
            return name;
        }

        /// <summary>
        /// For a caller that dissolves existing groups before it writes: with a prefix every group that starts
        /// with it, without one every group named exactly as planned. Without a prefix an existing name is
        /// therefore free for exactly itself, but not for another name that would resolve to its group.
        /// </summary>
        public static ClashGroupNameAllocator ForUngroupFirst(IEnumerable<string> existingNames, string prefix)
        {
            if (!string.IsNullOrEmpty(prefix))
                return new ClashGroupNameAllocator(existingNames.Where(name =>
                    !(name ?? string.Empty).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));

            var allocator = new ClashGroupNameAllocator(null);
            foreach (var name in existingNames.Where(name => !string.IsNullOrWhiteSpace(name)))
            {
                AddTo(allocator._dissolvable, ClashGroupNameHelper.BuildMatchKey(name, stripExistingNumber: false), name);
                AddTo(allocator._dissolvableUnnumbered, ClashGroupNameHelper.BuildMatchKey(name), name);
            }
            return allocator;
        }

        /// <summary>The index to try for the next group; it stops at the last number instead of wrapping.</summary>
        public static int Next(int index) => index == int.MaxValue ? index : index + 1;

        private static void AddTo(Dictionary<string, List<string>> map, string key, string name)
        {
            List<string> names;
            if (!map.TryGetValue(key, out names))
                map.Add(key, names = new List<string>());
            names.Add(name);
        }

        private string AddOrdinal(string name)
        {
            int ordinal;
            if (!_nextOrdinals.TryGetValue(name, out ordinal))
                ordinal = 2;
            for (; ; ordinal++)
            {
                var candidate = name + " (" + ordinal.ToString(CultureInfo.InvariantCulture) + ")";
                if (!IsFree(candidate))
                    continue;
                _nextOrdinals[name] = ordinal + 1;
                return candidate;
            }
        }

        // A blank name is not a duplicate; creating the group reports it.
        private bool IsFree(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return true;
            var key = ClashGroupNameHelper.BuildMatchKey(name, stripExistingNumber: false);
            var unnumbered = ClashGroupNameHelper.BuildMatchKey(name);
            return !_unnumberedKeys.Contains(key) && !_keys.Contains(key) && !_keys.Contains(unnumbered) &&
                !HoldsAnother(_dissolvableUnnumbered, key, name) && !HoldsAnother(_dissolvable, key, name) &&
                !HoldsAnother(_dissolvable, unnumbered, name);
        }

        private static bool HoldsAnother(Dictionary<string, List<string>> map, string key, string name)
        {
            List<string> names;
            return map.TryGetValue(key, out names) &&
                names.Any(existing => !string.Equals(existing, name, StringComparison.OrdinalIgnoreCase));
        }

        private void Take(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return;
            _keys.Add(ClashGroupNameHelper.BuildMatchKey(name, stripExistingNumber: false));
            _unnumberedKeys.Add(ClashGroupNameHelper.BuildMatchKey(name));
        }
    }
}
