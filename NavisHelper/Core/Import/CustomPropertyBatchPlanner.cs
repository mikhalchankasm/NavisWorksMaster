using System;
using System.Collections.Generic;
using System.Linq;

namespace NavisHelper.Core.Import
{
    // This layer plans text assignments only. The caller owns model access and any later writes.
    internal static class CustomPropertyBatchPlanner
    {
        // Keys, tab names, property names and values are ordinal text; no trimming or conversion occurs.
        // Candidate streams must contain each model item once. For valid requests the scan continues after all
        // requested keys have matched, so a late duplicate can invalidate an earlier match.
        // Key-reader/enumeration failures propagate: an incomplete scan must never return an applicable plan.
        internal static CustomPropertyBatchPlan<T> Plan<T>(
            IEnumerable<CustomPropertyRow> rows, IEnumerable<T> candidates, Func<T, string> keyReader)
        {
            if (rows == null) throw new ArgumentNullException(nameof(rows));
            if (candidates == null) throw new ArgumentNullException(nameof(candidates));
            if (keyReader == null) throw new ArgumentNullException(nameof(keyReader));

            var diagnostics = new List<CustomPropertyDiagnostic>();
            var requests = new Dictionary<string, ItemRequest<T>>(StringComparer.Ordinal);
            var orderedRequests = new List<ItemRequest<T>>();
            foreach (var row in rows)
            {
                // Positive source record numbers and nonblank identifiers are required.
                // Empty/whitespace text values are valid; null means the value was not supplied.
                if (row == null || row.RecordNumber <= 0 || string.IsNullOrWhiteSpace(row.Key)
                    || string.IsNullOrWhiteSpace(row.Tab) || string.IsNullOrWhiteSpace(row.Property) || row.Value == null)
                {
                    diagnostics.Add(new CustomPropertyDiagnostic(CustomPropertyDiagnosticKind.InvalidRow,
                        row == null ? null : row.Key, row == null ? null : row.Tab, row == null ? null : row.Property,
                        row == null ? new int[0] : new[] { row.RecordNumber }));
                    continue;
                }

                ItemRequest<T> request;
                if (!requests.TryGetValue(row.Key, out request))
                {
                    request = new ItemRequest<T>(row.Key);
                    requests.Add(row.Key, request);
                    orderedRequests.Add(request);
                }
                request.Rows.Add(row);
            }

            var items = new List<CustomPropertyItemPlan<T>>();
            if (requests.Count == 0)
                return new CustomPropertyBatchPlan<T>(items, diagnostics);

            // Index only requested keys, in one complete pass independent of the requested row count.
            foreach (var candidate in candidates)
            {
                var key = keyReader(candidate);
                ItemRequest<T> request;
                if (key != null && requests.TryGetValue(key, out request)) request.AddCandidate(candidate);
            }

            foreach (var request in orderedRequests)
            {
                if (request.MatchCount != 1)
                {
                    var kind = request.MatchCount == 0
                        ? CustomPropertyDiagnosticKind.MissingMatch : CustomPropertyDiagnosticKind.AmbiguousMatch;
                    diagnostics.Add(new CustomPropertyDiagnostic(kind, request.Key, null, null,
                        request.Rows.Select(row => row.RecordNumber)));
                }

                var tabs = new List<CustomPropertyTabPlan>();
                foreach (var tab in request.Rows.GroupBy(row => row.Tab, StringComparer.Ordinal))
                {
                    var properties = new List<CustomPropertyAssignment>();
                    foreach (var property in tab.GroupBy(row => row.Property, StringComparer.Ordinal))
                    {
                        var value = property.First().Value;
                        var records = property.Select(row => row.RecordNumber);
                        if (property.Any(row => !string.Equals(row.Value, value, StringComparison.Ordinal)))
                        {
                            diagnostics.Add(new CustomPropertyDiagnostic(CustomPropertyDiagnosticKind.ConflictingAssignment,
                                request.Key, tab.Key, property.Key, records));
                        }
                        else if (request.MatchCount == 1)
                        {
                            properties.Add(new CustomPropertyAssignment(property.Key, value, records));
                        }
                    }
                    if (properties.Count != 0) tabs.Add(new CustomPropertyTabPlan(tab.Key, properties));
                }
                // Never expose a candidate for an ambiguous key or an arbitrary value for a conflict.
                // Other valid assignments remain available for inspection even when CanApply is false.
                if (request.MatchCount == 1 && tabs.Count != 0)
                    items.Add(new CustomPropertyItemPlan<T>(request.Item, request.Key, tabs));
            }
            return new CustomPropertyBatchPlan<T>(items, diagnostics);
        }

        private sealed class ItemRequest<T>
        {
            internal ItemRequest(string key) { Key = key; }
            internal string Key { get; }
            internal List<CustomPropertyRow> Rows { get; } = new List<CustomPropertyRow>();
            internal T Item { get; private set; }
            internal int MatchCount { get; private set; }

            internal void AddCandidate(T candidate)
            {
                // Saturate at two: only missing, unique and ambiguous matter, even for huge streams.
                if (MatchCount == 0)
                {
                    Item = candidate;
                    MatchCount = 1;
                }
                else
                {
                    Item = default(T);
                    MatchCount = 2;
                }
            }
        }
    }

    internal sealed class CustomPropertyRow
    {
        internal CustomPropertyRow(int recordNumber, string key, string tab, string property, string value)
        {
            RecordNumber = recordNumber;
            Key = key;
            Tab = tab;
            Property = property;
            Value = value;
        }

        internal int RecordNumber { get; }
        internal string Key { get; }
        internal string Tab { get; }
        internal string Property { get; }
        internal string Value { get; }
    }

    internal enum CustomPropertyDiagnosticKind
    {
        InvalidRow,
        MissingMatch,
        AmbiguousMatch,
        ConflictingAssignment
    }

    internal sealed class CustomPropertyDiagnostic
    {
        internal CustomPropertyDiagnostic(CustomPropertyDiagnosticKind kind, string key, string tab,
            string property, IEnumerable<int> recordNumbers)
        {
            Kind = kind;
            Key = key;
            Tab = tab;
            Property = property;
            RecordNumbers = recordNumbers.ToList().AsReadOnly();
        }

        internal CustomPropertyDiagnosticKind Kind { get; }
        internal string Key { get; }
        // Tab/property are absent for key-level diagnostics. A null input row has no record number.
        internal string Tab { get; }
        internal string Property { get; }
        internal IReadOnlyList<int> RecordNumbers { get; }
    }

    internal sealed class CustomPropertyBatchPlan<T>
    {
        internal CustomPropertyBatchPlan(IEnumerable<CustomPropertyItemPlan<T>> items,
            IEnumerable<CustomPropertyDiagnostic> diagnostics)
        {
            Items = items.ToList().AsReadOnly();
            Diagnostics = diagnostics.ToList().AsReadOnly();
        }

        internal IReadOnlyList<CustomPropertyItemPlan<T>> Items { get; }
        internal IReadOnlyList<CustomPropertyDiagnostic> Diagnostics { get; }
        internal bool CanApply { get { return Items.Count != 0 && Diagnostics.Count == 0; } }
    }

    internal sealed class CustomPropertyItemPlan<T>
    {
        internal CustomPropertyItemPlan(T item, string key, IEnumerable<CustomPropertyTabPlan> tabs)
        {
            Item = item;
            Key = key;
            Tabs = tabs.ToList().AsReadOnly();
        }

        // The item is an opaque caller-owned handle; the plan never mutates it.
        internal T Item { get; }
        internal string Key { get; }
        internal IReadOnlyList<CustomPropertyTabPlan> Tabs { get; }
    }

    internal sealed class CustomPropertyTabPlan
    {
        internal CustomPropertyTabPlan(string tab, IEnumerable<CustomPropertyAssignment> properties)
        {
            Tab = tab;
            Properties = properties.ToList().AsReadOnly();
        }

        internal string Tab { get; }
        internal IReadOnlyList<CustomPropertyAssignment> Properties { get; }
    }

    internal sealed class CustomPropertyAssignment
    {
        internal CustomPropertyAssignment(string property, string value, IEnumerable<int> recordNumbers)
        {
            Property = property;
            Value = value;
            RecordNumbers = recordNumbers.ToList().AsReadOnly();
        }

        internal string Property { get; }
        internal string Value { get; }
        internal IReadOnlyList<int> RecordNumbers { get; }
    }
}
