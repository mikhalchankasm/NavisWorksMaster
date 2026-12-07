using System;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace NavisHelper.Agent.Host
{
    internal static class HostReplyArrayTrimmer
    {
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
                var singular = GetSingularName(fieldName);
                var nextOffsetField = "next_" + singular + "_offset";
                if (payload.Property(nextOffsetField) == null)
                    return;

                var returnedCountField = "returned_" + singular + "_count";
                if (payload.Property(returnedCountField) != null)
                    payload[returnedCountField] = array.Count;
                var offset = payload.Value<int?>(singular + "_offset").GetValueOrDefault();
                payload[nextOffsetField] = offset + array.Count;
                payload["has_more_" + fieldName] = true;
            }
        }

        private static string GetSingularName(string fieldName)
        {
            return fieldName.EndsWith("s", StringComparison.Ordinal) ? fieldName.Substring(0, fieldName.Length - 1) : fieldName;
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
                    && payload.Property("next_" + GetSingularName(property.Name) + "_offset") != null;
                var minimumCount = isPaged ? 1 : 0;
                if (array.Count > minimumCount && (largest == null || array.Count > largest.Count))
                    largest = array;
            }

            foreach (var child in token.Children())
                FindLargestArray(child, payload, ref largest);
        }
    }
}
