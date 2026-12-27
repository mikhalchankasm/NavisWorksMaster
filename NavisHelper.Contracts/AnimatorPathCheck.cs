using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace NavisHelper.Agent.Contracts
{
    public sealed class AnimatorPathPair
    {
        public string MovingPath { get; set; }
        public string StationaryPath { get; set; }
        public bool InitialIntersection { get; set; }
    }
    public sealed class AnimatorPathSample
    {
        public double TimeSeconds { get; set; }
        public List<AnimatorPathPair> Intersections { get; set; } = new List<AnimatorPathPair>();
        public List<AnimatorPathPair> Candidates { get; set; } = new List<AnimatorPathPair>();
    }
    public sealed class AnimatorPathResult
    {
        public string Method { get; set; } = "translated_triangle_surface_contact_1e-6_mm";
        public string Coverage { get; set; } = "discrete_samples_only; surfaces_only; no_containment_swept_fit_or_safety_claim";
        public string[] MovingPaths { get; set; }
        public string[] StationaryPaths { get; set; }
        public int PairCount { get; set; }
        public int TriangleCount { get; set; }
        /// <summary>Zero-area triangles left out of the check; TriangleCount includes them.</summary>
        public int SkippedTriangleCount { get; set; }
        public List<AnimatorPathSample> Samples { get; set; } = new List<AnimatorPathSample>();
        public bool Complete { get; set; }
        public bool Restored { get; set; }
    }
    public sealed class AnimatorPathCheck
    {
        private readonly AnimatorMesh.WorkBudget _budget = new AnimatorMesh.WorkBudget(2000000);
        private readonly AnimatorMesh[] _moving, _stationary;
        private readonly HashSet<int> _initial = new HashSet<int>();
        private readonly AnimatorPathResult _result;
        private readonly int _steps;
        private readonly List<Tuple<double, double, double, double>> _poses = new List<Tuple<double, double, double, double>>();
        private static Tuple<double, double, double, double> Pose(AnimatorPlaySample s) => Tuple.Create(s.TimeSeconds, s.XMm, s.YMm, s.ZMm);
        public static int[] ParsePath(string path)
        {
            if (path == null || path.Length > 512 || !Regex.IsMatch(path, @"\A(?:0|[1-9][0-9]*)(?:/(?:0|[1-9][0-9]*))+\z"))
                throw new ArgumentException("Use canonical non-root model index paths.");
            return path.Split('/').Select(part => int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var i)
                ? i : throw new ArgumentException("Invalid model index path.")).ToArray();
        }
        public static void ValidatePaths(string[] paths, int limit)
        {
            if (paths == null || paths.Length < 1 || paths.Length > limit) throw new ArgumentException("Invalid explicit geometry scope size.");
            foreach (var path in paths) { AnimatorSceneQuery.CheckDeadline(); ParsePath(path); }
            var ordered = paths.Select(p => p + "/").OrderBy(p => p, StringComparer.Ordinal).ToArray();
            for (var i = 1; i < ordered.Length; i++)
                if (ordered[i].StartsWith(ordered[i - 1], StringComparison.Ordinal)) throw new ArgumentException("Overlapping or self geometry scope.");
        }
        public static void VerifyTransforms(IList<double[]> initial, IList<double[]> current, double scale, AnimatorPlaySample displacement = null)
        {
            AnimatorPlayback.Measure(initial, current, scale, displacement == null);
            var offsets = new[] { displacement?.XMm ?? 0, displacement?.YMm ?? 0, displacement?.ZMm ?? 0 };
            for (var i = 0; i < initial.Count; i++)
                for (var j = 0; j < 12; j++)
                    if (j < 3 ? Math.Abs((current[i][j] - initial[i][j]) * scale - offsets[j]) > AnimatorMesh.Tolerance / 4 : current[i][j] != initial[i][j])
                        throw new InvalidOperationException("Path meshes require the measured rigid translation or unchanged stationary transform.");
        }
        public AnimatorPathCheck(string[] moving, double[][] movingVertices, string[] stationary, double[][] stationaryVertices, int steps)
        {
            ValidatePaths(moving, 1000); ValidatePaths(stationary, 1000); ValidatePaths(moving.Concat(stationary).ToArray(), 2000);
            if (steps < 2 || steps > 100 || (long)moving.Length * stationary.Length * (steps + 1) > 10000 ||
                movingVertices?.Length != moving.Length || stationaryVertices?.Length != stationary.Length)
                throw new ArgumentException("Incomplete geometry or excessive pair/sample work.");
            var vertices = movingVertices.Concat(stationaryVertices).ToArray();
            if (vertices.Any(v => v == null || v.Length < 9 || v.Length % 9 != 0 || v.Length > 8192 * 9) ||
                vertices.Sum(v => (long)v.Length / 9) > 32768) throw new ArgumentException("Unsupported or excessive triangle coverage.");
            _steps = steps;
            _moving = BuildMeshes(moving, movingVertices);
            _stationary = BuildMeshes(stationary, stationaryVertices);
            _result = new AnimatorPathResult { MovingPaths = moving.ToArray(), StationaryPaths = stationary.ToArray(),
                PairCount = moving.Length * stationary.Length, TriangleCount = vertices.Sum(v => v.Length / 9),
                SkippedTriangleCount = _moving.Concat(_stationary).Sum(mesh => mesh.SkippedTriangleCount) };
        }
        private AnimatorMesh[] BuildMeshes(string[] paths, double[][] vertices)
        {
            return paths.Select((path, i) =>
            {
                try { return new AnimatorMesh(vertices[i], _budget); }
                catch (ArgumentException ex) { throw new ArgumentException("Geometry item " + path + ": " + ex.Message, ex); }
                catch (NotSupportedException ex) { throw new NotSupportedException("Geometry item " + path + ": " + ex.Message, ex); }
            }).ToArray();
        }
        public void Sample(AnimatorPlaySample measured)
        {
            AnimatorSceneQuery.CheckDeadline();
            if (measured == null || _result.Samples.Count > _steps || _result.Complete ||
                new[] { measured.TimeSeconds, measured.XMm, measured.YMm, measured.ZMm }.Any(v => double.IsNaN(v) || double.IsInfinity(v)))
                throw new InvalidOperationException("Invalid path sample.");
            var row = new AnimatorPathSample { TimeSeconds = measured.TimeSeconds };
            for (var i = 0; i < _moving.Length; i++)
                for (var j = 0; j < _stationary.Length; j++)
                {
                    AnimatorSceneQuery.CheckDeadline();
                    var contact = _moving[i].Query(_stationary[j], measured.XMm, measured.YMm, measured.ZMm, _budget);
                    if (contact == AnimatorMeshContact.Separated) continue;
                    if (contact != AnimatorMeshContact.SurfaceContact && contact != AnimatorMeshContact.CandidateOnly)
                        throw new InvalidOperationException("Unsupported contact result.");
                    var pair = i * _stationary.Length + j;
                    if (_result.Samples.Count == 0 && contact == AnimatorMeshContact.SurfaceContact) _initial.Add(pair);
                    var evidence = new AnimatorPathPair { MovingPath = _result.MovingPaths[i], StationaryPath = _result.StationaryPaths[j],
                        InitialIntersection = _initial.Contains(pair) };
                    (contact == AnimatorMeshContact.SurfaceContact ? row.Intersections : row.Candidates).Add(evidence);
                }
            _poses.Add(Pose(measured));
            _result.Samples.Add(row);
        }
        public AnimatorPathResult Complete(AnimatorPlayResponse playback)
        {
            AnimatorSceneQuery.CheckDeadline();
            if (!playback.Restored || _result.Complete || _result.Samples.Count != _steps + 1 || playback.Steps != _steps ||
                !_poses.SequenceEqual(playback.Samples.Select(Pose)))
                throw new InvalidOperationException("Path coverage or restoration is incomplete.");
            _result.Restored = _result.Complete = true;
            return _result;
        }
    }
}
