using System;
using System.Collections.Generic;
using System.Globalization;

namespace NavisHelper.Agent.Contracts
{
    /// <summary>
    /// Orders saved-item ids such as "sv:0003.0012" by their numeric segments. The segments
    /// are zero-padded to four digits, so an ordinal string comparison breaks once a folder
    /// holds more than 9999 children ("sv:10000" would sort before "sv:9999").
    /// A shorter id that is a prefix of a longer one (a folder and its descendant) sorts first.
    /// </summary>
    public sealed class SavedItemIdComparer : IComparer<string>
    {
        public static readonly SavedItemIdComparer Instance = new SavedItemIdComparer();

        public int Compare(string x, string y)
        {
            List<long> left;
            List<long> right;
            var leftParsed = TryParseSegments(x, out left);
            var rightParsed = TryParseSegments(y, out right);
            // Keep the order total and transitive: numeric ids first, then any malformed ids ordinally.
            if (!leftParsed || !rightParsed)
            {
                if (leftParsed != rightParsed)
                    return leftParsed ? -1 : 1;
                return string.CompareOrdinal(x, y);
            }

            var count = Math.Min(left.Count, right.Count);
            for (var i = 0; i < count; i++)
            {
                var segment = left[i].CompareTo(right[i]);
                if (segment != 0)
                    return segment;
            }

            return left.Count.CompareTo(right.Count);
        }

        private static bool TryParseSegments(string itemId, out List<long> segments)
        {
            segments = null;
            if (string.IsNullOrEmpty(itemId))
                return false;

            var separator = itemId.IndexOf(':');
            var body = separator < 0 ? itemId : itemId.Substring(separator + 1);
            var parts = body.Split('.');
            var parsed = new List<long>(parts.Length);
            foreach (var part in parts)
            {
                long value;
                if (!long.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value))
                    return false;
                parsed.Add(value);
            }

            segments = parsed;
            return true;
        }
    }
}
