using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// The clash_* family is the largest part of tools/list (31 tools, about 38 % of the
// catalogue). Its descriptions were rewritten for brevity; this budget keeps them
// from growing back. Only descriptions may change: names, types, required lists,
// defaults and enums are pinned by the catalogue and schema tests.
[Collection("MCP stdio")]
public sealed class ClashToolDescriptionBudgetTests
{
    // Served (compacted) bytes of every clash_* tool before the rewrite: 74979 (31 tools).
    // Updated to 67200 when clash_group_by_rules (#558) became the 32nd clash_* tool.
    // #979 adds two nullable number inputs and documents their effect on context.
    // #1080 adds one optional string and documents match preview semantics.
    // #1128 adds a four-field side pair and its preview digest (68,117 served bytes).
    // #1129 adds a BEP review object with nested rule IDs, predicates, approval and preview fields.
    private const int BudgetBytes = 67200 + 3 * 160 + 480 + 960;

    [Fact]
    public async Task ClashFamilyFitsItsDescriptionBudget()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var client = await McpCatalogResourceTests.ConnectAsync("all", false, timeout.Token);
        var tools = (await client.ListToolsAsync(cancellationToken: timeout.Token))
            .Where(tool => tool.Name.StartsWith("clash_", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(32, tools.Count);
        var bytes = tools.Sum(tool => Encoding.UTF8.GetByteCount(
            JsonSerializer.Serialize(tool.ProtocolTool, McpJsonUtilities.DefaultOptions)));
        Assert.True(bytes <= BudgetBytes, $"clash_* tools take {bytes} bytes; the budget is {BudgetBytes}.");
    }

    // SHA-256 of every clash_* input schema with all "description" members removed,
    // tools ordered by name. A rewrite of descriptions must leave it unchanged; a
    // deliberate parameter change updates it. #963 adds checkpointEveryNTests
    // and recoverCheckpointId to clash_run_batch. The two optional side transparencies
    // are pinned explicitly below; the hash continues to pin every pre-existing field.
    private const string SchemaShapeSha256 = "4C08C9665EF8AD0FC11917FFA466DF961449C9659F9FFB712E1D85E379EFA516";

    [Fact]
    public async Task RewriteChangesDescriptionsOnly()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var client = await McpCatalogResourceTests.ConnectAsync("all", false, timeout.Token);
        var shapes = new JsonObject();
        foreach (var tool in (await client.ListToolsAsync(cancellationToken: timeout.Token))
                     .Where(tool => tool.Name.StartsWith("clash_", StringComparison.Ordinal))
                     .OrderBy(tool => tool.Name, StringComparer.Ordinal))
        {
            var schema = JsonNode.Parse(tool.ProtocolTool.InputSchema.GetRawText())!;
            StripDescriptions(schema);
            if (tool.Name == "clash_group_custom")
            {
                // Pin the new optional pair selectors before comparing all pre-existing schema fields.
                var properties = schema["properties"]!.AsObject();
                var pair = properties["propertyPair"]!["properties"]!.AsObject();
                Assert.Equal(new[] { "categoryA", "categoryB", "propertyA", "propertyB" }, pair.Select(p => p.Key).Order());
                foreach (var field in pair)
                    Assert.Contains("\"string\"", field.Value!["type"]!.ToJsonString(), StringComparison.Ordinal);
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse("{\"type\":\"string\"}"), properties["expectedPlanSha256"]));
                foreach (var name in new[] { "propertyPair", "expectedPlanSha256" })
                {
                    Assert.DoesNotContain(schema["required"]?.AsArray() ?? new JsonArray(), node => node?.GetValue<string>() == name);
                    properties.Remove(name);
                }
            }
            if (tool.Name == "clash_set_status")
            {
                var fields = schema["properties"]!.AsObject();
                var bep = fields["bep"]!["properties"]!.AsObject();
                Assert.Equal(new[] { "authorizedRuleIds", "previewToken", "rules", "toleranceMm" }, bep.Select(p => p.Key).Order());
                var rule = bep["rules"]!["items"]!["properties"]!.AsObject();
                Assert.Equal(new[] { "id", "item1Name", "item2Name", "reason", "status" }, rule.Select(p => p.Key).Order());
                Assert.DoesNotContain(schema["required"]?.AsArray() ?? new JsonArray(), n => n?.GetValue<string>() == "bep");
                fields.Remove("bep");
            }
            if (tool.Name == "clash_isolate_result")
            {
                var properties = schema["properties"]!.AsObject();
                foreach (var name in new[] { "transparencyA", "transparencyB" })
                {
                    Assert.True(JsonNode.DeepEquals(JsonNode.Parse("{\"type\":[\"number\",\"null\"]}"), properties[name]),
                        name + " must remain an optional nullable number without a non-null default.");
                    Assert.DoesNotContain(schema["required"]?.AsArray() ?? new JsonArray(), node => node?.GetValue<string>() == name);
                    properties.Remove(name);
                }
            }
            shapes[tool.Name] = schema;
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(shapes.ToJsonString())));
        Assert.True(SchemaShapeSha256 == hash, "clash_* schema shape changed (hash " + hash + "). If a parameter was added or changed on purpose, update SchemaShapeSha256.");
    }

    private static void StripDescriptions(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            obj.Remove("description");
            foreach (var (_, child) in obj.ToList())
                StripDescriptions(child);
        }
        else if (node is JsonArray array)
        {
            foreach (var child in array)
                StripDescriptions(child);
        }
    }

    [Fact]
    public async Task EveryClashToolAndParameterKeepsADescription()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var client = await McpCatalogResourceTests.ConnectAsync("all", false, timeout.Token);
        var missing = new List<string>();
        foreach (var tool in (await client.ListToolsAsync(cancellationToken: timeout.Token))
                     .Where(tool => tool.Name.StartsWith("clash_", StringComparison.Ordinal)))
        {
            if (string.IsNullOrWhiteSpace(tool.Description))
                missing.Add(tool.Name);
            var properties = JsonNode.Parse(tool.ProtocolTool.InputSchema.GetRawText())!["properties"]?.AsObject();
            foreach (var (name, node) in properties ?? new JsonObject())
            {
                // instanceId and navisworksVersion are explained once in the server instructions (#336).
                if (name is "instanceId" or "navisworksVersion")
                    continue;
                if (string.IsNullOrWhiteSpace(node?["description"]?.GetValue<string>()))
                    missing.Add(tool.Name + "." + name);
            }
        }

        Assert.True(missing.Count == 0, "no description: " + string.Join(", ", missing));
    }
}
