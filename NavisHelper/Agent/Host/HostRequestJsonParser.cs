using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace NavisHelper.Agent.Host
{
    internal static class HostRequestJsonParser
    {
        internal const int MaxRequestJsonDepth = 64;

        internal static JsonSerializerSettings CreateJsonSettings()
        {
            return new JsonSerializerSettings
            {
                ContractResolver = new DefaultContractResolver
                {
                    NamingStrategy = new SnakeCaseNamingStrategy(),
                },
                NullValueHandling = NullValueHandling.Ignore,
                DateParseHandling = DateParseHandling.None,
                MaxDepth = MaxRequestJsonDepth,
            };
        }

        internal static JObject ParseRequestObject(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new JsonReaderException("Request JSON must not be empty.");

            using (var stringReader = new StringReader(json))
            using (var reader = new JsonTextReader(stringReader)
            {
                DateParseHandling = DateParseHandling.None,
                MaxDepth = MaxRequestJsonDepth,
            })
            {
                var root = JObject.Load(reader);
                while (reader.Read())
                {
                    if (reader.TokenType != JsonToken.Comment)
                        throw new JsonReaderException("Unexpected content after the request JSON object.");
                }

                return root;
            }
        }
    }
}
