using System;
using System.Collections.Generic;
using System.Globalization;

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
            while (!IsFree(name) && index < int.MaxValue)
            {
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

        private string AddOrdinal(string name)
        {
            for (var ordinal = 2; ; ordinal++)
            {
                var candidate = name + " (" + ordinal.ToString(CultureInfo.InvariantCulture) + ")";
                if (IsFree(candidate))
                    return candidate;
            }
        }

        // A blank name is not a duplicate; creating the group reports it.
        private bool IsFree(string name) => string.IsNullOrWhiteSpace(name) ||
            !_unnumberedKeys.Contains(ClashGroupNameHelper.BuildMatchKey(name, stripExistingNumber: false)) &&
            !_keys.Contains(ClashGroupNameHelper.BuildMatchKey(name, stripExistingNumber: false)) &&
            !_keys.Contains(ClashGroupNameHelper.BuildMatchKey(name));

        private void Take(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return;
            _keys.Add(ClashGroupNameHelper.BuildMatchKey(name, stripExistingNumber: false));
            _unnumberedKeys.Add(ClashGroupNameHelper.BuildMatchKey(name));
        }
    }
}
