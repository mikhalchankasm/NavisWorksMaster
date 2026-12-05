using System;
using System.Globalization;

namespace NavisHelper.Agent.Contracts
{
    /// <summary>
    /// The budget of the target model item index that a transfer dry-run builds (#656).
    /// The index walks every item of the target on the UI thread; on a large .nwf that took
    /// about nine minutes and held the target Navisworks until request_timeout. A dry-run now
    /// stops the walk after <see cref="DryRunBudgetMs"/> and previews without item remapping;
    /// apply still builds the full index under the host budget.
    /// </summary>
    public static class TransferItemIndexBudget
    {
        public const int DryRunBudgetMs = 15000;

        /// <summary>The walk checks its deadline once per this many items.</summary>
        public const int DeadlineCheckInterval = 128;

        /// <summary>How long a document whose dry-run index ran out stays skipped, so the next
        /// parts of one transfer_project_data call do not each spend the budget again.</summary>
        public const long SkipMemoMs = 300000;

        /// <param name="fileWriteTicks">The target file's last write time, so a file replaced at
        /// the same path with the same model count is not mistaken for the one that ran out.</param>
        public static string DocumentKey(string fileName, int modelCount, long fileWriteTicks)
        {
            return (fileName ?? string.Empty) + "|" + modelCount.ToString(CultureInfo.InvariantCulture)
                + "|" + fileWriteTicks.ToString(CultureInfo.InvariantCulture);
        }

        /// <param name="indexedCount">Items indexed before the budget ran out, or a negative
        /// value when the walk was skipped because an earlier one on this document ran out.</param>
        public static string DryRunSkippedWarning(int indexedCount)
        {
            var seconds = (DryRunBudgetMs / 1000).ToString(CultureInfo.InvariantCulture);
            var cause = indexedCount < 0
                ? "An earlier dry-run on this target ran past the " + seconds + " s item index budget, so the index was not built"
                : "The target item index ran past its " + seconds + " s dry-run budget after "
                    + indexedCount.ToString(CultureInfo.InvariantCulture) + " item(s) and was dropped";
            return cause + "; explicit item references were not matched (match kind not_evaluated). "
                + "apply=true builds the full index without this budget.";
        }
    }

    /// <summary>
    /// Remembers the one target document whose dry-run index last ran out of budget.
    /// Clock values are milliseconds on any monotonic clock the caller owns.
    /// </summary>
    public sealed class TransferItemIndexSkipMemo
    {
        private readonly object _gate = new object();
        private string _documentKey;
        private long _expiresAtMs;

        public void Remember(string documentKey, long nowMs)
        {
            lock (_gate)
            {
                _documentKey = documentKey;
                _expiresAtMs = nowMs + TransferItemIndexBudget.SkipMemoMs;
            }
        }

        public bool ShouldSkip(string documentKey, long nowMs)
        {
            lock (_gate)
            {
                if (_documentKey == null || nowMs >= _expiresAtMs)
                {
                    _documentKey = null;
                    return false;
                }
                return string.Equals(_documentKey, documentKey, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
