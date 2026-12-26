using System;

namespace NavisHelper.Agent.Contracts
{
    public sealed class TimelinerAnimationRequest
    {
        public string IndexPath { get; set; }
        public string SceneId { get; set; }
        public bool Apply { get; set; }
        public string PreviewToken { get; set; }
    }
    public sealed class TimelinerAnimationResponse
    {
        public bool Available { get; set; }
        public string Reason { get; set; }
        public bool Applied { get; set; }
        public bool Verified { get; set; }
        public string PreviewToken { get; set; }
        public TimelinerTaskInfo Task { get; set; }
        public AnimatorSceneRow Scene { get; set; }
        public int GeometryCount { get; set; }
        public string[] GeometryNames { get; set; }
        public string PriorSceneName { get; set; }
        public string PriorDocumentPartId { get; set; }
        public string PriorSavedItemId { get; set; }
        public string PriorBehavior { get; set; }
        public string ReadbackDocumentPartId { get; set; }
        public string ReadbackSavedItemId { get; set; }
        public string ReadbackBehavior { get; set; }
        public string Behavior { get; set; } = "Scale";
        public double SceneDurationSeconds { get; set; }
        public string Timing { get; set; } = "Scale the scene to the task simulation interval; task dates remain unchanged.";
    }
    public sealed class TimelinerAnimationPreview
    {
        private readonly Func<DateTime> _now;
        private string _token, _path, _scene;
        private DateTime _expires;
        private Func<bool> _binding;
        public TimelinerAnimationPreview(Func<DateTime> now = null) { _now = now ?? (() => DateTime.UtcNow); }
        public void Clear() { _token = null; _binding = null; _path = _scene = null; }
        public static void Validate(TimelinerAnimationRequest request)
        {
            if (request == null || string.IsNullOrEmpty(request.IndexPath) || request.IndexPath.Length > 1408 ||
                string.IsNullOrEmpty(request.SceneId) || request.SceneId.Length > 128)
                throw new ArgumentException("An exact task index path and document-bound scene ID are required.");
            TimelinerQuery.ValidateRequest(new TimelinerListRequest { IndexPath = request.IndexPath });
        }
        public string Issue(TimelinerAnimationRequest request, Func<bool> binding)
        {
            Clear();
            Validate(request);
            _path = request.IndexPath; _scene = request.SceneId;
            _binding = binding ?? throw new ArgumentNullException(nameof(binding));
            _expires = _now().AddMinutes(2);
            return _token = Guid.NewGuid().ToString("N");
        }
        public void Consume(TimelinerAnimationRequest request, Action apply)
        {
            var token = _token; var path = _path; var scene = _scene; var binding = _binding;
            Clear();
            Validate(request);
            if (!request.Apply || token == null || token != request.PreviewToken || _now() >= _expires ||
                path != request.IndexPath || scene != request.SceneId || binding == null || !binding())
                throw new ArgumentException("Preview is stale, changed, expired or already used; preview again.");
            apply();
        }
        public static void GuardLink(bool hasLink, bool sameScene)
        {
            if (hasLink && !sameScene) throw new ArgumentException("Replacing a different or unresolved animation link is prohibited.");
        }
        public static bool ReadbackMatches(string expectedPart, string expectedId, string actualPart, string actualId,
            bool resolvesToScene, string behavior)
        {
            return expectedPart != null && expectedId != null && expectedPart == actualPart && expectedId == actualId &&
                resolvesToScene && behavior == "Scale";
        }
        public static void WriteVerified(Action write, Func<bool> readback, Action commit)
        {
            AnimatorSceneQuery.CheckDeadline();
            write();
            if (!readback()) throw new InvalidOperationException("TimeLiner animation readback failed; transaction rolled back.");
            AnimatorSceneQuery.CheckDeadline();
            commit();
        }
    }
}
