using System;
using System.Collections.Generic;
using System.Globalization;

namespace NavisHelper.Agent.Contracts
{
    /// <summary>
    /// Turns Navisworks property values into clean, culture-invariant text for the selection property
    /// report and its CSV/XLSX export (#657), and lays the report out as an XLSX sheet. The plugin reads
    /// the typed value from <c>VariantData</c>; everything here is free of the Navisworks API.
    /// </summary>
    public static class SelectionPropertyValueFormatter
    {
        public const string XlsxSheetName = "Selection Properties";

        // From 2^53 on a double cannot tell neighbouring integers apart; such cells stay text.
        private const double MaxExactInteger = 9007199254740992d;

        private static readonly HashSet<string> NumericValueTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "Double", "Int32", "Int64", "Nat32", "Nat64", "DoubleLength", "DoubleArea", "DoubleVolume", "DoubleAngle",
        };

        /// <summary>
        /// Formats a number with the invariant culture. A value that is exactly a single-precision float, as
        /// most model properties are, is written in its shortest float form: 0.66f reads "0.66", not
        /// "0.660000026226044". The trade-off is deliberate (#657): a true double that happens to equal a float
        /// prints like that float, a difference below single precision.
        /// </summary>
        public static string FormatNumber(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                return value.ToString(CultureInfo.InvariantCulture);
            if (value == 0)
                return "0";

            var single = (float)value;
            if (!float.IsInfinity(single) && (double)single == value)
            {
                var shortText = single.ToString("R", CultureInfo.InvariantCulture);
                if (shortText.IndexOf('E') < 0)
                    return shortText;
            }

            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        public static string FormatInteger(long value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        public static string FormatBoolean(bool value)
        {
            return value ? "True" : "False";
        }

        public static string FormatDateTime(DateTime value)
        {
            return value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        public static string FormatNamedConstant(string displayName, string name)
        {
            if (!string.IsNullOrWhiteSpace(displayName))
                return displayName;
            return name ?? string.Empty;
        }

        public static string FormatPoint(params double[] coordinates)
        {
            if (coordinates == null || coordinates.Length == 0)
                return string.Empty;

            var parts = new string[coordinates.Length];
            for (var i = 0; i < coordinates.Length; i++)
                parts[i] = FormatNumber(coordinates[i]);
            return string.Join(", ", parts);
        }

        /// <summary>
        /// Removes the "DataType:" prefix that <c>VariantData.ToString()</c> puts in front of the value, for
        /// data types this formatter has no typed reader for.
        /// </summary>
        public static string StripTypePrefix(string raw, string valueType)
        {
            if (string.IsNullOrEmpty(raw))
                return string.Empty;
            if (string.IsNullOrEmpty(valueType))
                return raw;

            var prefix = valueType + ":";
            return raw.StartsWith(prefix, StringComparison.Ordinal) ? raw.Substring(prefix.Length) : raw;
        }

        public static bool IsNumericValueType(string valueType)
        {
            return valueType != null && NumericValueTypes.Contains(valueType);
        }

        /// <summary>The XLSX cell for a report value: a number for numeric types, text otherwise.</summary>
        public static object ToXlsxCell(string value, string valueType)
        {
            double number;
            if (IsNumericValueType(valueType) &&
                double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) &&
                !double.IsNaN(number) && !double.IsInfinity(number) &&
                (valueType.StartsWith("Double", StringComparison.Ordinal) || Math.Abs(number) < MaxExactInteger))
                return number;
            return value ?? string.Empty;
        }

        public static XlsxSheet BuildXlsxSheet(SelectionPropertyReportResponse report, bool includeInternalNames)
        {
            var columns = includeInternalNames
                ? new[] { "Path", "DisplayName", "Category", "CategoryInternalName", "Property", "PropertyInternalName", "Value", "ValueType" }
                : new[] { "Path", "DisplayName", "Category", "Property", "Value", "ValueType" };
            var rows = new List<IList<object>>();
            if (report != null && report.Rows != null)
            {
                foreach (var row in report.Rows)
                {
                    if (row == null)
                        continue;

                    var cells = new List<object> { Text(row.Path), Text(row.DisplayName), Text(row.Category) };
                    if (includeInternalNames)
                        cells.Add(Text(row.CategoryInternalName));
                    cells.Add(Text(row.Property));
                    if (includeInternalNames)
                        cells.Add(Text(row.PropertyInternalName));
                    cells.Add(ToXlsxCell(row.Value, row.ValueType));
                    cells.Add(Text(row.ValueType));
                    rows.Add(cells);
                }
            }

            return new XlsxSheet { Name = XlsxSheetName, Columns = columns, Rows = rows, FitColumnWidths = true };
        }

        private static string Text(string value)
        {
            return value ?? string.Empty;
        }
    }
}
