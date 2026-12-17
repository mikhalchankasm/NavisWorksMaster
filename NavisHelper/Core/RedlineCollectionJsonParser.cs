using System;
using Newtonsoft.Json.Linq;

namespace NavisHelper.Core
{
    internal static class RedlineCollectionJsonParser
    {
        // Shared by auditing and the writable-redline sanitizer; keep unknown storage types intact.
        internal static JObject Parse(string json, bool audit = false)
        {
            if (audit)
            {
                using (var reader = new Newtonsoft.Json.JsonTextReader(new System.IO.StringReader(json)))
                    while (reader.Read())
                        if (reader.TokenType == Newtonsoft.Json.JsonToken.Comment ||
                            ((reader.TokenType == Newtonsoft.Json.JsonToken.PropertyName || reader.TokenType == Newtonsoft.Json.JsonToken.String)
                                && reader.QuoteChar != '"'))
                            throw new ArgumentException("Invalid redline JSON.", nameof(json));
            }
            var root = audit ? JObject.Parse(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error }) : JObject.Parse(json);
            if (!string.Equals((string)root["Type"], "RedlineCollection", StringComparison.Ordinal))
                throw new ArgumentException("Redline JSON must have Type=RedlineCollection.", nameof(json));
            if (!(root["Values"] is JArray))
                throw new ArgumentException("Redline JSON must contain a Values array.", nameof(json));
            return root;
        }
    }
}
