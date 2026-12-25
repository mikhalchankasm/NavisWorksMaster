using System;
using System.Collections.Generic;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace NavisHelper.Core
{
    internal static class RedlineJsonSanitizer
    {
        private const string EmptyCollection = "{\"Type\":\"RedlineCollection\",\"Version\":1,\"Values\":[]}";

        public static int SetSupportedRedlines(Autodesk.Navisworks.Api.View view, string json, ICollection<string> warnings)
        {
            if (view == null)
                throw new ArgumentNullException(nameof(view));
            var filtered = FilterUnsupportedTypes(json, warnings);
            view.SetRedlines(filtered);
            return (JObject.Parse(filtered)["Values"] as JArray)?.Count ?? 0;
        }

        internal static JObject ParseCollection(string json)
        {
            using (var source = new System.IO.StringReader(json))
            using (var reader = new JsonTextReader(source) { DateParseHandling = DateParseHandling.None })
            {
                var collection = JObject.Load(reader);
                if (reader.Read()) throw new JsonReaderException("Unexpected data after redline collection.");
                return collection;
            }
        }

        public static string FilterUnsupportedTypes(string json, ICollection<string> warnings)
        {
            if (string.IsNullOrWhiteSpace(json))
                return EmptyCollection;

            var root = ParseCollection(json);
            if (!string.Equals((string)root["Type"], "RedlineCollection", StringComparison.Ordinal))
                throw new ArgumentException("Redline JSON must have Type=RedlineCollection.", nameof(json));
            var sourceValues = root["Values"] as JArray;
            if (sourceValues == null)
                throw new ArgumentException("Redline JSON must contain a Values array.", nameof(json));

            var filteredValues = new JArray();
            var warnedTypes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var token in sourceValues)
            {
                var item = token as JObject;
                var type = item == null ? string.Empty : (string)item["Type"];
                if (item != null && RedlineTypeWhitelistHelper.IsSupportedForSetRedlines(type))
                {
                    filteredValues.Add(item.DeepClone());
                    continue;
                }

                var label = string.IsNullOrWhiteSpace(type) ? "<missing>" : type;
                if (warnings != null && warnedTypes.Add(label))
                    warnings.Add("Skipped unsupported SetRedlines primitive type: " + label + ". Supported types are RedlineLine, RedlineEllipse, and RedlineText.");
            }

            root["Values"] = filteredValues;
            return root.ToString(Formatting.None);
        }
    }
}
