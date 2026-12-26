using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NavisHelper.Agent.Contracts
{
    public sealed class AnimatorCreateRequest
    {
        public string Name { get; set; }
        public List<AnimatorKeyframe> Keyframes { get; set; }
        public bool Apply { get; set; }
        public string PreviewToken { get; set; }
    }
    public sealed class AnimatorKeyframe
    {
        public double? TimeSeconds { get; set; }
        public double? XMm { get; set; }
        public double? YMm { get; set; }
        public double? ZMm { get; set; }
    }
    public sealed class AnimatorCreateResponse
    {
        public string Name { get; set; }
        public int KeyframeCount { get; set; }
        public bool Verified { get; set; }
        public bool Applied { get; set; }
        public int SceneCount { get; set; }
        public int ObjectTrackCount { get; set; }
        public int SelectedItemCount { get; set; }
        public string Summary { get; set; }
        public List<AnimatorKeyframe> Frames { get; set; }
        public double DurationSeconds { get; set; }
        public string PreviewToken { get; set; }
    }
    public static class AnimatorCreateValidation
    {
        public static void Validate(AnimatorCreateRequest request, int selectedCount = 1, bool hasModelRoot = false, bool duplicateName = false)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 128 || request.Name.Any(char.IsControl))
                throw new ArgumentException("A scene name of 1-128 characters without controls is required.");
            if (selectedCount < 1 || selectedCount > 100 || hasModelRoot || duplicateName)
                throw new ArgumentException("Select 1-100 non-root nodes and use a unique scene name.");
            var frames = request.Keyframes;
            if (frames == null || frames.Count < 2 || frames.Count > 100)
                throw new ArgumentException("Provide 2-100 translation keys.");
            double previous = -1;
            foreach (var frame in frames)
            {
                if (frame == null || new[] { frame.TimeSeconds, frame.XMm, frame.YMm, frame.ZMm }
                    .Any(v => !v.HasValue || double.IsNaN(v.Value) || double.IsInfinity(v.Value)))
                    throw new ArgumentException("Every key requires finite timeSeconds, xMm, yMm and zMm.");
                if (frame.TimeSeconds <= previous || frame.TimeSeconds < 0 || frame.TimeSeconds > 3600 ||
                    new[] { frame.XMm, frame.YMm, frame.ZMm }.Any(v => Math.Abs(v.Value) > 1e6))
                    throw new ArgumentException("Times must increase within 0-3600 seconds; offsets must be within +/-1000000 mm.");
                previous = frame.TimeSeconds.Value;
            }
            var start = frames[0];
            if (start.TimeSeconds != 0 || start.XMm != 0 || start.YMm != 0 || start.ZMm != 0 ||
                !frames.Any(f => f.XMm != 0 || f.YMm != 0 || f.ZMm != 0))
                throw new ArgumentException("Start at zero time and offset and include real movement.");
        }
        internal static string Plan(AnimatorCreateRequest request)
        {
            return request.Name + "\0" + string.Join(";", request.Keyframes.Select(f =>
                string.Join(",", new[] { f.TimeSeconds, f.XMm, f.YMm, f.ZMm }
                    .Select(v => v.Value.ToString("R", CultureInfo.InvariantCulture)))));
        }
    }
    public sealed class AnimatorCreatePreview
    {
        private readonly Func<DateTime> _now;
        private string _token, _plan;
        private DateTime _expires;
        private Func<bool> _binding;
        public AnimatorCreatePreview(Func<DateTime> now = null) { _now = now ?? (() => DateTime.UtcNow); }
        public void Clear() { _token = null; _plan = null; _binding = null; }
        public string Issue(AnimatorCreateRequest request, Func<bool> binding)
        {
            Clear();
            AnimatorCreateValidation.Validate(request);
            _plan = AnimatorCreateValidation.Plan(request);
            _binding = binding ?? throw new ArgumentNullException(nameof(binding));
            _expires = _now().AddMinutes(2);
            return _token = Guid.NewGuid().ToString("N");
        }
        public void Consume(AnimatorCreateRequest request, Action write)
        {
            var token = _token;
            var plan = _plan;
            var binding = _binding;
            Clear();
            AnimatorCreateValidation.Validate(request);
            if (!request.Apply || token == null || token != request.PreviewToken || _now() >= _expires ||
                plan != AnimatorCreateValidation.Plan(request) || binding == null || !binding())
                throw new ArgumentException("Preview is stale, changed, expired or already used; preview again.");
            write();
        }
    }
}
