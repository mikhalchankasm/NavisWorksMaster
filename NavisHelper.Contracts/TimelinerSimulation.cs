using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    public sealed class TimelinerSimulationRequest
    {
        public string IndexPath { get; set; }
        public string SceneId { get; set; }
        public int Steps { get; set; } = 24;
    }
    public sealed class TimelinerSimulationSample
    {
        public DateTime RequestedDate { get; set; }
        public DateTime ObservedDate { get; set; }
        public bool TaskActive { get; set; }
        public AnimatorPlaySample Displacement { get; set; }
    }
    public sealed class TimelinerSimulationResponse
    {
        public string IndexPath { get; set; }
        public string SceneId { get; set; }
        public string Status { get; set; } = "unobserved_motion";
        public int GeometryCount { get; set; }
        public bool Restored { get; set; }
        public List<TimelinerSimulationSample> Samples { get; set; } = new List<TimelinerSimulationSample>();
    }
    public static class TimelinerSimulation
    {
        public static void Validate(TimelinerSimulationRequest request)
        {
            if (request == null || string.IsNullOrEmpty(request.IndexPath) || request.IndexPath.Length > 1024 || request.Steps > 50)
                throw new ArgumentException("Use an exact task indexPath, sceneId and 2-50 intervals.");
            TimelinerQuery.ValidateRequest(new TimelinerListRequest { IndexPath = request.IndexPath });
            AnimatorPlayback.Validate(new AnimatorPlayRequest { SceneId = request.SceneId, Steps = request.Steps });
        }
        public static TimelinerSimulationResponse Run(TimelinerSimulationRequest request, DateTime? start, DateTime? end,
            Func<Tuple<DateTime, DateTime>> begin, Func<DateTime, TimelinerSimulationSample> sampleAt,
            Action stop, Func<bool> restored)
        {
            Validate(request);
            var steps = request.Steps;
            if (!start.HasValue || !end.HasValue || start.Value.Ticks < TimeSpan.TicksPerSecond ||
                end.Value.Ticks > DateTime.MaxValue.Ticks - TimeSpan.TicksPerSecond || end.Value.Ticks - start.Value.Ticks < steps)
                throw new ArgumentException("Invalid task dates or simulation range; pre/post samples must fit exactly.");
            if (begin == null || sampleAt == null || stop == null || restored == null) throw new ArgumentException("Simulation callbacks are required.");
            var dates = new List<DateTime> { start.Value.AddSeconds(-1) };
            for (var i = 0; i <= steps; i++)
                dates.Add(start.Value.AddTicks((long)((decimal)(end.Value.Ticks - start.Value.Ticks) * i / steps)));
            dates.Add(end.Value.AddSeconds(1));
            var result = new TimelinerSimulationResponse { IndexPath = request.IndexPath, SceneId = request.SceneId };
            AnimatorSceneQuery.CheckDeadline();
            try
            {
                var range = begin();
                if (range == null || range.Item1 > dates[0] || range.Item2 < dates[dates.Count - 1])
                    throw new ArgumentException("Invalid simulation range; exact pre/post dates are required.");
                foreach (var date in dates)
                {
                    AnimatorSceneQuery.CheckDeadline();
                    var sample = sampleAt(date);
                    var d = sample?.Displacement;
                    if (sample == null || sample.ObservedDate != date || d == null)
                        throw new InvalidOperationException("Native simulation date or measurement was not observed exactly.");
                    var distance = Math.Sqrt(d.XMm * d.XMm + d.YMm * d.YMm + d.ZMm * d.ZMm);
                    if (double.IsNaN(distance) || double.IsInfinity(distance)) throw new InvalidOperationException("Invalid displacement.");
                    if ((date < start.Value || date > end.Value) && sample.TaskActive)
                        throw new InvalidOperationException("Task active outside its scheduled dates.");
                    result.Samples.Add(new TimelinerSimulationSample { RequestedDate = date, ObservedDate = sample.ObservedDate,
                        TaskActive = sample.TaskActive, Displacement = new AnimatorPlaySample { XMm = d.XMm, YMm = d.YMm, ZMm = d.ZMm } });
                    if (date > start.Value && date < end.Value && sample.TaskActive && distance > 0.001)
                    {
                        var first = result.Samples[1].Displacement;
                        var x = d.XMm - first.XMm; var y = d.YMm - first.YMm; var z = d.ZMm - first.ZMm;
                        if (x * x + y * y + z * z > 1e-6) result.Status = "success";
                    }
                    AnimatorSceneQuery.CheckDeadline();
                }
            }
            finally
            {
                try { stop(); }
                finally
                {
                    result.Restored = restored();
                    if (!result.Restored) throw new InvalidOperationException("TimeLiner state or initial transforms were not restored.");
                }
            }
            AnimatorSceneQuery.CheckDeadline();
            return result;
        }
    }
}
