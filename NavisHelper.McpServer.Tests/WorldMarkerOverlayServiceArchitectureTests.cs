using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class WorldMarkerOverlayServiceArchitectureTests
{
    [Fact]
    public void Host_CallsMarkerServiceFromTrackedDocumentFileNameChanged()
    {
        var host = Read("NavisHelper", "Agent", "Host", "AgentHostService.Document.cs");
        var body = MethodBody(host, "private void OnTrackedDocumentFileNameChanged(");

        Assert.Contains("_clashIsolationService.HandleDocumentFileNameChanged(document);", body);
        Assert.Contains("_modelColorSchemeService.HandleDocumentFileNameChanged(document);", body);
        Assert.Contains("_worldMarkerOverlayService.HandleDocumentFileNameChanged(document);", body);
    }

    [Fact]
    public void Service_KeepsMarkersOnlyWhileTheModelContentMatchesTheCapturedIdentity()
    {
        var source = ReadService();
        var body = MethodBody(source, "public void HandleDocumentFileNameChanged(");

        Assert.Contains("Snapshot.Count == 0", body);
        Assert.Contains("_documentIdentity != null && _documentIdentity.HasSameModelContent(document)", body);
        Assert.Contains("ModelColorSchemeDocumentIdentity.Capture(document)", body);
        Assert.Contains("WorldMarkerOverlayStore.Clear()", body);
    }

    [Fact]
    public void Service_CapturesTheIdentityOnlyForANonEmptyAppliedSnapshot()
    {
        var source = ReadService();
        var body = MethodBody(source, "private static void ApplySnapshot(");

        Assert.Contains("WorldMarkerOverlayStore.Update(document, next)", body);
        Assert.Contains("next.Count == 0", body);
        Assert.Contains("WorldMarkerOverlayStore.Clear()", body);
        Assert.Contains("ModelColorSchemeDocumentIdentity.Capture(document)", body);
    }

    [Fact]
    public void List_NamesADocumentOnlyWhileMarkersAreStored()
    {
        var source = ReadService();

        Assert.Contains("DocumentFileName = frame.Snapshot.Count > 0 ? DescribeDocument(frame.Document) : null", source);
    }

    [Fact]
    public void ReplacingPanelMarkersPreservesAgentMarkersAndKeepsTheCombinedCapAtomic()
    {
        var (agentSnapshot, _) = WorldMarkerOverlayPlanner.Set(null, new WorldMarkerOverlaySetRequest
        {
            Markers = [new() { Name = "agent", X = 1, Y = 2, Z = 3 }],
        });
        var (dots, dotsAccepted) = WorldMarkerOverlayPlanner.ReplaceSelectionMarkers(agentSnapshot,
            [new() { Name = "panel dots", X = 1, Y = 2, Z = 3, Label = "Pump" }], true);
        Assert.True(dotsAccepted);
        Assert.Equal(WorldMarkerOverlayPlanner.SelectionDotStyle, dots.Markers[1].Style);
        Assert.Equal("Pump", dots.Markers[1].Label);

        var (labels, labelsAccepted) = WorldMarkerOverlayPlanner.ReplaceSelectionMarkers(dots,
            [new() { Name = "panel labels", X = 1, Y = 2, Z = 3, Label = "Valve" }], false);
        Assert.True(labelsAccepted);
        Assert.Equal(2, labels.Count);
        Assert.Same(agentSnapshot.Markers[0], labels.Markers[0]);
        Assert.Equal(WorldMarkerOverlayPlanner.SelectionLabelStyle, labels.Markers[1].Style);
        Assert.Equal("Valve", labels.Markers[1].Label);

        var tooMany = Enumerable.Range(0, WorldMarkerOverlayPlanner.MaxStoredMarkers)
            .Select(i => new WorldMarkerOverlaySpec { Name = $"panel {i}", X = 1, Y = 2, Z = 3 }).ToList();
        var (unchanged, accepted) = WorldMarkerOverlayPlanner.ReplaceSelectionMarkers(labels, tooMany, true);
        Assert.False(accepted);
        Assert.Same(labels, unchanged);
    }

    private static string ReadService() =>
        Read("NavisHelper", "Agent", "Services", "WorldMarkerOverlayService.cs");

    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepositoryPaths.Root }.Concat(parts).ToArray()));

    private static string MethodBody(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"expected `{signature}` in the source");
        var brace = source.IndexOf('{', start + signature.Length);
        Assert.True(brace >= 0, $"expected a body for `{signature}`");

        var depth = 0;
        for (var index = brace; index < source.Length; index++)
        {
            if (source[index] == '{')
                depth++;
            else if (source[index] == '}')
            {
                depth--;
                if (depth == 0)
                    return source.Substring(brace, index - brace + 1);
            }
        }

        throw new InvalidOperationException("Unbalanced braces in the source.");
    }
}
