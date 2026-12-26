using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.Agent.Services
{
    internal sealed partial class DocumentCommandService
    {
        private const int DefaultSelectionPropertyItemLimit = 100;
        private const int MaxSelectionPropertyItemLimit = 10000;
        private const int DefaultSelectionPropertyLimitPerItem = 1000;
        private const int MaxSelectionPropertyLimitPerItem = 20000;
        private const int DefaultSelectionPropertyRowLimit = 10000;
        private const int MaxSelectionPropertyRowLimit = 200000;
        private const int DefaultSelectionDistinctValueLimit = 1000;
        private const int MaxSelectionDistinctValueLimit = 50000;

        public SelectionPropertyReportResponse SelectionPropertyReport(Document document, SelectionPropertyReportRequest request)
        {
            return BuildSelectionPropertyReport(document, request, ResponseBudget.PageBytes);
        }

        private SelectionPropertyReportResponse BuildSelectionPropertyReport(
            Document document, SelectionPropertyReportRequest request, int? pageBytes)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));

            request = request ?? new SelectionPropertyReportRequest();
            var offsetError = pageBytes.HasValue ? SelectedItemsTreePaging.DescribeOffsetError(request.Offset) : null;
            if (offsetError != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, offsetError);
            var offset = pageBytes.HasValue ? request.Offset ?? 0 : 0;
            var itemLimit = ClampSelectionPropertyItemLimit(request.ItemLimit);
            var propertyLimitPerItem = ClampSelectionPropertyLimitPerItem(request.PropertyLimitPerItem);
            var rowLimit = ClampSelectionPropertyRowLimit(request.RowLimit);
            var includeInternalNames = request.IncludeInternalNames.GetValueOrDefault(false);
            var includeEmptyValues = request.IncludeEmptyValues.GetValueOrDefault(false);
            var categoryFilters = NormalizeReportFilters(request.CategoryFilters);
            var propertyFilters = NormalizeReportFilters(request.PropertyFilters);
            var selectedItems = document.CurrentSelection == null
                ? new List<ModelItem>()
                : document.CurrentSelection.SelectedItems.ToList();

            var response = new SelectionPropertyReportResponse
            {
                Offset = offset,
                SelectedItemCount = selectedItems.Count,
                ReturnedItemCount = Math.Min(selectedItems.Count, itemLimit),
                ItemsTruncated = selectedItems.Count > itemLimit,
            };

            var candidates = BuildSelectionPropertyReportCandidates(selectedItems.Skip(offset).Take(itemLimit),
                offset, pageBytes.HasValue, propertyLimitPerItem, rowLimit, includeInternalNames,
                includeEmptyValues, categoryFilters, propertyFilters);
            IEnumerable<SelectionPropertyReportResponse> parts = candidates;
            if (pageBytes.HasValue)
            {
                var page = ResponsePaging.Take(candidates, offset, selectedItems.Count,
                    part => part.Rows.Sum(row => ResponseSize.Bytes(row)), pageBytes.Value);
                if (page.OversizedPosition.HasValue)
                    throw new AgentCommandException(ErrorCodes.ResponseTooLarge, string.Format(
                        CultureInfo.InvariantCulture,
                        "Selected item at position {0} alone is larger than the {1}-byte response page. Retry with categoryFilters, propertyFilters or a smaller propertyLimitPerItem.",
                        page.OversizedPosition.Value, pageBytes.Value));

                // An item cut by rowLimit after the first item of the page is left out of this page and opens
                // the next one, so following nextOffset never returns a row twice (review P2, #439). When it is
                // the page's only item its rows stay and the page moves past it with rowsTruncated=true;
                // otherwise the next page would start at it again and nextOffset would never end.
                var partialItem = page.Items.LastOrDefault();
                var reopen = partialItem != null && partialItem.RowsTruncated && page.Items.Count > 1;
                parts = reopen ? page.Items.Take(page.Items.Count - 1).ToList() : page.Items;
                response.ReturnedItemCount = page.Items.Count - (reopen ? 1 : 0);
                var consumed = page.Consumed - (reopen ? 1 : 0);
                response.NextOffset = SelectedItemsTreePaging.NextOffset(offset, consumed, selectedItems.Count);
                response.ItemsTruncated = response.NextOffset.HasValue;
                response.BudgetTruncated = page.BudgetTruncated;
            }

            foreach (var part in parts)
            {
                if (part == null)
                    continue;
                response.Rows.AddRange(part.Rows);
                response.PropertiesTruncated |= part.PropertiesTruncated;
                response.RowsTruncated |= part.RowsTruncated;
            }

            response.RowCount = response.Rows.Count;
            return response;
        }

        private IEnumerable<SelectionPropertyReportResponse> BuildSelectionPropertyReportCandidates(
            IEnumerable<ModelItem> items, int offset, bool absoluteIndex, int propertyLimitPerItem,
            int rowLimit, bool includeInternalNames, bool includeEmptyValues,
            List<string> categoryFilters, List<string> propertyFilters)
        {
            var itemIndex = offset;
            var rowCount = 0;
            foreach (var item in items)
            {
                if (absoluteIndex)
                    itemIndex++;
                if (item == null)
                {
                    yield return null;
                    continue;
                }

                if (!absoluteIndex)
                    itemIndex++;
                var response = new SelectionPropertyReportResponse();
                var displayName = SafeString(() => item.DisplayName);
                var path = BuildItemPath(item);
                var propertyCountForItem = 0;
                var categories = item.PropertyCategories;
                if (categories == null)
                {
                    yield return response;
                    continue;
                }

                foreach (var category in categories)
                {
                    if (category == null)
                        continue;

                    var categoryDisplayName = SafeString(() => category.DisplayName);
                    var categoryName = SafeString(() => category.Name);
                    var properties = category.Properties;
                    if (properties == null)
                        continue;

                    if (!MatchesReportFilters(categoryFilters, categoryDisplayName, categoryName))
                        continue;

                    foreach (var property in properties)
                    {
                        if (property == null)
                            continue;

                        var propertyDisplayName = SafeString(() => property.DisplayName);
                        var propertyName = SafeString(() => property.Name);
                        if (!MatchesReportFilters(propertyFilters, propertyDisplayName, propertyName))
                            continue;

                        string valueType;
                        var value = GetSelectionPropertyReportValue(property, out valueType);
                        if (!includeEmptyValues && string.IsNullOrWhiteSpace(value))
                            continue;

                        propertyCountForItem++;
                        if (propertyCountForItem > propertyLimitPerItem)
                        {
                            response.PropertiesTruncated = true;
                            break;
                        }

                        if (rowCount >= rowLimit)
                        {
                            response.RowsTruncated = true;
                            yield return response;
                            yield break;
                        }

                        rowCount++;
                        response.Rows.Add(new SelectionPropertyReportRow
                        {
                            ItemIndex = itemIndex,
                            Path = path,
                            DisplayName = displayName,
                            Category = categoryDisplayName,
                            CategoryInternalName = includeInternalNames ? categoryName : string.Empty,
                            Property = propertyDisplayName,
                            PropertyInternalName = includeInternalNames ? propertyName : string.Empty,
                            Value = value,
                            ValueType = valueType,
                        });
                    }

                    if (propertyCountForItem > propertyLimitPerItem)
                        break;
                }
                yield return response;
            }
        }

        public SelectionExportPropertiesResponse SelectionExportProperties(Document document, SelectionExportPropertiesRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));

            request = request ?? new SelectionExportPropertiesRequest();
            string format;
            var validationError = SelectionPropertyExportRules.Validate(request.OutputPath, request.Format, out format);
            if (validationError != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, validationError);
            var outputPath = request.OutputPath.Trim();

            var report = BuildSelectionPropertyReport(document, new SelectionPropertyReportRequest
            {
                ItemLimit = request.ItemLimit,
                PropertyLimitPerItem = request.PropertyLimitPerItem,
                RowLimit = request.RowLimit,
                IncludeInternalNames = request.IncludeInternalNames,
                IncludeEmptyValues = request.IncludeEmptyValues,
                CategoryFilters = request.CategoryFilters ?? new List<string>(),
                PropertyFilters = request.PropertyFilters ?? new List<string>(),
            }, null);

            var apply = request.Apply == true;
            var response = new SelectionExportPropertiesResponse
            {
                Applied = apply,
                OutputPath = outputPath,
                Format = format,
                SelectedItemCount = report.SelectedItemCount,
                ReturnedItemCount = report.ReturnedItemCount,
                RowCount = report.RowCount,
                ItemsTruncated = report.ItemsTruncated,
                PropertiesTruncated = report.PropertiesTruncated,
                RowsTruncated = report.RowsTruncated,
                Message = apply ? "Export written." : "Dry-run only. Pass apply=true to write the file.",
            };

            if (!apply)
                return response;

            var directory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrWhiteSpace(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            if (File.Exists(outputPath) && request.Overwrite != true)
                throw new IOException("Output file already exists. Pass overwrite=true to replace it.");

            if (format == "csv")
            {
                var csv = BuildSelectionPropertiesCsv(report, request.IncludeInternalNames == true);
                AtomicExport.WriteText(outputPath, request.Overwrite == true, csv);
            }
            else if (format == "html" || format == "eml")
            {
                AtomicExport.Write(outputPath, request.Overwrite == true, file =>
                    SelectionDeliveryRenderer.Write(file, report, request.IncludeInternalNames == true, format == "eml",
                        global::NavisHelper.Core.Localization.UiLocalizationService.Current.GetString));
            }
            else
            {
                AtomicExport.Write(outputPath, request.Overwrite == true, file =>
                    XlsxWorkbookWriter.Write(file, new[] { SelectionPropertyValueFormatter.BuildXlsxSheet(report, request.IncludeInternalNames == true) }));
            }

            response.FileSizeBytes = new FileInfo(outputPath).Length;
            return response;
        }

        public SelectionDistinctPropertyValuesResponse SelectionDistinctPropertyValues(Document document, SelectionDistinctPropertyValuesRequest request)
        {
            if (document == null)
                throw new ArgumentNullException(nameof(document));

            request = request ?? new SelectionDistinctPropertyValuesRequest();
            var itemLimit = ClampSelectionPropertyItemLimit(request.ItemLimit);
            var valueLimit = ClampSelectionDistinctValueLimit(request.ValueLimit);
            var includeEmptyValues = request.IncludeEmptyValues.GetValueOrDefault(false);
            var categoryFilters = NormalizeReportFilters(request.CategoryFilters);
            var propertyFilters = NormalizeReportFilters(request.PropertyFilters);
            var selectedItems = document.CurrentSelection == null
                ? new List<ModelItem>()
                : document.CurrentSelection.SelectedItems.ToList();
            var response = new SelectionDistinctPropertyValuesResponse
            {
                SelectedItemCount = selectedItems.Count,
                ScannedItemCount = Math.Min(selectedItems.Count, itemLimit),
                ItemsTruncated = selectedItems.Count > itemLimit,
            };
            var valuesByKey = new Dictionary<string, SelectionDistinctPropertyValue>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in selectedItems.Take(itemLimit))
            {
                if (item == null || item.PropertyCategories == null)
                    continue;

                var itemName = SafeString(() => item.DisplayName);
                var itemPath = BuildItemPath(item);

                foreach (var category in item.PropertyCategories)
                {
                    if (category == null || category.Properties == null)
                        continue;

                    var categoryDisplayName = SafeString(() => category.DisplayName);
                    var categoryName = SafeString(() => category.Name);
                    if (!MatchesReportFilters(categoryFilters, categoryDisplayName, categoryName))
                        continue;

                    foreach (var property in category.Properties)
                    {
                        if (property == null)
                            continue;

                        var propertyDisplayName = SafeString(() => property.DisplayName);
                        var propertyName = SafeString(() => property.Name);
                        if (!MatchesReportFilters(propertyFilters, propertyDisplayName, propertyName))
                            continue;

                        var value = GetSelectionPropertyReportValue(property);
                        if (!includeEmptyValues && string.IsNullOrWhiteSpace(value))
                            continue;

                        response.MatchedPropertyCount++;
                        var key = categoryDisplayName + "\u001f" + propertyDisplayName + "\u001f" + value;
                        SelectionDistinctPropertyValue bucket;
                        if (!valuesByKey.TryGetValue(key, out bucket))
                        {
                            bucket = new SelectionDistinctPropertyValue
                            {
                                Value = value,
                                Count = 0,
                                Category = categoryDisplayName,
                                Property = propertyDisplayName,
                                SampleItemPath = itemPath,
                                SampleItemName = itemName,
                            };
                            valuesByKey[key] = bucket;
                        }

                        bucket.Count++;
                    }
                }
            }

            var ordered = valuesByKey.Values
                .OrderByDescending(value => value.Count)
                .ThenBy(value => value.Category, StringComparer.OrdinalIgnoreCase)
                .ThenBy(value => value.Property, StringComparer.OrdinalIgnoreCase)
                .ThenBy(value => value.Value, StringComparer.OrdinalIgnoreCase)
                .ToList();
            response.DistinctValueCount = ordered.Count;
            response.ValuesTruncated = ordered.Count > valueLimit;
            response.Values = ordered.Take(valueLimit).ToList();
            response.ReturnedValueCount = response.Values.Count;
            return response;
        }

        private static int ClampSelectionPropertyItemLimit(int? limit)
        {
            var value = limit.GetValueOrDefault(DefaultSelectionPropertyItemLimit);
            if (value < 1)
                return 1;
            if (value > MaxSelectionPropertyItemLimit)
                return MaxSelectionPropertyItemLimit;
            return value;
        }

        private static int ClampSelectionPropertyLimitPerItem(int? limit)
        {
            var value = limit.GetValueOrDefault(DefaultSelectionPropertyLimitPerItem);
            if (value < 1)
                return 1;
            if (value > MaxSelectionPropertyLimitPerItem)
                return MaxSelectionPropertyLimitPerItem;
            return value;
        }

        private static int ClampSelectionPropertyRowLimit(int? limit)
        {
            var value = limit.GetValueOrDefault(DefaultSelectionPropertyRowLimit);
            if (value < 1)
                return 1;
            if (value > MaxSelectionPropertyRowLimit)
                return MaxSelectionPropertyRowLimit;
            return value;
        }

        private static int ClampSelectionDistinctValueLimit(int? limit)
        {
            var value = limit.GetValueOrDefault(DefaultSelectionDistinctValueLimit);
            if (value < 1)
                return 1;
            if (value > MaxSelectionDistinctValueLimit)
                return MaxSelectionDistinctValueLimit;
            return value;
        }

        private static List<string> NormalizeReportFilters(IEnumerable<string> filters)
        {
            if (filters == null)
                return new List<string>();

            return filters
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static bool MatchesReportFilters(List<string> filters, params string[] values)
        {
            if (filters == null || filters.Count == 0)
                return true;

            foreach (var filter in filters)
            {
                foreach (var value in values)
                {
                    if (!string.IsNullOrEmpty(value) &&
                        value.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }

            return false;
        }

        internal static string SafeString(Func<string> read)
        {
            if (read == null)
                return string.Empty;

            try
            {
                return read() ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string GetSelectionPropertyReportValue(DataProperty property)
        {
            string valueType;
            return GetSelectionPropertyReportValue(property, out valueType);
        }

        // Reads the value by its data type (#657): ToDisplayString() throws for anything but a display string,
        // and the old ToString() fallback leaked "Double:0,66" and "NamedConstant:...(name)" into reports.
        internal static string GetSelectionPropertyReportValue(DataProperty property, out string valueType)
        {
            valueType = string.Empty;
            var value = property == null ? null : property.Value;
            if (value == null)
                return string.Empty;

            valueType = SafeString(() => value.DataType.ToString());
            try
            {
                return FormatSelectionPropertyVariant(value) ?? string.Empty;
            }
            catch
            {
                return SelectionPropertyValueFormatter.StripTypePrefix(SafeString(value.ToString), valueType);
            }
        }

        private static string FormatSelectionPropertyVariant(VariantData value)
        {
            switch (value.DataType)
            {
                case VariantDataType.None:
                    return string.Empty;
                case VariantDataType.DisplayString:
                    return value.ToDisplayString();
                case VariantDataType.IdentifierString:
                    return value.ToIdentifierString();
                case VariantDataType.Boolean:
                    return SelectionPropertyValueFormatter.FormatBoolean(value.ToBoolean());
                case VariantDataType.Int32:
                    return SelectionPropertyValueFormatter.FormatInteger(value.ToInt32());
                case VariantDataType.Double:
                    return SelectionPropertyValueFormatter.FormatNumber(value.ToDouble());
                case VariantDataType.DoubleLength:
                    return SelectionPropertyValueFormatter.FormatNumber(value.ToDoubleLength());
                case VariantDataType.DoubleArea:
                    return SelectionPropertyValueFormatter.FormatNumber(value.ToDoubleArea());
                case VariantDataType.DoubleVolume:
                    return SelectionPropertyValueFormatter.FormatNumber(value.ToDoubleVolume());
                case VariantDataType.DoubleAngle:
                    return SelectionPropertyValueFormatter.FormatNumber(value.ToDoubleAngle());
                case VariantDataType.DateTime:
                    return SelectionPropertyValueFormatter.FormatDateTime(value.ToDateTime());
                case VariantDataType.NamedConstant:
                    var constant = value.ToNamedConstant();
                    return constant == null
                        ? string.Empty
                        : SelectionPropertyValueFormatter.FormatNamedConstant(constant.DisplayName, constant.Name);
                case VariantDataType.Point3D:
                    var point3 = value.ToPoint3D();
                    try
                    {
                        return SelectionPropertyValueFormatter.FormatPoint(point3.X, point3.Y, point3.Z);
                    }
                    finally
                    {
                        DisposeQuietly(point3);
                    }
                case VariantDataType.Point2D:
                    var point2 = value.ToPoint2D();
                    try
                    {
                        return SelectionPropertyValueFormatter.FormatPoint(point2.X, point2.Y);
                    }
                    finally
                    {
                        DisposeQuietly(point2);
                    }
                default:
                    // Int64, Nat32, Nat64 and later additions: their ToString() is "Type:value".
                    return SelectionPropertyValueFormatter.StripTypePrefix(value.ToString(), value.DataType.ToString());
            }
        }

        private static void DisposeQuietly(object value)
        {
            var disposable = value as IDisposable;
            if (disposable == null)
                return;
            try
            {
                disposable.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // Already released: the coordinates were read before, so there is nothing left to free.
            }
        }

        private static string BuildSelectionPropertiesCsv(SelectionPropertyReportResponse report, bool includeInternalNames)
        {
            var builder = new StringBuilder();
            if (includeInternalNames)
                builder.AppendLine("Path;DisplayName;Category;CategoryInternalName;Property;PropertyInternalName;Value;ValueType");
            else
                builder.AppendLine("Path;DisplayName;Category;Property;Value;ValueType");

            if (report == null || report.Rows == null)
                return builder.ToString();

            foreach (var row in report.Rows)
            {
                if (includeInternalNames)
                {
                    builder
                        .Append(EscapeCsv(row.Path)).Append(';')
                        .Append(EscapeCsv(row.DisplayName)).Append(';')
                        .Append(EscapeCsv(row.Category)).Append(';')
                        .Append(EscapeCsv(row.CategoryInternalName)).Append(';')
                        .Append(EscapeCsv(row.Property)).Append(';')
                        .Append(EscapeCsv(row.PropertyInternalName)).Append(';')
                        .Append(EscapeCsv(row.Value)).Append(';')
                        .Append(EscapeCsv(row.ValueType)).AppendLine();
                }
                else
                {
                    builder
                        .Append(EscapeCsv(row.Path)).Append(';')
                        .Append(EscapeCsv(row.DisplayName)).Append(';')
                        .Append(EscapeCsv(row.Category)).Append(';')
                        .Append(EscapeCsv(row.Property)).Append(';')
                        .Append(EscapeCsv(row.Value)).Append(';')
                        .Append(EscapeCsv(row.ValueType)).AppendLine();
                }
            }

            return builder.ToString();
        }

        private static string EscapeCsv(string value)
        {
            return CsvFormatHelper.Escape(value, ';', alwaysQuote: true);
        }

    }
}
