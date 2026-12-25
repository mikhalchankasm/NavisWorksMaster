using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public static class MarkupLabelTextHelper
    {
        public const int MaxLength = 256;

        public static string Validate(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            if (text.Length > MaxLength || string.IsNullOrWhiteSpace(text))
                throw new ArgumentException("labelText must be nonblank and at most 256 UTF-16 code units.", nameof(text));
            for (var index = 0; index < text.Length; index++)
            {
                var character = text[index];
                if (char.IsControl(character) || character == '\u2028' || character == '\u2029')
                    throw new ArgumentException("labelText must be single-line text without control characters.", nameof(text));
                if (char.IsHighSurrogate(character) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
                    index++;
                else if (char.IsSurrogate(character))
                    throw new ArgumentException("labelText must not contain unpaired Unicode surrogates.", nameof(text));
            }
            return text;
        }

        internal static string Escape(string text)
        {
            return Validate(text)?.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        internal static string BuildNativeText(string escaped, MarkupRedlineRect rectangle,
            double red, double green, double blue, int thickness)
        {
            var x = Math.Min(rectangle.Left, rectangle.Right);
            var y = Math.Max(rectangle.Top, rectangle.Bottom) + Math.Max(Math.Abs(rectangle.Top - rectangle.Bottom) * 0.1, 1e-6);
            return string.Format(CultureInfo.InvariantCulture,
                "{{\"Type\":\"RedlineText\",\"Version\":1,\"Thickness\":{0},\"Color\":[{1:F6},{2:F6},{3:F6}],"
                + "\"Origin\":[{4:G17},{5:G17}],\"Text\":\"{6}\"}}", thickness, red, green, blue, x, y, escaped);
        }

        public static int CountReadbackMatches(string labelText, IEnumerable<string> nativeTexts, int expectedCount, out string warning)
        {
            var texts = nativeTexts.ToList();
            var matchingCount = texts.Count(text => string.Equals(text, labelText, StringComparison.Ordinal));
            warning = texts.Count == expectedCount && matchingCount == expectedCount ? null
                : string.Format(CultureInfo.InvariantCulture,
                    "Active-view RedlineText readback mismatch: expected {0}, found {1}, matching labelText {2}.",
                    expectedCount, texts.Count, matchingCount);
            return matchingCount;
        }
    }
}
