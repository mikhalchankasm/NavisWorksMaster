using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using Xunit;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace NavisHelper.McpServer.Tests;

public sealed class ClashCommentFilterTests
{
    [Fact]
    public void SearchDoesNotSplitSurrogatePairs()
    {
        var tail = new string('y', 600);
        var first = "😀" + new string('x', 498) + "A" + tail;
        var last = new string('x', 499) + "A" + new string('x', 499) + "😀" + tail;
        var results = Select([Comment(first), Comment(last)], "a");
        Assert.Equal(2, results.Comments.Count);
        foreach (var row in results.Comments)
        {
            Assert.Contains("A", row.Body);
            Assert.DoesNotContain("�", System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(row.Body)));
        }
    }

    private const string Prefix = "[NavisHelper Ignore] ";
    private static ClashCommentInfo Comment(string body) => new()
    {
        Body = body, Author = "Reviewer", Status = "Active", CreatedUtc = "2026-12-25T00:00:00Z"
    };
    private static ClashCommentSelectionResult Select(List<ClashCommentInfo> comments, string filter = null) =>
        ClashCommentSelection.Select(comments, Prefix, 20, 1000, filter);

    [Fact]
    public void FindsOldCyrillicMatchBeyond1000AndExcludesNonmatchingAndInternalComments()
    {
        var old = Comment(new string('x', 1500) + "ПРОВЕРИТЬ воздуховод" + new string('y', 1500));
        var comments = new List<ClashCommentInfo> { old, Comment(Prefix.ToUpperInvariant() + "проверить") };
        comments.AddRange(Enumerable.Range(0, 25).Select(i => Comment("No match " + i)));
        comments.Add(Comment(" \t"));
        comments.Add(null);
        var result = Select(comments, "проверить");
        var preview = Assert.Single(result.Comments);
        Assert.Equal(26, result.TotalCount);
        Assert.Equal(1, result.MatchedCount);
        Assert.True(result.Truncated);
        Assert.Contains("ПРОВЕРИТЬ", preview.Body, StringComparison.Ordinal);
        Assert.InRange(preview.Body.Length, 1, 1000);
        Assert.Equal(old.Author, preview.Author);
        Assert.Equal(old.Status, preview.Status);
        Assert.Equal(old.CreatedUtc, preview.CreatedUtc);
        Assert.Equal(3020, old.Body.Length); // Source body is unchanged.
    }

    [Fact]
    public void BoundsApplyToMatchingCommentsAndReportBothCounts()
    {
        var comments = Enumerable.Range(0, 25).Select(i => Comment("target " + i)).ToList();
        comments.Add(Comment("Other body"));
        var result = Select(comments, "TARGET");
        Assert.Equal(26, result.TotalCount);
        Assert.Equal(25, result.MatchedCount);
        Assert.Equal(20, result.Comments.Count);
        Assert.Equal("target 5", result.Comments[0].Body);
        Assert.Equal("target 24", result.Comments[^1].Body);
        Assert.True(result.Truncated);
        var noMatch = Select(comments, "missing");
        Assert.Equal(26, noMatch.TotalCount);
        Assert.Equal(0, noMatch.MatchedCount);
        Assert.Empty(noMatch.Comments);
        Assert.False(noMatch.Truncated);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void OmittedNullOrEmptyPreservesUnfilteredSelection(string filter)
    {
        var comments = Enumerable.Range(0, 25).Select(i => Comment("comment " + i)).ToList();
        comments.Add(Comment(new string('x', 1500)));
        comments.Add(Comment(Prefix + "hidden"));
        var expected = ClashCommentSelection.Select(comments, Prefix, 20, 1000);
        var actual = Select(comments, filter);
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual));
        Assert.Equal(26, actual.TotalCount);
        Assert.Equal(20, actual.Comments.Count);
        Assert.Equal(new string('x', 999) + "…", actual.Comments[^1].Body);
        Assert.True(actual.Truncated);
    }

    [Fact]
    public void LiteralBodySearchPreservesSpacesAndDoesNotSearchMetadata()
    {
        var comments = new List<ClashCommentInfo> { Comment("a.b [x] ? *"), Comment("axb"), Comment("a.b") };
        Assert.Equal("a.b [x] ? *", Assert.Single(Select(comments, " [x] ? *").Comments).Body);
        Assert.Equal(2, Select(comments, "a.b").MatchedCount);
        Assert.Empty(Select(comments, "Reviewer").Comments);
        Assert.Empty(Select(comments, "Active").Comments);
        Assert.Empty(Select(null, "x").Comments);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("\r\n\t")]
    [InlineData("\u00a0")]
    public void WhitespaceOnlyIsRejected(string filter) =>
        Assert.Throws<ArgumentException>(() => Select([], filter));

    [Fact]
    public void MaximumFilterAndPreviewBoundsAreEnforced()
    {
        var filter = new string('Ж', 256);
        var comments = new List<ClashCommentInfo> { Comment(new string('x', 1600) + filter) };
        var result = Select(comments, filter.ToLowerInvariant());
        Assert.Contains(filter, Assert.Single(result.Comments).Body, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => Select(comments, filter + "x"));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClashCommentSelection.Select(comments, Prefix, -1, 1000, filter));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClashCommentSelection.Select(comments, Prefix, 20, 255, filter));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClashCommentSelection.Select(comments, Prefix, 20, 0));
        var exact = ClashCommentSelection.Select(comments, Prefix, 1, 256, filter);
        Assert.Equal(filter, Assert.Single(exact.Comments).Body);
        var zero = ClashCommentSelection.Select(comments, Prefix, 0, 1000, filter);
        Assert.Empty(zero.Comments);
        Assert.Equal(1, zero.MatchedCount);
        Assert.True(zero.Truncated);
    }

    [Fact]
    public void SchemaAndHostWireCarryOptionalFilterAndExplicitCompatibilityEcho()
    {
        var method = McpReadOnlyMode.RegisteredToolMethods().Single(m => m.Name == "ClashListResults");
        var tool = McpServerTool.Create(method, _ => throw new InvalidOperationException("not invoked"));
        var schema = JsonNode.Parse(tool.ProtocolTool.InputSchema.GetRawText())!;
        var property = schema["properties"]!["commentContains"]!;
        Assert.Equal("string", property["type"]!.GetValue<string>());
        Assert.Equal("", property["default"]!.GetValue<string>());
        Assert.DoesNotContain("commentContains", schema["required"]?.AsArray().Select(x => x!.GetValue<string>()) ?? []);
        var request = new ClashListResultsRequest { CommentContains = "Проверить" };
        var options = HostBridgeClient.RequestJsonOptions;
        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(request, options));
        Assert.Equal(request.CommentContains, wire.RootElement.GetProperty("comment_contains").GetString());
        var hostJson = JsonConvert.SerializeObject(new ClashListResultsResponse { CommentContains = request.CommentContains },
            new JsonSerializerSettings { ContractResolver = new DefaultContractResolver { NamingStrategy = new SnakeCaseNamingStrategy() } });
        var response = JsonSerializer.Deserialize<ClashListResultsResponse>(hostJson, options)!;
        HostBridgeClient.ValidateClashCommentFilterResponse(request, response);
        foreach (var echo in new[] { null, "", "other", "проверить" })
        {
            var error = Assert.Throws<HostCallException>(() => HostBridgeClient.ValidateClashCommentFilterResponse(
                request, new ClashListResultsResponse { CommentContains = echo }));
            Assert.Equal(ErrorCodes.SchemaViolation, error.ErrorCode);
            Assert.Contains("Update the NavisHelper host", error.Message, StringComparison.Ordinal);
        }
        HostBridgeClient.ValidateClashCommentFilterResponse(new ClashListResultsRequest(), new ClashListResultsResponse());
        HostBridgeClient.ValidateClashCommentFilterResponse(new ClashListResultsRequest { CommentContains = "" }, new ClashListResultsResponse());
    }

    [Fact]
    public void HostWiringPreservesTraversalBeforeSearchAndFailsOnUnreadableBodies()
    {
        var services = Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services");
        var listing = File.ReadAllText(Path.Combine(services, "DocumentCommandService.Clash.Listing.cs"));
        var search = listing.IndexOf("ReadClashComments(resultBySummary[row], request.CommentContains)", StringComparison.Ordinal);
        foreach (var before in new[] { "resultIndex++;", "row.ResultHandle =", "response.TotalResultCount++;",
            "if (!includeIgnored && row.Ignored)", "!MatchesClashStatusFilter(statusFilters, row.Status)" })
            Assert.InRange(listing.IndexOf(before, StringComparison.Ordinal), 0, search - 1);
        foreach (var after in new[] { "response.MatchedResultCount++;", "filter.Excludes(", "filter.KeepPair(",
            "ClashResultDeduper.Dedupe(", "SortClashResultSummaries(", "CreateLimitPage(resultOffset", "PopulateClashResultItemContext(" })
            Assert.True(listing.IndexOf(after, StringComparison.Ordinal) > search, after);
        Assert.Contains("request.IncludeComments == true && !searchComments", listing, StringComparison.Ordinal);
        Assert.Contains("row.MatchingCommentCount = comments.MatchedCount;", listing, StringComparison.Ordinal);
        var reader = File.ReadAllText(Path.Combine(services, "ClashReportService.DataSupport.cs"));
        Assert.Contains("var body = searching ? comment.Body : SafeString(() => comment.Body)", reader, StringComparison.Ordinal);
        Assert.Contains("if (searching)\n                    throw new AgentCommandException(ErrorCodes.CommandFailed,",
            reader.Replace("\r\n", "\n"), StringComparison.Ordinal);
        Assert.Contains("IgnoreCommentPrefix, 20, 1000, commentContains)", reader, StringComparison.Ordinal);
        var bridge = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper.McpServer", "Services", "HostBridgeClient.Commands.cs"));
        Assert.Contains("ValidateClashCommentFilterResponse(request, response);", bridge, StringComparison.Ordinal);
        var tools = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper.McpServer", "Tools", "NavisworksClashListingTools.cs"));
        Assert.Contains("CommentContains = commentContains,", tools, StringComparison.Ordinal);
    }
}
