using System.Text.Json;
using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashIgnoreRuleTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static List<ClashIgnoreRule> DeserializeRules(string json)
    {
        return JsonSerializer.Deserialize<List<ClashIgnoreRule>>(json, JsonOptions);
    }

    [Fact]
    public void TryParsePayload_ValidJson_ReturnsRules()
    {
        var json = """[{"Name":"PipeInsul","TestNamePattern":"*MEP*","ItemAContains":["Pipe"],"Reason":"Allowed"}]""";

        var ok = ClashIgnoreRulePayloadRules.TryParsePayload(json, DeserializeRules!, out var rules, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.NotNull(rules);
        var rule = Assert.Single(rules);
        Assert.Equal("PipeInsul", rule.Name);
        Assert.Equal("*MEP*", rule.TestNamePattern);
        Assert.Equal("Allowed", rule.Reason);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{not-json")]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("[{}]")]
    [InlineData("""[{"Name":"NoPattern","ItemAContains":["Pipe"]}]""")]
    [InlineData("""[{"Name":"NoFilters","TestNamePattern":"*"}]""")]
    [InlineData("""[{"TestNamePattern":"*","ItemAContains":["Pipe"]}]""")]
    public void TryParsePayload_CorruptOrEmptyRulePayloads_ReturnErrorWithRecoveryHint(string payload)
    {
        var ok = ClashIgnoreRulePayloadRules.TryParsePayload(payload, DeserializeRules!, out var rules, out var error);

        Assert.False(ok);
        Assert.Null(rules);
        Assert.NotNull(error);
        Assert.Contains("action=reset", error);
        Assert.Contains(ClashIgnoreRulePayloadRules.DataViewpointPath, error);
    }

    [Theory]
    [InlineData("list", true)]
    [InlineData("ADD", true)]
    [InlineData(" remove ", true)]
    [InlineData("reset", true)]
    [InlineData("clear", false)]
    [InlineData("", false)]
    public void ActionValidation_SupportsListAddRemoveAndReset(string raw, bool expectedValid)
    {
        var normalized = ClashIgnoreRulePayloadRules.NormalizeAction(raw);
        Assert.Equal(expectedValid, ClashIgnoreRulePayloadRules.IsValidAction(normalized));
    }

    [Fact]
    public void AddRunSkipWarning_DeduplicatesAcrossBatchTestsAndIncludesRecoveryHint()
    {
        var warnings = new List<string>();
        var addedCount = 0;
        for (var i = 0; i < 10; i++)
        {
            if (ClashIgnoreRulePayloadRules.AddRunSkipWarning(warnings, "Invalid JSON.", out _))
                addedCount++;
        }

        Assert.Equal(1, addedCount);
        var single = Assert.Single(warnings);
        Assert.Contains("action=reset", single);
        Assert.Contains(ClashIgnoreRulePayloadRules.DataViewpointPath, single);
        Assert.Equal(single, ClashIgnoreRulePayloadRules.FormatRunSkipWarning("Invalid JSON."));
        Assert.DoesNotContain("Test_", single, StringComparison.Ordinal);
    }

    [Fact]
    public void WithRecoveryHint_AppendsResetInstructionsEvenWhenViewpointPathIsMentioned()
    {
        var message = ClashIgnoreRulePayloadRules.WithRecoveryHint(
            "Could not read " + ClashIgnoreRulePayloadRules.DataViewpointPath + ".");

        Assert.Contains("action=reset", message);
        Assert.Contains(ClashIgnoreRulePayloadRules.DataViewpointPath, message);
    }
}
