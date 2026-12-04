using System;
using System.IO;
using System.Text;
using NavisHelper.Agent.Host;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class HostRequestJsonParserTests
{
    private sealed class DatePayloadDto
    {
        public string RawTimestamp { get; set; }
        public string UtcTimestamp { get; set; }
        public string OffsetTimestamp { get; set; }
        public DateTime? ParsedUtc { get; set; }
    }

    [Fact]
    public void ParseRequestObject_PreservesIsoDateLikeStringsVerbatimThroughToObject()
    {
        const string isoLocal = "2024-05-01T10:00:00";
        const string isoUtc = "2024-05-01T10:00:00Z";
        const string isoOffset = "2024-05-01T10:00:00+03:00";
        var requestJson =
            "{" +
            "\"protocol_version\":\"1\"," +
            "\"request_id\":\"req-1\"," +
            "\"command\":\"find_items\"," +
            "\"payload\":{" +
            "\"raw_timestamp\":\"" + isoLocal + "\"," +
            "\"utc_timestamp\":\"" + isoUtc + "\"," +
            "\"offset_timestamp\":\"" + isoOffset + "\"," +
            "\"parsed_utc\":\"" + isoUtc + "\"" +
            "}" +
            "}";

        var root = HostRequestJsonParser.ParseRequestObject(requestJson);
        var payloadToken = root["payload"];
        Assert.NotNull(payloadToken);
        Assert.Equal(JTokenType.String, payloadToken!["raw_timestamp"]!.Type);
        Assert.Equal(JTokenType.String, payloadToken["utc_timestamp"]!.Type);
        Assert.Equal(JTokenType.String, payloadToken["offset_timestamp"]!.Type);

        var serializer = JsonSerializer.Create(HostRequestJsonParser.CreateJsonSettings());
        var dto = payloadToken.ToObject<DatePayloadDto>(serializer);
        Assert.NotNull(dto);
        Assert.Equal(isoLocal, dto!.RawTimestamp);
        Assert.Equal(isoUtc, dto.UtcTimestamp);
        Assert.Equal(isoOffset, dto.OffsetTimestamp);
        Assert.Equal(new DateTime(2024, 5, 1, 10, 0, 0, DateTimeKind.Utc), dto.ParsedUtc);
    }

    [Fact]
    public void ParseRequestObject_RejectsJsonExceedingMaxDepth()
    {
        var depth = HostRequestJsonParser.MaxRequestJsonDepth + 2;
        var builder = new StringBuilder();
        for (var i = 0; i < depth; i++)
            builder.Append("{\"a\":");
        builder.Append('1');
        for (var i = 0; i < depth; i++)
            builder.Append('}');

        Assert.Throws<JsonReaderException>(() => HostRequestJsonParser.ParseRequestObject(builder.ToString()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("[1,2,3]")]
    [InlineData("null")]
    [InlineData("{\"a\":1} {\"b\":2}")]
    public void ParseRequestObject_RejectsEmptyNonObjectOrTrailingContent(string json)
    {
        Assert.Throws<JsonReaderException>(() => HostRequestJsonParser.ParseRequestObject(json));
    }

    [Fact]
    public void AgentHostTransport_UsesHostRequestJsonParser()
    {
        var transportPath = Path.Combine(
            RepositoryPaths.Root,
            "NavisHelper",
            "Agent",
            "Host",
            "AgentHostService.Transport.cs");
        var source = File.ReadAllText(transportPath);

        Assert.Contains("HostRequestJsonParser.ParseRequestObject(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("JObject.Parse(", source, StringComparison.Ordinal);
    }
}
