using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NavisHelper.Agent.Contracts
{
    /// <summary>
    /// Pure formatting and column-measurement helpers for the Clash results DataGrid.
    /// </summary>
    public static class ClashGridTableHelper
    {
        public static string FormatRowsAsTsv(IList<string> headers, IList<IList<string>> rows)
        {
            var sb = new StringBuilder();
            if (headers != null && headers.Count > 0)
            {
                AppendRow(sb, headers);
            }

            if (rows != null)
            {
                for (var i = 0; i < rows.Count; i++)
                {
                    if (sb.Length > 0)
                        sb.Append("\r\n");
                    AppendRow(sb, rows[i]);
                }
            }

            return sb.ToString();
        }

        public static string SanitizeTsvCell(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            var sb = new StringBuilder(value.Length);
            var previousWasSpace = false;
            for (var i = 0; i < value.Length; i++)
            {
                var ch = value[i];
                if (ch == '\r' || ch == '\n' || ch == '\t')
                {
                    if (!previousWasSpace)
                    {
                        sb.Append(' ');
                        previousWasSpace = true;
                    }
                    continue;
                }

                sb.Append(ch);
                previousWasSpace = false;
            }

            return sb.ToString().Trim();
        }

        public static IList<string> PickLongestSamples(IEnumerable<string> values, int maxSamples = 5)
        {
            if (values == null || maxSamples <= 0)
                return new List<string>();

            var distinct = new HashSet<string>(StringComparer.Ordinal);
            var top = new List<string>();

            foreach (var raw in values)
            {
                if (string.IsNullOrWhiteSpace(raw))
                    continue;
                var value = raw.Trim();
                if (!distinct.Add(value))
                    continue;

                if (top.Count < maxSamples)
                {
                    top.Add(value);
                    continue;
                }

                var shortestIndex = 0;
                for (var i = 1; i < top.Count; i++)
                {
                    if (top[i].Length < top[shortestIndex].Length)
                        shortestIndex = i;
                }

                if (value.Length > top[shortestIndex].Length)
                    top[shortestIndex] = value;
            }

            top.Sort((a, b) => b.Length.CompareTo(a.Length));
            return top;
        }

        public static double ClampColumnWidth(double measuredWidth, double minWidth, double maxWidth)
        {
            if (double.IsNaN(measuredWidth) || double.IsInfinity(measuredWidth) || measuredWidth < minWidth)
                return minWidth;
            if (measuredWidth > maxWidth)
                return maxWidth;
            return Math.Ceiling(measuredWidth);
        }

        private static void AppendRow(StringBuilder sb, IList<string> cells)
        {
            if (cells == null || cells.Count == 0)
                return;

            for (var i = 0; i < cells.Count; i++)
            {
                if (i > 0)
                    sb.Append('\t');
                sb.Append(SanitizeTsvCell(cells[i]));
            }
        }
    }
}
