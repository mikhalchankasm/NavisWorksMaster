using System.Text.Json;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.McpServer.Services;

internal sealed partial class HostBridgeClient
{
    private static McpErrorContractItem Error(string errorCode, string meaning, string recommendedAction, bool retryable)
    {
        return new McpErrorContractItem
        {
            ErrorCode = errorCode,
            Meaning = meaning,
            RecommendedAction = recommendedAction,
            Retryable = retryable,
        };
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        return new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        };
    }
}
