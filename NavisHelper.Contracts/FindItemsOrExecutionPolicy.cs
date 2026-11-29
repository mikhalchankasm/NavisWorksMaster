using System;
using System.Globalization;

namespace NavisHelper.Agent.Contracts
{
    /// <summary>
    /// Guard and routing policy for whole-model OR queries in <c>find_items</c>.
    /// Keeps large OR Item/Name equals batches on a single-pass HashSet walk instead of
    /// issuing N*4 sequential full-model native scans on the Navisworks UI thread, caps
    /// non-equals whole-model OR batches, and stops sequential condition loops before the
    /// host request deadline expires.
    /// </summary>
    public static class FindItemsOrExecutionPolicy
    {
        public const int SinglePassWholeModelOrEqualsThreshold = 16;
        public const int WholeModelOrWarningThreshold = 25;
        public const int MaxWholeModelNativeOrConditions = 50;
        public const long ConditionDeadlineMarginMilliseconds = 2000;

        public static bool IsOrSearch(string combineOperator, int conditionCount, int orBranchCount)
        {
            if (conditionCount < 2)
                return false;

            if (orBranchCount >= 2)
                return true;

            return string.Equals(combineOperator, FindItemsCombineOperators.Any, StringComparison.OrdinalIgnoreCase);
        }

        public static bool ShouldUseSinglePassWholeModelTraversal(
            string scope,
            string combineOperator,
            int conditionCount,
            int orBranchCount,
            bool hasUniformDefaultItemNameEquals)
        {
            return IsWholeModelScope(scope) &&
                   hasUniformDefaultItemNameEquals &&
                   IsOrSearch(combineOperator, conditionCount, orBranchCount) &&
                   conditionCount >= SinglePassWholeModelOrEqualsThreshold;
        }

        public static string DescribeWholeModelOrLimitError(
            string scope,
            string combineOperator,
            int conditionCount,
            int orBranchCount,
            bool hasUniformDefaultItemNameEquals)
        {
            if (!IsWholeModelScope(scope))
                return null;
            if (!IsOrSearch(combineOperator, conditionCount, orBranchCount))
                return null;
            if (hasUniformDefaultItemNameEquals)
                return null;
            if (conditionCount <= MaxWholeModelNativeOrConditions)
                return null;

            return "find_items with scope=whole_model supports at most " +
                   MaxWholeModelNativeOrConditions.ToString(CultureInfo.InvariantCulture) +
                   " OR conditions unless all conditions are uniform Item/Name equals (which uses single-pass traversal). " +
                   "Narrow the scope (under_named_node/under_handle) or split into smaller batches.";
        }

        public static string BuildWholeModelOrWarning(
            string scope,
            string combineOperator,
            int conditionCount,
            int orBranchCount,
            bool usesSinglePassTraversal)
        {
            if (!IsWholeModelScope(scope))
                return null;
            if (!IsOrSearch(combineOperator, conditionCount, orBranchCount))
                return null;
            if (conditionCount < WholeModelOrWarningThreshold)
                return null;

            var countText = conditionCount.ToString(CultureInfo.InvariantCulture);
            if (usesSinglePassTraversal)
            {
                return "find_items ran " + countText +
                       " OR Item/Name equals conditions via single-pass whole_model traversal. " +
                       "On large models prefer scope=under_named_node or scope=under_handle for faster results.";
            }

            return "find_items is evaluating " + countText +
                   " OR conditions across scope=whole_model. Narrow the scope (under_named_node/under_handle) " +
                   "or split into smaller batches on large models.";
        }

        public static bool HasBudgetForNextCondition(long? remainingDeadlineMs)
        {
            return !remainingDeadlineMs.HasValue || remainingDeadlineMs.Value > ConditionDeadlineMarginMilliseconds;
        }

        private static bool IsWholeModelScope(string scope)
        {
            return string.IsNullOrWhiteSpace(scope) ||
                   string.Equals(scope.Trim(), FindItemsScopes.WholeModel, StringComparison.OrdinalIgnoreCase);
        }
    }
}
