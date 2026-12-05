using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// #655: Navisworks interpolates between a perspective and an orthographic keyframe as a zoom-out and an
// upside-down flip (2026-12-03, Navisworks 2027, APS.rvm). create warns about every frame whose projection
// differs from the previous frame's, and cutOnClipChange=true cuts there as it does for clipping changes.
public sealed class ViewpointAnimationProjectionChangeTests
{
    private static string[] Describe(IEnumerable<ViewpointAnimationFrame> frames) =>
        frames.Select(frame => frame.Kind == "cut" ? "cut:" + frame.DelaySeconds : "viewpoint:" + frame.Source).ToArray();

    [Fact]
    public void PerspectiveThenOrthographicFramesGiveOneChange()
    {
        var changes = ViewpointAnimationRules.ProjectionChanges(new[] { false, true, true });
        Assert.Equal(new[] { false, true, false }, changes);
        Assert.Equal(new[] { false, true, true, false },
            ViewpointAnimationRules.ProjectionChanges(new[] { true, false, true, true }));
        Assert.Empty(ViewpointAnimationRules.ProjectionChanges(new bool[0]));
    }

    [Fact]
    public void TheWarningNamesTheChangedFramesAndSuggestsTheCut()
    {
        var names = new[] { "Views/Persp", "Views/Iso 1", "Views/Iso 2" };
        var changes = ViewpointAnimationRules.ProjectionChanges(new[] { false, true, true });
        var warning = ViewpointAnimationRules.ProjectionChangeWarning(names, changes, cut: false);
        Assert.NotNull(warning);
        Assert.Contains("'Views/Iso 1'", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("Views/Iso 2", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("Views/Persp", warning, StringComparison.Ordinal);
        Assert.Contains("cutOnClipChange=true", warning, StringComparison.Ordinal);
        var cutWarning = ViewpointAnimationRules.ProjectionChangeWarning(names, changes, cut: true);
        Assert.Contains("'Views/Iso 1'", cutWarning, StringComparison.Ordinal);
        Assert.Contains("cuts were planned", cutWarning, StringComparison.Ordinal);
    }

    [Fact]
    public void OneProjectionGivesNoWarning()
    {
        var names = new[] { "A", "B" };
        Assert.Null(ViewpointAnimationRules.ProjectionChangeWarning(names,
            ViewpointAnimationRules.ProjectionChanges(new[] { true, true }), cut: false));
        Assert.Throws<ArgumentException>(() => ViewpointAnimationRules.ProjectionChangeWarning(names, new[] { false }, cut: false));
    }

    [Fact]
    public void ALongListNamesTenFramesAndCountsTheRest()
    {
        var orthographic = Enumerable.Range(0, 25).Select(index => index % 2 == 1).ToList();
        var names = Enumerable.Range(0, 25).Select(index => "V" + index).ToList();
        var warning = ViewpointAnimationRules.ProjectionChangeWarning(names,
            ViewpointAnimationRules.ProjectionChanges(orthographic), cut: false);
        Assert.Contains("'V10'", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("'V11'", warning, StringComparison.Ordinal);
        Assert.Contains("and 14 more", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void WithTheCutFlagTheProjectionChangeGetsAnInstantCut()
    {
        var changes = ViewpointAnimationRules.ProjectionChanges(new[] { false, true, true });
        var frames = ViewpointAnimationRules.PlanFrames(new[] { "P", "O1", "O2" }, new[] { "k1", "ortho;k2", "ortho;k3" },
            changes, 0, 2, cutOnClipChange: true);
        Assert.Equal(new[] { "viewpoint:P", "cut:0", "viewpoint:O1", "viewpoint:O2" }, Describe(frames));
        var uncut = ViewpointAnimationRules.PlanFrames(new[] { "P", "O1", "O2" }, new[] { "k1", "ortho;k2", "ortho;k3" },
            changes, 0, 2, cutOnClipChange: false);
        Assert.Equal(new[] { "viewpoint:P", "viewpoint:O1", "viewpoint:O2" }, Describe(uncut));
    }

    [Fact]
    public void ThePluginWarnsAndCutsOnProjectionChanges()
    {
        var service = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "NavisHelper", "Agent", "Services", "ViewpointAnimationService.cs"));
        Assert.Contains("ViewpointAnimationRules.ProjectionChanges(", service, StringComparison.Ordinal);
        Assert.Contains("ViewpointAnimationRules.ProjectionChangeWarning(", service, StringComparison.Ordinal);
        Assert.Contains("clipChanged.Zip(projectionChanged, (clip, projection) => clip || projection)", service, StringComparison.Ordinal);
        Assert.Contains("PlanFrames(tokens, keys, changed,", service, StringComparison.Ordinal);
    }
}
