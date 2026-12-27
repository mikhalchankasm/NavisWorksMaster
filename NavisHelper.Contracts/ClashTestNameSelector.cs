using System;
using System.Collections.Generic;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    /// <summary>Picks the one clash test a write command names, or says why there is no single one (#1192).</summary>
    public static class ClashTestNameSelector
    {
        private const int MaxListedNames = 10;

        /// <summary>
        /// Position of the test whose name is the request, or else of the only test whose name contains it.
        /// Returns -1 with an error when there is none, or more than one: a write never picks the first.
        /// </summary>
        public static int Resolve(IReadOnlyList<string> testNames, string requested, out string error)
        {
            error = null;
            var name = (requested ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                error = "Clash test name is empty.";
                return -1;
            }

            var positions = Enumerable.Range(0, testNames.Count).ToList();
            var matches = positions.Where(i => string.Equals((testNames[i] ?? string.Empty).Trim(), name, StringComparison.OrdinalIgnoreCase)).ToList();
            var exact = matches.Count > 0;
            if (!exact)
                matches = positions.Where(i => (testNames[i] ?? string.Empty).IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (matches.Count == 1)
                return matches[0];

            if (matches.Count == 0)
                error = "Clash test not found: " + name;
            else if (exact)
                error = matches.Count + " clash tests are named '" + name + "'. Pass testHandle.";
            else
                error = "'" + name + "' matches " + matches.Count + " clash tests: " +
                    string.Join(", ", matches.Take(MaxListedNames).Select(i => "'" + testNames[i] + "'")) +
                    (matches.Count > MaxListedNames ? ", ..." : string.Empty) + ". Pass the full testName or testHandle.";
            return -1;
        }
    }
}
