using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;
using Autodesk.Navisworks.Api.Interop;

namespace NavisHelper.Agent.Host
{
    internal static class AnimatorCreateHandler
    {
        private static readonly AnimatorCreatePreview Preview = new AnimatorCreatePreview();
        private static Action _unwatch;
        internal static AnimatorCreateResponse Execute(Document document, AnimatorCreateRequest request)
        {
            try
            {
                if (request == null || !request.Apply) { Preview.Clear(); Unwatch(); }
                AnimatorCreateResponse result = null;
                if (request != null && request.Apply)
                    Preview.Consume(request, () => { Unwatch(); result = Prepare(document, request); });
                else result = Prepare(document, request);
                return result;
            }
            catch (ArgumentException ex) { throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message); }
            finally { if (request != null && request.Apply) Unwatch(); }
        }
        private static void Unwatch() { var release = _unwatch; _unwatch = null; release?.Invoke(); }
        private static AnimatorCreateResponse Prepare(Document document, AnimatorCreateRequest request)
        {
            AnimatorCreateValidation.Validate(request);
            if (document == null || document.IsDisposed || document.IsClear)
                throw new AgentCommandException(ErrorCodes.NoActiveDocument, "Animator requires an active document.");
            var items = document.CurrentSelection.SelectedItems.Take(101).ToArray();
            var root = LcAnSavedAnimationsElement.Get(document.State)?.Get();
            AnimatorCreateValidation.Validate(request, items.Length, items.Any(i => i.IsDisposed || i.Parent == null), HasName(root, request.Name));
            var factor = UnitConversion.ScaleFactor(Units.Millimeters, document.Units);
            if (factor <= 0 || double.IsNaN(factor) || double.IsInfinity(factor) ||
                request.Keyframes.Any(f => new[] { f.XMm, f.YMm, f.ZMm }
                    .Any(v => double.IsInfinity(v.Value * factor) || (v.Value != 0 && v.Value * factor == 0))))
                throw new ArgumentException("Invalid translation in document units.");
            var result = new AnimatorCreateResponse { SelectedItemCount = items.Length, Frames = request.Keyframes,
                Name = request.Name, KeyframeCount = request.Keyframes.Count,
                DurationSeconds = request.Keyframes.Last().TimeSeconds.Value,
                Summary = "One scene, one selection track; absolute offsets in mm from current positions; linear interpolation." };
            if (!request.Apply)
            {
                var identity = ClashIsolationDocumentIdentity.Capture(document);
                var models = document.Models.RootItems.ToArray();
                var units = document.Units;
                void Invalidate(object sender, EventArgs args) { Preview.Clear(); Unwatch(); }
                _unwatch = () =>
                {
                    if (document.IsDisposed) return;
                    document.FilesUpdating -= Invalidate;
                    document.Models.CollectionChanged -= Invalidate;
                    document.CurrentSelection.Changed -= Invalidate;
                };
                document.FilesUpdating += Invalidate;
                document.Models.CollectionChanged += Invalidate;
                document.CurrentSelection.Changed += Invalidate;
                result.PreviewToken = Preview.Issue(request, () => !document.IsDisposed &&
                    ReferenceEquals(document, Application.ActiveDocument) && identity.Matches(document) && document.Units == units &&
                    models.All(m => !m.IsDisposed) && models.SequenceEqual(document.Models.RootItems) &&
                    items.All(i => !i.IsDisposed) && items.SequenceEqual(document.CurrentSelection.SelectedItems));
                return result;
            }
            using (var scene = new LcAnScene { DisplayName = request.Name })
            using (var track = new LcAnSelectionAnim { DisplayName = request.Name })
            using (var selected = new ModelItemCollection())
            {
                selected.AddRange(items);
                scene.SetActive(true);
                track.SetActive(true);
                using (var selection = new Selection(selected)) track.SetSelection(selection);
                foreach (var frame in request.Keyframes)
                {
                    using (var key = new LcAnSelectionKeyFrame())
                    using (var translation = new Vector3D(frame.XMm.Value * factor, frame.YMm.Value * factor, frame.ZMm.Value * factor))
                    {
                        key.SetTime(frame.TimeSeconds.Value);
                        key.SetInterpolate(true);
                        key.SetTranslation(translation);
                        track.Children.Add(key);
                    }
                }
                scene.Children.Add(track);
                scene.SetEndTime(result.DurationSeconds);
                var before = root == null ? new SavedItem[0] : root.Children.ToArray();
                using (var transaction = document.BeginTransaction("NavisHelper MCP animator_create_scene"))
                {
                    var saved = LcAnSavedAnimationsElement.InsertItemCopy(document.State, root, before.Length, scene) as LcAnScene;
                    var after = LcAnSavedAnimationsElement.Get(document.State)?.Get();
                    var savedTrack = saved?.Children.Count == 1 ? saved.Children[0] as LcAnSelectionAnim : null;
                    if (saved == null || saved.DisplayName != request.Name || after == null || after.Children.Count != before.Length + 1 ||
                        !before.SequenceEqual(after.Children.Take(before.Length)) || !Equals(after.Children[before.Length], saved) ||
                        savedTrack == null || savedTrack.Children.Count != request.Keyframes.Count || saved.GetEndTime() != result.DurationSeconds)
                        throw new InvalidOperationException("Animator scene/track verification failed; transaction rolled back.");
                    using (var selection = savedTrack.GetSelection())
                    using (var actual = selection.GetSelectedItems(document))
                        if (actual.Count != items.Length || !new HashSet<ModelItem>(items).SetEquals(actual))
                            throw new InvalidOperationException("Animator selection verification failed; transaction rolled back.");
                    for (var i = 0; i < request.Keyframes.Count; i++)
                    {
                        var expected = request.Keyframes[i];
                        var key = savedTrack.Children[i] as LcAnSelectionKeyFrame;
                        if (key == null || key.GetTime() != expected.TimeSeconds.Value || !key.GetInterpolate())
                            throw new InvalidOperationException("Animator key verification failed; transaction rolled back.");
                        using (var value = key.GetTranslation())
                            if (value.X != expected.XMm.Value * factor || value.Y != expected.YMm.Value * factor || value.Z != expected.ZMm.Value * factor)
                                throw new InvalidOperationException("Animator translation verification failed; transaction rolled back.");
                    }
                    AnimatorSceneQuery.CheckDeadline();
                    transaction.Commit();
                }
            }
            result.Verified = result.Applied = true;
            result.SceneCount = result.ObjectTrackCount = 1;
            return result;
        }
        private static bool HasName(GroupItem root, string name)
        {
            if (root == null) return false;
            var stack = new Stack<SavedItem>();
            var visited = new HashSet<SavedItem>();
            void AddChildren(GroupItem parent)
            {
                if (parent.Children.Count > 10000 - stack.Count - visited.Count)
                    throw new ArgumentException("Animator hierarchy is too large.");
                foreach (var child in parent.Children) stack.Push(child);
            }
            AddChildren(root);
            while (stack.Count != 0)
            {
                AnimatorSceneQuery.CheckDeadline();
                var item = stack.Pop();
                if (!visited.Add(item) || visited.Count > 10000) throw new ArgumentException("Animator hierarchy is too large or cyclic.");
                if (item is LcAnScene && string.Equals(item.DisplayName, name, StringComparison.OrdinalIgnoreCase)) return true;
                if (item is GroupItem group) AddChildren(group);
            }
            return false;
        }
    }
    internal static class AnimatorPlayHandler
    {
        internal static AnimatorPlayResponse Execute(Document document, AnimatorPlayRequest request)
        {
            try { return Run(document, request); }
            catch (ArgumentException ex) { throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message); }
        }
        private static AnimatorPlayResponse Run(Document document, AnimatorPlayRequest request)
        {
            AnimatorPlayback.Validate(request);
            if (document == null || document.IsDisposed || document.IsClear)
                throw new AgentCommandException(ErrorCodes.NoActiveDocument, "Animator requires an active document.");
            var Measure = Prepare(document, request, out var scene, out var duration, out var count, out var pathCheck);
            using (var player = new LcAnPlayer(document.State))
            {
                var engine = player.GetEngine();
                if (engine == null || engine.IsActive() || engine.IsPlaying()) throw new ArgumentException("Animator playback is busy or unavailable.");
                var ready = false;
                var result = AnimatorPlayback.Run(request, duration,
                    () => { ready = player.SetAnimation(scene, scene, duration); if (!ready) throw new InvalidOperationException("Native Animator setup failed."); },
                    time =>
                    {
                        player.SetPosition(time); var sample = Measure(false); sample.TimeSeconds = player.GetPosition();
                        pathCheck?.Sample(sample); return sample;
                    },
                    () => { try { if (ready) player.SetPosition(0); } finally { player.OnStop(); } },
                    () => { Measure(true); pathCheck?.CheckState(); return true; });
                result.GeometryCount = count;
                result.PathCheck = pathCheck?.Complete(result);
                return result;
            }
        }
        internal static Func<bool, AnimatorPlaySample> Prepare(Document document, AnimatorPlayRequest request,
            out LcAnScene scene, out double duration, out int count, out AnimatorPathHost pathCheck)
        {
            scene = AnimatorSceneReader.Resolve(document, request.SceneId) as LcAnScene;
            var track = scene?.Children.Count == 1 ? scene.Children[0] as LcAnSelectionAnim : null;
            if (scene == null || !scene.IsActive() || scene.IsInfinite() || track == null || !track.IsActive() ||
                track.Children.Count < 2 || track.Children.Count > 100)
                throw new ArgumentException("Playback requires one active translation-only object track.");
            duration = scene.CalcDuration(true);
            var scale = UnitConversion.ScaleFactor(document.Units, Units.Millimeters);
            if (!(duration > 0 && duration <= 3600) || !(scale > 0) || double.IsInfinity(scale)) throw new ArgumentException("Invalid duration or units.");
            double previous = -1;
            foreach (var item in track.Children)
            {
                AnimatorSceneQuery.CheckDeadline();
                var key = item as LcAnSelectionKeyFrame;
                if (key == null || key.GetElementsUsed() != (uint)LcAnSelectionKeyFrameElements.eELEM_TRANSLATE || !(key.GetTime() > previous && key.GetTime() <= duration) ||
                    (previous < 0 && key.GetTime() != 0)) throw new ArgumentException("Unsupported translation key.");
                using (var value = key.GetTranslation())
                    if (new[] { value.X, value.Y, value.Z }.Any(v => double.IsNaN(v) || Math.Abs(v * scale) > 1e6) ||
                        (previous < 0 && (value.X != 0 || value.Y != 0 || value.Z != 0))) throw new ArgumentException("Invalid translation key.");
                previous = key.GetTime();
            }
            var geometry = new List<ModelItem>();
            var visited = new HashSet<ModelItem>();
            using (var selection = track.GetSelection())
            {
                if (selection == null || !selection.HasExplicitSelection || selection.HasSelectionSources ||
                    selection.ExplicitSelection.Count < 1 || selection.ExplicitSelection.Count > 100)
                    throw new ArgumentException("Use 1-100 explicitly selected non-root nodes.");
                var pending = new Stack<ModelItem>(selection.ExplicitSelection);
                if (pending.Any(i => i.IsDisposed || i.Parent == null)) throw new ArgumentException("Model roots are unsupported.");
                var budget = 10000;
                while (pending.Count > 0)
                {
                    AnimatorSceneQuery.CheckDeadline();
                    var item = pending.Pop();
                    if (!visited.Add(item))
                    {
                        if (request.StationaryPaths != null) throw new ArgumentException("Overlapping moving scope.");
                        continue;
                    }
                    if (item.HasGeometry) geometry.Add(item);
                    else if (request.StationaryPaths != null && !item.Children.Any())
                        throw new ArgumentException("Moving scope contains unsupported leaves.");
                    foreach (var child in item.Children)
                    {
                        if (--budget < 0) throw new ArgumentException("Animator geometry traversal is too large.");
                        pending.Push(child);
                    }
                }
            }
            if (geometry.Count < 1 || geometry.Count > 1000) throw new ArgumentException("Use 1-1000 geometry items.");
            var initial = geometry.Select(item => { AnimatorSceneQuery.CheckDeadline(); return Pose(item); }).ToArray();
            AnimatorPlaySample Measure(bool restoring)
            {
                var current = new double[geometry.Count][];
                for (var i = 0; i < geometry.Count; i++)
                {
                    if (!restoring) AnimatorSceneQuery.CheckDeadline();
                    current[i] = Pose(geometry[i]);
                }
                return AnimatorPlayback.Measure(initial, current, scale, restoring);
            }
            pathCheck = request.StationaryPaths == null ? null :
                new AnimatorPathHost(document, request, geometry, visited, initial, Pose, scale);
            count = geometry.Count;
            return Measure;
        }
        private static double[] Pose(ModelItem item)
        {
            using (var geometry = item.Geometry)
            using (var transform = geometry.ActiveTransform)
            using (var translation = transform.Translation)
            using (var linear = transform.Linear)
            {
                var pose = new double[12];
                pose[0] = translation.X; pose[1] = translation.Y; pose[2] = translation.Z;
                for (var i = 0; i < 9; i++) pose[i + 3] = linear.Get(i / 3, i % 3);
                if (pose.Any(v => double.IsNaN(v) || double.IsInfinity(v))) throw new InvalidOperationException("Invalid geometry transform.");
                return pose;
            }
        }
    }
}
