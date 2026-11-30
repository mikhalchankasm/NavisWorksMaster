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
    private const int BudgetBytes = 67200;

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
    // deliberate parameter change updates it. Last updated for #584: added
    // insulationDuplicateAction, excludeNameContains, duplicateStatus, duplicateComment
    // to clash_group_by_rules.
    private const string SchemaShapeSha256 = "6C30AE50D850D04750B44F59D5211BB902F213B0613C14DBEADD88CB10B4FF8C";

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
