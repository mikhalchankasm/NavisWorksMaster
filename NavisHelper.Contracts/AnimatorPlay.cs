using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace NavisHelper.Agent.Contracts
{
    public sealed class AnimatorPlayRequest
    {
        public string SceneId { get; set; }
        public int Steps { get; set; } = 24;
        public string[] StationaryPaths { get; set; }
    }
    public sealed class AnimatorPlaySample
    {
        public double TimeSeconds { get; set; }
        public double XMm { get; set; }
        public double YMm { get; set; }
        public double ZMm { get; set; }
    }
    public sealed class AnimatorPlayResponse
    {
        public string SceneId { get; set; }
        public double DurationSeconds { get; set; }
        public int Steps { get; set; }
        public int GeometryCount { get; set; }
        public List<AnimatorPlaySample> Samples { get; set; } = new List<AnimatorPlaySample>();
        public double PeakMm { get; set; }
        public double EndMm { get; set; }
        public bool MovementObserved { get; set; }
        public bool Restored { get; set; }
        public AnimatorPathResult PathCheck { get; set; }
    }
    public static class AnimatorPlayback
    {
        public static AnimatorPlaySample Measure(IList<double[]> initial, IList<double[]> current, double scale, bool restoring = false)
        {
            if (initial == null || current == null || initial.Count < 1 || initial.Count > 1000 || initial.Count != current.Count || !Finite(scale) || scale <= 0)
                throw new InvalidOperationException("Invalid geometry measurement bounds.");
            var group = new double[3];
            for (var i = 0; i < initial.Count; i++)
            {
                if (initial[i]?.Length != 12 || current[i]?.Length != 12) throw new InvalidOperationException("Invalid transform.");
                for (var j = 0; j < 12; j++)
                {
                    var delta = current[i][j] - initial[i][j];
                    if (!Finite(initial[i][j]) || !Finite(current[i][j]) || !Finite(delta)) throw new InvalidOperationException("Invalid transform.");
                    if (j < 3)
                    {
                        delta *= scale;
                        if (i == 0) group[j] = delta;
                        if (!Finite(delta) || Math.Abs(delta - (restoring ? 0 : group[j])) > 0.001)
                            throw new InvalidOperationException("Animator geometry did not translate together or restore.");
                    }
                    else if (Math.Abs(delta) > 1e-9) throw new InvalidOperationException("Animator linear transform changed.");
                }
            }
            return new AnimatorPlaySample { XMm = group[0], YMm = group[1], ZMm = group[2] };
        }
        public static void Validate(AnimatorPlayRequest request)
        {
            if (request == null || request.SceneId == null || request.SceneId.Length != 68 ||
                !Regex.IsMatch(request.SceneId, "\\AREF:[0-9A-F]{64}\\z") || request.Steps < 2 || request.Steps > 100)
                throw new ArgumentException("Use a listed sceneId and 2-100 sampling intervals.");
            if (request.StationaryPaths != null) AnimatorPathCheck.ValidatePaths(request.StationaryPaths, 100);
        }
        public static AnimatorPlayResponse Run(AnimatorPlayRequest request, double duration, Action start,
            Func<double, AnimatorPlaySample> sampleAtSeconds, Action stop, Func<bool> restored)
        {
            Validate(request);
            if (!Finite(duration) || duration <= 0 || duration > 3600 || start == null || sampleAtSeconds == null || stop == null || restored == null)
                throw new ArgumentException("Finite duration within 0-3600 seconds and playback callbacks are required.");
            var result = new AnimatorPlayResponse { SceneId = request.SceneId, Steps = request.Steps, DurationSeconds = duration };
            AnimatorSceneQuery.CheckDeadline();
            try
            {
                start();
                for (var i = 0; i <= result.Steps; i++)
                {
                    AnimatorSceneQuery.CheckDeadline();
                    var time = duration * i / result.Steps;
                    var sample = sampleAtSeconds(time);
                    if (sample == null || !Finite(sample.TimeSeconds) || Math.Abs(sample.TimeSeconds - time) > 1e-6 ||
                        !Finite(sample.XMm) || !Finite(sample.YMm) || !Finite(sample.ZMm))
                        throw new InvalidOperationException("Invalid measured playback sample.");
                    var distance = Math.Sqrt(sample.XMm * sample.XMm + sample.YMm * sample.YMm + sample.ZMm * sample.ZMm);
                    if (!Finite(distance)) throw new InvalidOperationException("Invalid measured displacement.");
                    result.Samples.Add(new AnimatorPlaySample { TimeSeconds = sample.TimeSeconds, XMm = sample.XMm, YMm = sample.YMm, ZMm = sample.ZMm });
                    result.EndMm = distance;
                    result.PeakMm = Math.Max(result.PeakMm, distance);
                    AnimatorSceneQuery.CheckDeadline();
                }
                result.MovementObserved = result.PeakMm > 0.001;
            }
            finally
            {
                try { stop(); }
                finally
                {
                    result.Restored = restored();
                    if (!result.Restored) throw new InvalidOperationException("Animator initial transforms were not restored.");
                }
            }
            AnimatorSceneQuery.CheckDeadline();
            return result;
        }
        private static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }
    }
}
