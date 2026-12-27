using System.Globalization;

namespace NavisHelper.Agent.Contracts
{
    /// <summary>Keeps an overwrite transfer from replacing working data with an item that lost all its content (#1187).</summary>
    public static class TransferOverwriteGuard
    {
        /// <summary>
        /// Counts of one side or set: references in the source, those found in the target, and those a
        /// dry-run left unchecked when its index ran out of time. Empty in the source is a legitimate empty.
        /// </summary>
        public static bool LostEverything(int sourceCount, int resolvedCount, int notEvaluatedCount) =>
            sourceCount > 0 && resolvedCount == 0 && notEvaluatedCount == 0;

        public static string Reason(string what, int sourceCount) => string.Format(
            CultureInfo.InvariantCulture,
            "Not overwritten: none of the {0} source reference(s) of {1} was found in this document. The existing item is unchanged.",
            sourceCount, what);
    }
}
