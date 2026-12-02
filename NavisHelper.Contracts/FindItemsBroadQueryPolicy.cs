using System;
using System.Collections.Generic;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    /// <summary>
    /// Preflight guard for overly broad <c>contains</c>/<c>wildcard</c> name queries in
    /// <c>find_items</c> (such as E3D/PDMS/RVM structural tokens <c>"of SBFRAMEWORK"</c>,
    /// <c>" of "</c>, <c>"FRMWORK"</c>, <c>"GENSEC"</c>, <c>"PANEL"</c>) that match
    /// almost every leaf in a large model and stall the Navisworks UI thread.
    /// </summary>
    public static class FindItemsBroadQueryPolicy
    {
        public const int MaxAllowedSeconds = 180;

        private static readonly HashSet<string> BroadStructuralTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "of",
            "frmwork",
            "sbframework",
            "framework",
            "subframe",
            "gensec",
            "panel",
            "struc",
            "sctn",
            "pane",
            "bran",
            "pipe",
            "equi",
            "sube",
            "zone",
            "site",
            "box",
            "cyli",
            "extr",
        };

        public static string ValidateMaxSeconds(int? maxSeconds)
        {
            if (maxSeconds.HasValue && (maxSeconds.Value < 1 || maxSeconds.Value > MaxAllowedSeconds))
                return "maxSeconds must be between 1 and " + MaxAllowedSeconds + ".";
            return null;
        }

        public static bool IsBroadStructuralSubstring(string comparison, string value)
        {
            if (string.IsNullOrWhiteSpace(comparison))
                return false;

            string normalizedComparison;
            try
            {
                normalizedComparison = FindItemsSearchRulesHelper.NormalizeComparison(comparison);
            }
            catch (ArgumentException)
            {
                return false;
            }

            if (normalizedComparison != FindItemsComparisons.Contains &&
                normalizedComparison != FindItemsComparisons.Wildcard)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(value))
                return true;

            var stripped = value.Trim().Trim('*', '?').Trim();
            if (stripped.Length < 2)
                return true;

            var tokens = stripped.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 1 && BroadStructuralTokens.Contains(tokens[0]))
                return true;

            if (tokens.Length == 2 &&
                string.Equals(tokens[0], "of", StringComparison.OrdinalIgnoreCase) &&
                BroadStructuralTokens.Contains(tokens[1]))
            {
                return true;
            }

            return false;
        }

        public static string DescribeBroadQueryError(FindItemsSearch search, bool countOnly, bool allowBroadQuery)
        {
            if (countOnly || allowBroadQuery || search == null || search.Conditions == null || search.Conditions.Count == 0)
                return null;

            var groups = FindItemsConditionGroups.Split(search.Conditions);
            if (groups.Count == 1 &&
                !string.Equals(search.CombineOperator, FindItemsCombineOperators.All, StringComparison.OrdinalIgnoreCase))
            {
                groups = search.Conditions.Select((condition, index) => new List<int> { index }).ToList();
            }

            foreach (var group in groups)
            {
                var allConditionsBroad = true;
                string firstBroadValue = null;
                foreach (var index in group)
                {
                    var condition = search.Conditions[index];
                    if (!IsBroadNameCondition(condition))
                    {
                        allConditionsBroad = false;
                        break;
                    }
                    if (firstBroadValue == null)
                        firstBroadValue = condition.Value ?? string.Empty;
                }

                if (allConditionsBroad && firstBroadValue != null)
                {
                    return "find_items query '" + firstBroadValue +
                           "' is an overly broad generic structural substring/wildcard that matches nearly every element in E3D/RVM models and can stall Navisworks. " +
                           "Use a specific element tag/mark, run with countOnly=true first, use start_find_items (cancellable background search), or pass allowBroadQuery=true with maxSeconds.";
                }
            }

            return null;
        }

        private static bool IsBroadNameCondition(FindItemsCondition condition)
        {
            if (condition == null || condition.Negate.GetValueOrDefault(false))
                return false;

            var category = string.IsNullOrWhiteSpace(condition.Category) ? "Item" : condition.Category.Trim();
            var property = string.IsNullOrWhiteSpace(condition.Property) ? "Name" : condition.Property.Trim();
            if (!string.Equals(category, "Item", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(property, "Name", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return IsBroadStructuralSubstring(condition.Operator ?? condition.Comparison, condition.Value);
        }
    }
}
