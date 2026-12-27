using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace NavisHelper.Agent.Contracts
{
    /// <summary>
    /// The one reading of a number typed in a search condition or shown by Navisworks (#1186). A comma and
    /// a dot are both decimal separators. When both appear, the last one is the decimal separator. A single
    /// comma groups thousands ("1,234" is 1234) only where the culture writes a decimal dot and the digits
    /// form exact groups; "2,5" is 2.5 everywhere.
    /// </summary>
    public static class PropertyNumberParser
    {
        // Groups split by a space, no-break, thin or narrow no-break space, or an apostrophe. The digits after
        // a space belong to a dimension, not to the number, when an "x" follows: "50 100x2" starts with 50.
        private const string Spaced = @"(?>\d{1,3}(?:[ \u00A0\u2009\u202F'’]\d{3}(?!\d))+(?:[.,]\d+)?)(?!\s*[xX\u0445\u0425\u00D7*]\s*\d)";
        // Letters right after an unsigned exponent make it a label ("5E3A" starts with 5) unless they are one of
        // these units ("1.5e3mm" is 1500, #1219). Single letters other than a metre stay ambiguous.
        private const string Unit = @"(?:(?:[mcdkµμ]?m|um|in|ft|yd|mi|[мсдк]?м)[23]?|[kM]?Pa|bar|psi|lb|Hz|k?Nm|k[gNWJ]|[кМ]?Па|бар|к(?:г|Н|Вт))(?!\w)";
        private const string Exponent = @"[eE](?:[-+\u2212]\d+|\d+(?!\w)|\d+(?=" + Unit + "))";
        private const string Plain = @"\d+(?:[.,]\d{3}(?!\d))*(?:[.,]\d+|[.,](?=" + Exponent + @"))?|(?<!\w)[.,]\d+";
        private const string Number = @"(?>(?:(?<!\w)[-+\u2212])?(?:" + Spaced + "|" + Plain + ")(?:" + Exponent + ")?)";
        private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);
        private static readonly Regex Whole = new Regex(@"^\s*(?:(?<number>" + Number + @")|(?<number>[-+\u2212]?\d+)[.,])\s*$", RegexOptions.CultureInvariant, MatchTimeout);
        // Never a piece of a longer run of digits and separators: "1,23,456.7" and "12.05.2024" are not numbers.
        private static readonly Regex First = new Regex(@"^\D*?(?<number>" + Number + @")(?![.,]*\d)", RegexOptions.CultureInvariant, MatchTimeout);

        /// <summary>Reads text that is a number and nothing else.</summary>
        public static bool TryParse(string text, CultureInfo culture, out double value) =>
            TryRead(Whole, text, culture, out value);

        /// <summary>Reads a displayed value: the number, or the first number in a text with a unit or a label.</summary>
        public static bool TryParseDisplayed(string text, CultureInfo culture, out double value) =>
            TryRead(First, text, culture, out value);

        private static bool TryRead(Regex pattern, string text, CultureInfo culture, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text))
                return false;
            Match match;
            try { match = pattern.Match(text); }
            catch (RegexMatchTimeoutException) { return false; }
            if (!match.Success)
                return false;
            var invariant = ToInvariant(match.Groups["number"].Value.Replace('\u2212', '-'), culture ?? CultureInfo.InvariantCulture);
            return invariant != null &&
                double.TryParse(invariant, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                !double.IsInfinity(value);
        }

        private static string ToInvariant(string token, CultureInfo culture)
        {
            var compact = new string(token.Where(c => char.IsDigit(c) || ".,+-eE".IndexOf(c) >= 0).ToArray());
            var exponentAt = compact.IndexOfAny(new[] { 'e', 'E' });
            var exponent = exponentAt < 0 ? string.Empty : compact.Substring(exponentAt);
            var mantissa = exponentAt < 0 ? compact : compact.Substring(0, exponentAt);

            var lastDot = mantissa.LastIndexOf('.');
            var lastComma = mantissa.LastIndexOf(',');
            var decimalAt = Math.Max(lastDot, lastComma);
            if (decimalAt < 0)
                return mantissa + exponent;

            var separator = mantissa[decimalAt];
            var whole = mantissa.Substring(0, decimalAt);
            var fraction = mantissa.Substring(decimalAt + 1);
            if (whole.IndexOf(separator) >= 0)
            {
                // "1,234,567": one separator used twice can only group, and never beside the other one.
                return lastDot >= 0 && lastComma >= 0 || !IsGrouped(mantissa, separator)
                    ? null
                    : mantissa.Replace(separator.ToString(), string.Empty) + exponent;
            }
            if (lastDot >= 0 && lastComma >= 0)
            {
                var grouping = separator == '.' ? ',' : '.';
                return IsGrouped(whole, grouping)
                    ? whole.Replace(grouping.ToString(), string.Empty) + "." + fraction + exponent
                    : null;
            }
            if (separator == ',' && culture.NumberFormat.NumberDecimalSeparator == "." && IsGrouped(mantissa, ','))
                return whole + fraction + exponent;
            return whole + "." + fraction + exponent;
        }

        private static bool IsGrouped(string digits, char separator)
        {
            var groups = digits.TrimStart('+', '-').Split(separator);
            return groups.Length > 1 && groups[0].Length >= 1 && groups[0].Length <= 3 && groups[0][0] != '0' &&
                groups.Skip(1).All(group => group.Length == 3);
        }
    }
}
