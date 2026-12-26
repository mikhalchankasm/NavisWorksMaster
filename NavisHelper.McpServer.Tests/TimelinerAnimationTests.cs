using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class TimelinerAnimationTests
{
    [Theory]
    [InlineData("task")]
    [InlineData("scene")]
    [InlineData("token")]
    [InlineData("expired")]
    [InlineData("native binding invalidated")]
    [InlineData("preview only")]
    public void ChangedPreviewCannotWriteAndIsConsumed(string change)
    {
        var now = DateTime.UtcNow;
        var preview = new TimelinerAnimationPreview(() => now);
        var request = Request();
        var unchanged = true;
        request.PreviewToken = preview.Issue(request, () => unchanged);
        request.Apply = true;
        if (change == "task") request.IndexPath = "0/1";
        else if (change == "scene") request.SceneId = "REF:other";
        else if (change == "token") request.PreviewToken = "wrong";
        else if (change == "expired") now = now.AddMinutes(2);
        else if (change == "preview only") request.Apply = false;
        else unchanged = false;
        var writes = 0;
        Assert.Throws<ArgumentException>(() => preview.Consume(request, () => writes++));
        unchanged = true; request.Apply = true;
        Assert.Throws<ArgumentException>(() => preview.Consume(request, () => writes++));
        Assert.Equal(0, writes);
    }
    [Fact]
    public void PreviewDoesNotWriteAndApplyIsSingleUseEvenAfterFailure()
    {
        var preview = new TimelinerAnimationPreview();
        var request = Request();
        var writes = 0;
        request.PreviewToken = preview.Issue(request, () => true);
        Assert.Equal(0, writes);
        request.Apply = true;
        preview.Consume(request, () => writes++);
        Assert.Throws<ArgumentException>(() => preview.Consume(request, () => writes++));
        request.PreviewToken = preview.Issue(request, () => true);
        Assert.Throws<InvalidOperationException>(() => preview.Consume(request, () => throw new InvalidOperationException()));
        Assert.Throws<ArgumentException>(() => preview.Consume(request, () => writes++));
        Assert.Equal(1, writes);
        request.PreviewToken = preview.Issue(request, () => true);
        preview.Issue(request, () => true);
        Assert.Throws<ArgumentException>(() => preview.Consume(request, () => writes++));
        request.PreviewToken = preview.Issue(request, () => true);
        preview.Clear();
        Assert.Throws<ArgumentException>(() => preview.Consume(request, () => writes++));
    }
    [Theory]
    [InlineData("", "REF:scene")]
    [InlineData("00", "REF:scene")]
    [InlineData("0//1", "REF:scene")]
    [InlineData("0", "")]
    public void InvalidAddressCannotIssuePreview(string path, string scene)
        => Assert.Throws<ArgumentException>(() => new TimelinerAnimationPreview().Issue(
            new() { IndexPath = path, SceneId = scene }, () => true));
    [Fact]
    public void DifferentOrUnresolvedLinkIsRejectedButSameSceneIsAllowed()
    {
        TimelinerAnimationPreview.GuardLink(false, false);
        TimelinerAnimationPreview.GuardLink(true, true);
        Assert.Throws<ArgumentException>(() => TimelinerAnimationPreview.GuardLink(true, false));
    }
    [Theory]
    [InlineData("ok")]
    [InlineData("wrong reference")]
    [InlineData("wrong item")]
    [InlineData("unresolved")]
    [InlineData("wrong behavior")]
    [InlineData("unrelated edit")]
    [InlineData("read failure")]
    [InlineData("write failure")]
    public void CommitRequiresSuccessfulWriteAndNativeReadback(string outcome)
    {
        var calls = new List<string>();
        void Run() => TimelinerAnimationPreview.WriteVerified(
            () => { calls.Add("write"); if (outcome == "write failure") throw new InvalidOperationException(); },
            () =>
            {
                calls.Add("read");
                if (outcome == "read failure") throw new InvalidOperationException();
                return TimelinerAnimationPreview.ReadbackMatches("part", "scene", outcome == "wrong reference" ? "other" : "part",
                    outcome == "wrong item" ? "other" : "scene", outcome != "unresolved", outcome == "wrong behavior" ? "Start" : "Scale") &&
                    outcome != "unrelated edit";
            },
            () => calls.Add("commit"));
        if (outcome == "ok") { Run(); Assert.Equal(new[] { "write", "read", "commit" }, calls); }
        else { Assert.Throws<InvalidOperationException>(Run); Assert.DoesNotContain("commit", calls); }
    }
    [Fact]
    public void HostRouteUsesApprovalAndDocumentGateAndConditionalNativeHandler()
    {
        Assert.Equal("timeliner_bind_animation", HostCommandNames.TimelinerBindAnimation);
        Assert.True(HostCommandEffects.IsKnown(HostCommandNames.TimelinerBindAnimation));
        Assert.True(HostCommandEffects.RequiresApproval(HostCommandNames.TimelinerBindAnimation));
        Assert.False(HostRequestPolicy.IsRequestGateBypassCommand(HostCommandNames.TimelinerBindAnimation));
        var router = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper/Agent/Host/AgentHostService.CommandRouter.cs"));
        Assert.Contains("Register<TimelinerAnimationRequest>(HostCommandNames.TimelinerBindAnimation, true,", router);
        Assert.Contains("DeserializePayload<TimelinerAnimationRequest>, TimelinerAnimationHandler.Execute", router);
        var project = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper/NavisHelper.csproj"));
        Assert.Contains("TimelinerAnimationHandler.cs\" Condition=\"'$(AnimatorSdkYear)' != ''\"", project);
    }
    private static TimelinerAnimationRequest Request() => new() { IndexPath = "0", SceneId = "REF:scene" };
}
