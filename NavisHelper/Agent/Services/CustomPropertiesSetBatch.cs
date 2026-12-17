using System;
using System.Collections.Generic;
using System.Linq;
using NavisHelper.Agent.Contracts;
using NavisHelper.Core.Import;
using Newtonsoft.Json.Linq;

namespace NavisHelper.Agent.Services
{
    internal static class CustomPropertiesSetBatch
    {
        internal static CustomPropertiesSetRequest Parse(JToken payload)
        {
            var obj = payload as JObject;
            Require(obj != null && obj["rows"] is JArray && ((JArray)obj["rows"]).Count >= 1 && ((JArray)obj["rows"]).Count <= 10000);
            Require(obj.Properties().All(p => new[] { "rows", "apply", "keyCategory", "keyProperty", "key_category", "key_property" }.Contains(p.Name)));
            var request = new CustomPropertiesSetRequest { Rows = new List<CustomPropertiesSetRow>() };
            foreach (var token in (JArray)obj["rows"])
            {
                var row = token as JObject;
                Require(row != null && row.Count == 4 && new[] { "key", "tab", "property", "value" }.All(n => row[n]?.Type == JTokenType.String));
                request.Rows.Add(new CustomPropertiesSetRow { Key = (string)row["key"], Tab = (string)row["tab"],
                    Property = (string)row["property"], Value = (string)row["value"] });
            }
            foreach (var pair in new[] { new[] { "keyCategory", "key_category" }, new[] { "keyProperty", "key_property" } })
            {
                Require(obj[pair[0]] == null || obj[pair[1]] == null);
                var token = obj[pair[0]] ?? obj[pair[1]];
                Require(token == null || token.Type == JTokenType.String);
            }
            Require(obj["apply"] == null || obj["apply"].Type == JTokenType.Boolean);
            request.KeyCategory = (string)(obj["keyCategory"] ?? obj["key_category"]);
            request.KeyProperty = (string)(obj["keyProperty"] ?? obj["key_property"]);
            request.Apply = (bool?)obj["apply"] ?? false;
            Validate(request);
            return request;
        }

        internal static CustomPropertiesSetResponse Execute<T>(CustomPropertiesSetRequest request,
            IEnumerable<T> candidates, Func<T, CustomPropertiesSetRequest, string> keyReader, ICustomPropertyStore<T> store)
        {
            Validate(request);
            var rows = request.Rows.Select((r, i) => new CustomPropertyRow(i + 1, r.Key, r.Tab, r.Property, r.Value)).ToList();
            var response = new CustomPropertiesSetResponse();
            try
            {
                Check();
                var plan = CustomPropertyBatchPlanner.Plan(rows, candidates, item => { Check(); return keyReader(item, request); });
                Check();
                response.UniqueTargets = rows.Select(r => r.Key).Distinct(StringComparer.Ordinal).Count()
                    - plan.Diagnostics.Count(d => d.Kind == CustomPropertyDiagnosticKind.MissingMatch || d.Kind == CustomPropertyDiagnosticKind.AmbiguousMatch);
                if (!plan.CanApply)
                {
                    foreach (var d in plan.Diagnostics) Add(response, d.Kind.ToString(), d.RecordNumbers);
                    return response;
                }
                var writer = new CustomPropertyWriter<T>(new GuardedStore<T>(store));
                var preview = writer.Preview(plan);
                response.CreatedTabs = preview.CreatedTabs;
                response.UpdatedTabs = preview.UpdatedTabs;
                response.UnchangedTabs = preview.UnchangedTabs;
                Check();
                response.CanApply = preview.CanApply;
                var diagnostics = preview.Diagnostics;
                if (request.Apply && response.CanApply)
                {
                    var result = writer.Apply(preview);
                    response.CanApply = result.Completed;
                    response.Applied = result.Completed;
                    response.AttemptedTabs = result.AttemptedTabs;
                    response.WrittenTabs = result.WrittenTabs;
                    response.VerifiedTabs = result.VerifiedTabs;
                    diagnostics = result.Diagnostics;
                }
                foreach (var d in diagnostics)
                    Add(response, d.Code, rows.Where(r => r.Key == d.Key && (d.Tab == null || string.Equals(r.Tab, d.Tab, StringComparison.OrdinalIgnoreCase))
                        && (d.Property == null || string.Equals(r.Property, d.Property, StringComparison.OrdinalIgnoreCase))).Select(r => r.RecordNumber));
            }
            catch (OperationCanceledException)
            {
                response.CanApply = false;
                Add(response, HostRequestDeadline.Current?.IsCancelled == true ? "Cancelled" : "DeadlineExceeded", new int[0]);
            }
            catch (Exception)
            {
                response.CanApply = false;
                Add(response, "TargetReadFailed", rows.Select(r => r.RecordNumber));
            }
            return response;
        }

        private static void Validate(CustomPropertiesSetRequest request)
        {
            Require(request != null && request.Rows != null && request.Rows.Count >= 1 && request.Rows.Count <= 10000);
            Require(request.KeyCategory == null && request.KeyProperty == null || Name(request.KeyCategory) && Name(request.KeyProperty));
            Require(request.Rows.All(r => r != null && Name(r.Key) && Name(r.Tab) && Name(r.Property) && Text(r.Value)));
        }
        private static void Add(CustomPropertiesSetResponse response, string code, IEnumerable<int> records)
        {
            response.DiagnosticCount++;
            if (response.Diagnostics.Count == 100) return;
            var numbers = records.ToList();
            response.Diagnostics.Add(new CustomPropertiesSetDiagnostic { Code = code, RecordCount = numbers.Count, RecordNumbers = numbers.Take(20).ToList() });
        }
        private static bool Text(string value) { return value != null && value.IndexOf('\0') < 0; }
        private static bool Name(string value) { return Text(value) && !string.IsNullOrWhiteSpace(value); }
        private static void Require(bool valid) { if (!valid) throw new Newtonsoft.Json.JsonSerializationException("Invalid custom_properties_set input."); }
        private static void Check()
        {
            if (HostRequestDeadline.Current?.ShouldStop == true) throw new OperationCanceledException();
        }
        private sealed class GuardedStore<T> : ICustomPropertyStore<T>
        {
            private readonly ICustomPropertyStore<T> inner;
            internal GuardedStore(ICustomPropertyStore<T> inner) { this.inner = inner; }
            public IReadOnlyList<CustomPropertyTab> ReadTabs(T item) { Check(); return inner.ReadTabs(item); }
            public IReadOnlyList<CustomPropertyValue> ReadProperties(T item, CustomPropertyTab tab) { Check(); return inner.ReadProperties(item, tab); }
            public Action PrepareWrite(T item, CustomPropertyTab tab, IReadOnlyList<CustomPropertyValue> before, IReadOnlyList<CustomPropertyValue> after)
            {
                Check();
                var commit = inner.PrepareWrite(item, tab, before, after);
                return () => { Check(); commit(); };
            }
        }
    }
}
