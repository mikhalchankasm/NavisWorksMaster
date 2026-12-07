using System;
using System.IO;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// Curator-owned acceptance test for issue #801 (post-2.30 audit F25, F08): the clash view-state snapshot keeps the
// active view's redlines and reports clipping it could not restore. Behaviour on a live view is checked at L3.
public sealed class ClashDocumentStateAcceptanceTests
{
    [Fact]
    public void Snapshot_CapturesAndRestoresTheActiveViewRedlines()
    {
        var source = Source();
        var capture = Method(source, "public static ClashDocumentStateSnapshot Capture(");
        var restore = Method(source, "public static string RestoreAll(");

        Assert.Contains(".GetRedlines()", capture, StringComparison.Ordinal);
        // Z10-03 (#823): the captured list itself is replayed, not an empty or rebuilt one.
        Assert.Contains(".SetRedlines(snapshot.Redlines)", source, StringComparison.Ordinal);
        Assert.Contains("RestoreRedlines(", restore, StringComparison.Ordinal);
    }

    [Fact]
    public void Restore_ReportsAClippingRestoreFailure()
    {
        var source = Source();

        Assert.Contains("private static string RestoreClippingPlanes(", source, StringComparison.Ordinal);
        var restore = Method(source, "public static string RestoreAll(");
        Assert.Contains("RestoreClippingPlanes(", restore, StringComparison.Ordinal);
        var clippingCall = restore.IndexOf("RestoreClippingPlanes(", StringComparison.Ordinal);
        var viewpointCall = restore.IndexOf("RestoreViewpoint(", StringComparison.Ordinal);
        Assert.Matches(@"warnings\.Add\(\s*clipping", restore.Substring(clippingCall, viewpointCall - clippingCall));
    }

    [Fact]
    public void Restore_LeavesClippingAloneWhenItWasNeverCaptured()
    {
        var source = Source();
        var clipping = Method(source, "private static string RestoreClippingPlanes(");

        Assert.Contains("ClippingCaptureFailed", source, StringComparison.Ordinal);
        var guard = clipping.IndexOf("ClippingCaptureFailed", StringComparison.Ordinal);
        var disable = clipping.IndexOf("SectionBoxHelper.Disable()", StringComparison.Ordinal);
        Assert.True(guard > 0 && disable > guard, "a failed clipping capture returns before the section box is disabled");
    }

    // Pre-PR review: no active view at capture means clipping was not read, so restore must not touch it;
    // no active view at restore with captured clipping is a warning; a failed selection capture is not restored.
    [Fact]
    public void Restore_HandlesAMissingActiveViewAndAFailedSelectionCapture()
    {
        var source = Source();
        var capture = Method(source, "public static ClashDocumentStateSnapshot Capture(");
        var clipping = Method(source, "private static string RestoreClippingPlanes(");

        Assert.Matches(@"ActiveView\s*==\s*null[\s\S]{0,200}ClippingCaptureFailed\s*=\s*true", capture);
        Assert.Matches(@"snapshot\.Selection\s*=\s*null", capture);
        Assert.Matches(@"ActiveView\s*==\s*null[\s\S]{0,400}HasClippingPlanes[\s\S]{0,200}""Could not restore clipping planes", clipping);
    }

    [Fact]
    public void Capture_KeepsEachComponentIndependent()
    {
        var capture = Method(Source(), "public static ClashDocumentStateSnapshot Capture(");

        // Viewpoint, selection, clipping and redlines each get their own try, so one failure does not drop the rest.
        Assert.True(Count(capture, "try") >= 4, "one try per captured component");
    }

    private static int Count(string text, string token)
    {
        var count = 0;
        for (var index = text.IndexOf(token, StringComparison.Ordinal); index >= 0; index = text.IndexOf(token, index + 1, StringComparison.Ordinal))
            count++;
        return count;
    }

    private static string Source()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NavisHelper.sln")))
            root = root.Parent;
        return File.ReadAllText(Path.Combine(root!.FullName, "NavisHelper", "Agent", "Services", "ClashDocumentStateService.cs"));
    }

    private static string Method(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature + " not found");
        var next = source.IndexOf("\n        p", start + signature.Length, StringComparison.Ordinal);
        return next < 0 ? source.Substring(start) : source.Substring(start, next - start);
    }
}
