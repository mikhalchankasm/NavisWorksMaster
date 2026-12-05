using System;

namespace NavisHelper.Core
{
    /// <summary>
    /// What a preview restore puts back on one geometry item: Navisworks has no per-attribute reset, so the item is
    /// reset and only former overrides are applied again. Re-applying every captured value left overrides behind.
    /// </summary>
    internal static class PreviewMaterialRestorePlan
    {
        /// <summary>Captured value if the preview changed and captured it, original if not captured, else current.</summary>
        internal static T Target<T>(bool changedByPreview, bool captured, T capturedValue, T originalValue, T currentValue)
        {
            if (!changedByPreview)
                return currentValue;
            return captured ? capturedValue : originalValue;
        }

        // Exact on purpose: a sub-byte permanent override must still be applied again.
        internal static bool ColorNeedsOverride(double r, double g, double b, double originalR, double originalG, double originalB)
        {
            return r != originalR || g != originalG || b != originalB;
        }

        internal static bool TransparencyNeedsOverride(double transparency, double originalTransparency)
        {
            return Math.Abs(transparency - originalTransparency) > 0.000001;
        }
    }
}
