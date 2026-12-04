using System;
using System.Globalization;

namespace NavisHelper.Agent.Contracts
{
    /// <summary>
    /// Unified RFC 4180 CSV field escaper with spreadsheet formula-injection neutralization.
    /// </summary>
    public static class CsvFormatHelper
    {
        private const NumberStyles InvariantNumericStyles =
            NumberStyles.AllowLeadingSign |
            NumberStyles.AllowDecimalPoint |
            NumberStyles.AllowExponent;

        /// <summary>
        /// Escapes a CSV field for <paramref name="delimiter"/>, prefixing a leading apostrophe
        /// to text values that start a spreadsheet formula (=, +, -, @, tab, CR, or leading
        /// whitespace before =/+/-/@). Values that parse entirely as finite invariant-culture
        /// numbers (such as -3.500, -1e3, or +5) are not prefixed so numeric data stays numeric.
        /// Set <paramref name="guardFormula"/> to false for fixed numeric columns.
        /// </summary>
        public static string Escape(string value, char delimiter = ',', bool alwaysQuote = false, bool guardFormula = true)
        {
            var text = value ?? string.Empty;
            if (guardFormula && StartsFormula(text))
                text = "'" + text;

            if (!alwaysQuote &&
                text.IndexOf(delimiter) < 0 &&
                text.IndexOf('"') < 0 &&
                text.IndexOf('\r') < 0 &&
                text.IndexOf('\n') < 0)
            {
                return text;
            }

            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }

        private static bool StartsFormula(string text)
        {
            if (string.IsNullOrEmpty(text))
                return false;

            var first = text[0];
            if ((first == '+' || first == '-') && IsPlainFiniteNumber(text))
                return false;

            if (IsFormulaPrefixChar(first) || first == '\t' || first == '\r')
                return true;

            var index = 0;
            while (index < text.Length && char.IsWhiteSpace(text[index]))
                index++;

            return index > 0 && index < text.Length && IsFormulaPrefixChar(text[index]);
        }

        private static bool IsPlainFiniteNumber(string text)
        {
            if (text.IndexOf('\0') >= 0)
                return false;

            double parsed;
            return double.TryParse(text, InvariantNumericStyles, CultureInfo.InvariantCulture, out parsed) &&
                   !double.IsNaN(parsed) &&
                   !double.IsInfinity(parsed);
        }

        private static bool IsFormulaPrefixChar(char c)
        {
            return c == '=' || c == '+' || c == '-' || c == '@' ||
                   c == '\uFF1D' || c == '\uFF0B' || c == '\uFF0D' || c == '\uFF20';
        }
    }
}
