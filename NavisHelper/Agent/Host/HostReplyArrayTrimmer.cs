using System;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace NavisHelper.Agent.Host
{
    internal static class HostReplyArrayTrimmer
    {
        private static readonly PagingRule[] PagingRules =
        {
            new PagingRule("results", "result_offset", "next_result_offset", "returned_result_count", "has_more_results", "next_result_offset"),
            new PagingRule("clusters", "result_offset", "next_result_offset", "returned_cluster_count", "has_more_clusters", "has_more_clusters"),
            new PagingRule("tests", "offset", "next_offset", "returned_test_count", "has_more_tests", "next_offset"),
            new PagingRule("pairs", "offset", "next_offset", "returned_pair_count", "pairs_truncated", null),
            new PagingRule("items", "offset", "next_offset", "returned_item_count", "truncated", "filtered_item_count"),
        };

        private sealed class PagingRule
        {
            internal readonly string ArrayField;
            internal readonly string OffsetField;
            internal readonly string NextOffsetField;
            internal readonly string CountField;
            internal readonly string MoreField;
            internal readonly string RequiredField;

            internal PagingRule(string arrayField, string offsetField, string nextOffsetField, string countField, string moreField, string requiredField)
            {
                ArrayField = arrayField;
                OffsetField = offsetField;
                NextOffsetField = nextOffsetField;
                CountField = countField;
                MoreField = moreField;
                RequiredField = requiredField;
            }
        }

        internal static bool TrimLargestArray(JToken token)
        {
            var largest = FindLargestArray(token);
            if (largest == null || largest.Count == 0)
                return false;

            var removeCount = Math.Max(1, largest.Count / 2);
            for (var index = 0; index < removeCount && largest.Count > 0; index++)
                largest.RemoveAt(largest.Count - 1);

            MarkArrayAsTruncated(token as JObject, largest);

            return true;
        }

        private static void MarkArrayAsTruncated(JObject payload, JArray array)
        {
            if (payload == null || array == null)
                return;

            var property = array.Parent as JProperty;
            var fieldName = property == null ? string.Empty : property.Name;
            if (string.IsNullOrWhiteSpace(fieldName))
                return;

            var fields = payload["truncated_fields"] as JArray;
            if (fields == null)
            {
                fields = new JArray();
                payload["truncated_fields"] = fields;
            }
            if (!fields.Any(item => string.Equals((string)item, fieldName, StringComparison.OrdinalIgnoreCase)))
                fields.Add(fieldName);

            if (!ReferenceEquals(property.Parent, payload))
                return;

            if (string.Equals(fieldName, "groups", StringComparison.OrdinalIgnoreCase))
            {
                payload["groups_truncated"] = true;
                payload["returned_group_count"] = array.Count;
                var offset = payload.Value<int?>("group_offset").GetValueOrDefault();
                payload["has_more_groups"] = true;
                payload["next_group_offset"] = offset + array.Count;
            }
            else
            {
                var rule = FindPagingRule(payload, fieldName);
                if (rule == null)
                {
                    // No cursor to repair (a report's next_result_offset counts processed results), but the
                    // returned count must still describe the rows actually sent.
                    var singular = fieldName.EndsWith("s", StringComparison.Ordinal) ? fieldName.Substring(0, fieldName.Length - 1) : fieldName;
                    if (payload.Property("returned_" + singular + "_count") != null)
                        payload["returned_" + singular + "_count"] = array.Count;
                    return;
                }

                if (payload.Property(rule.CountField) != null)
                    payload[rule.CountField] = array.Count;
                var offset = payload.Value<int?>(rule.OffsetField).GetValueOrDefault();
                payload[rule.NextOffsetField] = offset + array.Count;
                payload[rule.MoreField] = true;
            }
        }

        private static PagingRule FindPagingRule(JObject payload, string fieldName)
        {
            return PagingRules.FirstOrDefault(rule =>
                string.Equals(rule.ArrayField, fieldName, StringComparison.OrdinalIgnoreCase)
                && (rule.RequiredField == null || payload.Property(rule.RequiredField) != null));
        }

        private static JArray FindLargestArray(JToken token)
        {
            JArray largest = null;
            FindLargestArray(token, token as JObject, ref largest);
            return largest;
        }

        private static void FindLargestArray(JToken token, JObject payload, ref JArray largest)
        {
            if (token == null)
                return;

            var array = token as JArray;
            if (array != null)
            {
                var property = array.Parent as JProperty;
                if (property != null && string.Equals(property.Name, "truncated_fields", StringComparison.OrdinalIgnoreCase))
                    return;

                var isPaged = payload != null && property != null
                    && ReferenceEquals(property.Parent, payload)
                    && (FindPagingRule(payload, property.Name) != null
                        || (string.Equals(property.Name, "groups", StringComparison.OrdinalIgnoreCase)
                            && payload.Property("next_group_offset") != null));
                var minimumCount = isPaged ? 1 : 0;
                if (array.Count > minimumCount && (largest == null || array.Count > largest.Count))
                    largest = array;
            }

            foreach (var child in token.Children())
                FindLargestArray(child, payload, ref largest);
        }
    }
}
