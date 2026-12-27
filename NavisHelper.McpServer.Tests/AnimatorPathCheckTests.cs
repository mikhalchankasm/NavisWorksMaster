using NavisHelper.Agent.Contracts;
using Xunit;

namespace NavisHelper.McpServer.Tests;

public sealed class AnimatorPathCheckTests
{
    private static readonly double[] Moving = { 0, 0, 0, 1, 0, 0, 0, 1, 0 };
    private static double[] Wall(double x) => new[] { x, -1d, -1d, x, 2d, -1d, x, 0d, 1d };
    private static AnimatorPathCheck Check(double[]? stationary = null) =>
        new(new[] { "0/1" }, new[] { Moving }, new[] { "0/2" }, new[] { stationary ?? Wall(3.25) }, 2);
    private static AnimatorPlayResponse Run(AnimatorPathCheck check, Func<double, double> displacement,
        Action? stop = null, Func<bool>? restored = null)
    {
        var result = AnimatorPlayback.Run(new AnimatorPlayRequest { SceneId = "REF:" + new string('A', 64), Steps = 2,
            StationaryPaths = new[] { "0/2" } }, 2, () => { }, t =>
            {
                var sample = new AnimatorPlaySample { TimeSeconds = t, XMm = displacement(t) };
                check.Sample(sample); return sample;
            }, stop ?? (() => { }), restored ?? (() => true));
        result.PathCheck = check.Complete(result);
        return result;
    }
    [Fact]
    public void EndpointsAreClearButMeasuredMiddleHasAnObstructingPair()
    {
        var result = Run(Check(), t => 3 * t);
        var evidence = result.PathCheck;
        Assert.True(evidence.Complete); Assert.True(evidence.Restored); Assert.True(result.Restored);
        Assert.Equal(new[] { 0d, 1d, 2d }, evidence.Samples.Select(s => s.TimeSeconds));
        Assert.Equal(new[] { 0d, 3d, 6d }, result.Samples.Select(s => s.XMm));
        Assert.Empty(evidence.Samples[0].Intersections); Assert.Empty(evidence.Samples[2].Intersections);
        var pair = Assert.Single(evidence.Samples[1].Intersections);
        Assert.Equal("0/1", pair.MovingPath); Assert.Equal("0/2", pair.StationaryPath); Assert.False(pair.InitialIntersection);
        Assert.Equal(new[] { "0/1" }, evidence.MovingPaths); Assert.Equal(new[] { "0/2" }, evidence.StationaryPaths);
        Assert.Equal(1, evidence.PairCount); Assert.Equal(2, evidence.TriangleCount);
        Assert.Contains("triangle_surface_contact", evidence.Method); Assert.Contains("discrete_samples_only", evidence.Coverage);
    }
    [Fact]
    public void SkippedTrianglesAreCountedAndAnUnusableItemIsNamed()
    {
        var evidence = Run(Check(Wall(3.25).Concat(new double[9]).ToArray()), t => 3 * t).PathCheck;
        Assert.Equal(1, evidence.SkippedTriangleCount); Assert.Equal(3, evidence.TriangleCount);
        Assert.Single(evidence.Samples[1].Intersections);
        Assert.Contains("0/2", Assert.Throws<ArgumentException>(() => Check(new double[9])).Message);
        Assert.Contains("0/2", Assert.Throws<NotSupportedException>(() => Check(new double[] { 0, 0, 0, 1, 0, 0, 1, 1e-8, 0 })).Message);
    }
    [Fact]
    public void ClearPathHasCompleteCoverageWithoutContactsOrCandidates()
    {
        var evidence = Run(Check(Wall(20.25)), t => 3 * t).PathCheck;
        Assert.True(evidence.Complete);
        Assert.All(evidence.Samples, row => { Assert.Empty(row.Intersections); Assert.Empty(row.Candidates); });
    }
    [Fact]
    public void EveryExplicitLeafPairIsCoveredWithStableIdentities()
    {
        var high = Moving.Select((v, i) => i % 3 == 1 ? v + 10 : v).ToArray();
        var check = new AnimatorPathCheck(new[] { "0/1", "0/2" }, new[] { Moving, high },
            new[] { "1/1", "1/2" }, new[] { Wall(3.25), Wall(30) }, 2);
        var evidence = Run(check, t => 3 * t).PathCheck;
        Assert.Equal(4, evidence.PairCount); Assert.Equal(4, evidence.TriangleCount);
        var pair = Assert.Single(evidence.Samples[1].Intersections);
        Assert.Equal("0/1", pair.MovingPath); Assert.Equal("1/1", pair.StationaryPath);
    }
    [Fact]
    public void InitialContactIsMeasuredAtZeroTimeAndRemainsInitialOnReturn()
    {
        var evidence = Run(Check(), t => t == 1 ? 6 : 3).PathCheck;
        Assert.True(Assert.Single(evidence.Samples[0].Intersections).InitialIntersection);
        Assert.Empty(evidence.Samples[1].Intersections);
        Assert.True(Assert.Single(evidence.Samples[2].Intersections).InitialIntersection);
    }
    [Fact]
    public void OverlappingBoundingBoxesDoNotConfirmDisjointTriangleSurfaces()
    {
        // Both boxes overlap in x/y/z; the second triangle lies entirely beyond x+y=1.
        var stationary = new[] { 0.75, 0.75, -1, 0.75, 0.75, 1, 1d, 1d, 1d };
        var evidence = Run(Check(stationary), _ => 0).PathCheck;
        Assert.All(evidence.Samples, row => Assert.Empty(row.Intersections));
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void CancellationOrDeadlineDuringSamplingStillStopsAndVerifiesState(bool cancel)
    {
        using var cancellation = new CancellationTokenSource();
        long elapsed = 0;
        using var deadline = HostRequestDeadline.Begin(100, () => elapsed, cancellation.Token);
        var check = Check(); var events = new List<string>();
        Assert.Throws<OperationCanceledException>(() => Run(check, t =>
        {
            if (t == 1) { if (cancel) cancellation.Cancel(); else elapsed = 100; }
            return t * 3;
        }, () => events.Add("stop"), () => { events.Add("restore"); return true; }));
        Assert.Equal(new[] { "stop", "restore" }, events);
        Assert.Throws<OperationCanceledException>(() => check.Complete(new AnimatorPlayResponse { Restored = true }));
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void RestorationFailureNeverReturnsCompleteEvidence(bool throwDuringRestore)
    {
        var check = Check(); bool stopped = false;
        Assert.Throws<InvalidOperationException>(() => Run(check, t => 3 * t, () => stopped = true,
            () => throwDuringRestore ? throw new InvalidOperationException("State lost") : false));
        Assert.True(stopped);
        Assert.Throws<InvalidOperationException>(() => check.Complete(new AnimatorPlayResponse()));
    }
    [Theory]
    [InlineData("0")] [InlineData("00/1")] [InlineData("0/01")] [InlineData("0/-1")]
    [InlineData("0/1\n")] [InlineData("0/2147483648")] [InlineData("0/1/2")] [InlineData("0/1")]
    public void InvalidRootDuplicateAndOverlappingSelfScopesAreRejected(string path)
    {
        Assert.Throws<ArgumentException>(() => new AnimatorPathCheck(new[] { "0/1" }, new[] { Moving }, new[] { path }, new[] { Wall(3) }, 2));
    }
    [Fact]
    public void IncompleteCoverageAndUnsupportedGeometryFailClosed()
    {
        var check = Check();
        check.Sample(new AnimatorPlaySample());
        Assert.Throws<InvalidOperationException>(() => check.Complete(new AnimatorPlayResponse { Restored = true }));
        Assert.Throws<ArgumentException>(() => new AnimatorPathCheck(new[] { "0/1" }, new[] { Moving },
            new[] { "0/2" }, new[] { new double[8] }, 2));
        Assert.Throws<ArgumentException>(() => AnimatorPlayback.Validate(new AnimatorPlayRequest
            { SceneId = "REF:" + new string('A', 64), StationaryPaths = Array.Empty<string>() }));
        Assert.Throws<ArgumentException>(() => AnimatorPathCheck.ValidatePaths(new[] { "0/2", "0/2" }, 100));
        Assert.Throws<ArgumentException>(() => AnimatorPathCheck.ValidatePaths(new[] { "0/2/1", "0/2" }, 100));
        var paths = Enumerable.Range(0, 100).Select(i => "0/" + i).ToArray();
        Assert.Throws<ArgumentException>(() => new AnimatorPathCheck(paths, paths.Select(_ => Moving).ToArray(),
            new[] { "1/1" }, new[] { Wall(3) }, 100));
    }
    [Fact]
    public void SameTimesWithDifferentPositionsCannotVerifyCoverage()
    {
        var check = Check();
        var response = new AnimatorPlayResponse { Restored = true, Steps = 2 };
        for (var i = 0; i <= 2; i++)
        {
            check.Sample(new AnimatorPlaySample { TimeSeconds = i, XMm = 3 * i });
            response.Samples.Add(new AnimatorPlaySample { TimeSeconds = i, XMm = 30 * i });
        }
        Assert.Throws<InvalidOperationException>(() => check.Complete(response));
    }
    [Fact]
    public void TotalTriangleCapRejectsBeforeMeshConstruction()
    {
        var paths = Enumerable.Range(0, 4).Select(i => "0/" + i).ToArray();
        var large = new double[8192 * 9];
        Assert.Throws<ArgumentException>(() => new AnimatorPathCheck(paths, paths.Select(_ => large).ToArray(),
            new[] { "1/1" }, new[] { large }, 2));
    }
    [Fact]
    public void TransformVerificationUsesMillimetersAndRejectsSubPlaybackToleranceDrift()
    {
        var initial = new[] { new double[12], new double[12] };
        var current = initial.Select(p => p.ToArray()).ToArray();
        AnimatorPathCheck.VerifyTransforms(initial, current, 1000);
        foreach (var p in current) p[0] = 0.003;
        var measured = new AnimatorPlaySample { XMm = 3 };
        AnimatorPathCheck.VerifyTransforms(initial, current, 1000, measured);
        Assert.Throws<InvalidOperationException>(() => AnimatorPathCheck.VerifyTransforms(initial, current, 1000));
        initial[1][0] = 1; current[1][0] = 1.003;
        AnimatorPathCheck.VerifyTransforms(initial, current, 1000, measured);
        current[1][0] += 1e-8;
        Assert.Throws<InvalidOperationException>(() => AnimatorPathCheck.VerifyTransforms(initial, current, 1000, measured));
        current = initial.Select(p => p.ToArray()).ToArray(); current[1][3] = 1e-10;
        Assert.Throws<InvalidOperationException>(() => AnimatorPathCheck.VerifyTransforms(initial, current, 1000));
    }
}
