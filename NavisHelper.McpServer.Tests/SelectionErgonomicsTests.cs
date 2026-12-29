using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using NavisHelper.Agent.Contracts;
using NavisHelper.McpServer.Services;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #357, found in real modelling work:
// - nothing could clear the selection: select_items([]) failed, and the selection
//   highlight then covered the colours in capture_current_view;
// - hide_selected cleared the selection, so the next unhide_selected failed with
//   no_selection, while hide_unselected and unhide_selected keep theirs.
public sealed class SelectionErgonomicsTests
{
    [Fact]
    public void AnEmptyRequestStillFailsButPointsAtClear()
    {
        var error = SelectItemsRules.DescribeError(new SelectItemsRequest());
        Assert.NotNull(error);
        Assert.StartsWith("At least one match handle is required.", error, StringComparison.Ordinal);
        Assert.Contains("clear=true", error, StringComparison.Ordinal);
    }

    [Fact]
    public void ClearTakesNoHandles()
    {
        var error = SelectItemsRules.DescribeError(new SelectItemsRequest { Clear = true, MatchHandles = new List<string> { "h1" } });
        Assert.NotNull(error);
        Assert.Contains("clear=true", error, StringComparison.Ordinal);
        Assert.Contains("matchHandles", error, StringComparison.Ordinal);

        Assert.Null(SelectItemsRules.DescribeError(new SelectItemsRequest { Clear = true }));
        Assert.Null(SelectItemsRules.DescribeError(new SelectItemsRequest { MatchHandles = new List<string> { "h1" } }));
    }

    [Fact]
    public void OnlyStaleHandles_AreAnError_ThatNamesThemAndSaysNothingChanged()
    {
        static SelectItemsHandleResult Result(string handle, string status) => new() { MatchHandle = handle, Status = status };

        var error = SelectItemsRules.DescribeAllStale(Enumerable.Range(1, 7)
            .Select(index => Result("h" + index, SelectHandleStatuses.Stale)).ToList());
        Assert.NotNull(error);
        Assert.Contains("h1, h2, h3, h4, h5 and 2 more", error, StringComparison.Ordinal);
        Assert.Contains("selection was not changed", error, StringComparison.Ordinal);
        Assert.Contains("h1: It expired. The selection", SelectItemsRules.DescribeAllStale(
            new List<SelectItemsHandleResult> { Result("h1", SelectHandleStatuses.Stale) }, "It expired."), StringComparison.Ordinal);

        Assert.Null(SelectItemsRules.DescribeAllStale(new List<SelectItemsHandleResult>()));
        Assert.Null(SelectItemsRules.DescribeAllStale(new List<SelectItemsHandleResult>
        {
            Result("old", SelectHandleStatuses.Stale), Result("live", SelectHandleStatuses.Selected),
        }));
    }

    [Fact]
    public void SelectItems_ChecksForStaleHandles_BeforeItTouchesTheSelection()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "DocumentCommandService.SelectionQueries.cs"));
        var check = source.IndexOf("SelectItemsRules.DescribeAllStale(response.Results, firstStaleReason)", StringComparison.Ordinal);
        Assert.True(check >= 0);
        // Both statuses are recorded in the same method, ahead of the check.
        var method = source[source.LastIndexOf("public SelectItemsResponse ", check, StringComparison.Ordinal)..check];
        Assert.Contains("Status = SelectHandleStatuses.Selected", method, StringComparison.Ordinal);
        Assert.Contains("Status = SelectHandleStatuses.Stale", method, StringComparison.Ordinal);
        Assert.Contains("ErrorCodes.StaleMatchReference, allStaleError", source, StringComparison.Ordinal);
        Assert.True(check < source.IndexOf("document.CurrentSelection.CopyFrom(merged)", StringComparison.Ordinal));
    }

    [Fact]
    public void ContractsCarryTheNewFields()
    {
        Assert.True(new SelectItemsResponse { Cleared = true }.Cleared);
        Assert.True(new CaptureCurrentViewRequest { HideSelectionHighlight = true }.HideSelectionHighlight);
        Assert.True(new CaptureCurrentViewResponse { SelectionHighlightHidden = true }.SelectionHighlightHidden);
        Assert.True(new CaptureCurrentViewRequest { HideOverlays = true }.HideOverlays);
        Assert.True(new CaptureCurrentViewResponse { OverlaysHidden = true }.OverlaysHidden);
    }

    [Theory]
    [InlineData("SelectItems", "clear")]
    [InlineData("CaptureCurrentView", "hideSelectionHighlight")]
    [InlineData("CaptureCurrentView", "hideOverlays")]
    public void TheToolsExposeAnOptInFlag(string methodName, string parameter)
    {
        var schema = ToolSchema(methodName, out _);
        Assert.Equal("boolean", schema["properties"]![parameter]!["type"]!.GetValue<string>());
        Assert.False(schema["properties"]![parameter]!["default"]!.GetValue<bool>());
    }

    [Fact]
    public void HideSelectedSaysTheSelectionIsKept()
    {
        ToolSchema("HideSelected", out var description);
        Assert.Contains("selection is kept", description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ThePluginUsesTheRuleAndKeepsTheSelection()
    {
        var services = Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services");
        var queries = File.ReadAllText(Path.Combine(services, "DocumentCommandService.SelectionQueries.cs"));
        Assert.Contains("SelectItemsRules.DescribeError(", queries, StringComparison.Ordinal);

        var visibility = File.ReadAllText(Path.Combine(services, "DocumentCommandService.Visibility.cs"));
        var start = visibility.IndexOf("public HideSelectedResponse HideSelected(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = visibility.IndexOf("\n        public ", start + 1, StringComparison.Ordinal);
        var hideSelected = end > start ? visibility.Substring(start, end - start) : visibility.Substring(start);
        Assert.DoesNotContain("ClearSelection(document)", hideSelected, StringComparison.Ordinal);
        Assert.Contains("RestoreSelection(", hideSelected, StringComparison.Ordinal);

        var capture = File.ReadAllText(Path.Combine(services, "ClashIsolationService.cs"));
        Assert.Contains("HideSelectionHighlight", capture, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, VisibilityScopes.Self)]
    [InlineData("", VisibilityScopes.Self)]
    [InlineData("self", VisibilityScopes.Self)]
    [InlineData(" SELF ", VisibilityScopes.Self)]
    [InlineData("subtree", VisibilityScopes.Subtree)]
    public void VisibilityScopeNormalizesValidValues(string input, string expected)
    {
        Assert.Null(VisibilityScopeRules.DescribeScopeError(input));
        Assert.Equal(expected, VisibilityScopeRules.NormalizeScope(input));
    }

    [Fact]
    public void VisibilityScopeRejectsInvalidValue()
    {
        Assert.NotNull(VisibilityScopeRules.DescribeScopeError("all"));
        Assert.Throws<ArgumentException>(() => VisibilityScopeRules.NormalizeScope("all"));
    }

    [Theory]
    [InlineData(null, SelectItemsModes.Replace)]
    [InlineData("", SelectItemsModes.Replace)]
    [InlineData("replace", SelectItemsModes.Replace)]
    [InlineData("add", SelectItemsModes.Add)]
    [InlineData("REMOVE", SelectItemsModes.Remove)]
    public void SelectItemsModeNormalizesValidValues(string input, string expected)
    {
        var request = new SelectItemsRequest
        {
            Mode = input,
            MatchHandles = new List<string> { "h1" },
        };
        Assert.Null(SelectItemsRules.DescribeError(request));
        Assert.Equal(expected, SelectItemsRules.NormalizeMode(input));
    }

    [Theory]
    [InlineData(" ALL ", "all", 3)]
    [InlineData("Invert", "invert", 0)]
    [InlineData("invert", "invert", 2)]
    public void DocumentSelectionUsesOneNativeOperationAndReportsFinalCount(string input, string expected, int count)
    {
        var calls = new List<string>();
        var response = SelectItemsRules.ApplyDocumentMode(new SelectItemsRequest { Mode = input, MatchHandles = null },
            () => calls.Add("all"), () => calls.Add("invert"), () => { calls.Add("count"); return count; });
        Assert.Equal(new[] { expected, "count" }, calls);
        Assert.Equal(expected, response.Mode);
        Assert.Equal(count, response.SelectedItemCount);
        Assert.Equal(count, response.TotalSelectedItemCount);
        Assert.Empty(response.Results);
        Assert.Equal(0, response.SelectedHandleCount);
        Assert.False(response.Partial);
        ToolSchema("SelectItems", out var description);
        Assert.Contains("mode='" + expected + "'", description);
    }

    [Theory]
    [InlineData("all", true, null)]
    [InlineData("invert", true, null)]
    [InlineData("all", false, "h")]
    [InlineData("invert", false, "h")]
    [InlineData("invert", false, " ")]
    [InlineData("invalid", false, null)]
    public void InvalidDocumentSelectionCannotWrite(string mode, bool clear, string handle)
    {
        var request = new SelectItemsRequest { Mode = mode, Clear = clear };
        if (handle != null) request.MatchHandles.Add(handle);
        Assert.NotNull(SelectItemsRules.DescribeError(request));
        int writes = 0;
        Assert.Throws<ArgumentException>(() => SelectItemsRules.ApplyDocumentMode(request, () => writes++, () => writes++, () => 0));
        Assert.Equal(0, writes);
    }

    [Fact]
    public void SelectItemsModeRejectsInvalidValue()
    {
        var error = SelectItemsRules.DescribeError(new SelectItemsRequest
        {
            Mode = "toggle",
            MatchHandles = new List<string> { "h1" },
        });
        Assert.NotNull(error);
        Assert.Contains("mode", error, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<ArgumentException>(() => SelectItemsRules.NormalizeMode("toggle"));
    }

    [Theory]
    [InlineData("HideSelected", "scope", "self")]
    [InlineData("UnhideSelected", "scope", "self")]
    [InlineData("SelectItems", "mode", "replace")]
    public void ToolsExposeStringScopeAndModeDefaults(string methodName, string parameter, string expectedDefault)
    {
        var schema = ToolSchema(methodName, out _);
        Assert.Equal("string", schema["properties"]![parameter]!["type"]!.GetValue<string>());
        Assert.Equal(expectedDefault, schema["properties"]![parameter]!["default"]!.GetValue<string>());
    }

    [Fact]
    public void VisibilityCommandsEnforceSubtreeGuardAndDefaultSelf()
    {
        var services = Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services");
        var core = File.ReadAllText(Path.Combine(services, "DocumentCommandService.cs"));
        Assert.Contains("VisibilityScopes.MaxSubtreeWalkItems", core, StringComparison.Ordinal);

        var visibility = File.ReadAllText(Path.Combine(services, "DocumentCommandService.Visibility.cs"));
        Assert.Contains("VisibilityScopeRules.DescribeScopeError", visibility, StringComparison.Ordinal);
        Assert.Contains("VisibilityScopeRules.NormalizeScope", visibility, StringComparison.Ordinal);
    }

    private static JsonNode ToolSchema(string methodName, out string description)
    {
        var method = McpReadOnlyMode.RegisteredToolMethods().Single(candidate => candidate.Name == methodName);
        var tool = McpServerTool.Create(method, _ => throw new InvalidOperationException("not invoked"));
        description = tool.ProtocolTool.Description ?? "";
        return JsonNode.Parse(tool.ProtocolTool.InputSchema.GetRawText())!;
    }
}
