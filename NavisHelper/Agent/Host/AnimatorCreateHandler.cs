using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;
#if NAVISHELPER_ANIMATOR_WRITE
using Autodesk.Navisworks.Api.Interop;
#endif

namespace NavisHelper.Agent.Host
{
    internal static class AnimatorCreateHandler
    {
#if NAVISHELPER_ANIMATOR_WRITE
        private static readonly AnimatorCreatePreview Preview = new AnimatorCreatePreview();
        private static Action _unwatch;
#endif
        internal static AnimatorCreateResponse Execute(Document document, AnimatorCreateRequest request)
        {
#if NAVISHELPER_ANIMATOR_WRITE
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
#else
            throw new AgentCommandException(ErrorCodes.CommandFailed, "animator_create_scene requires the verified Navisworks 2026/2027 SDK.");
#endif
        }
#if NAVISHELPER_ANIMATOR_WRITE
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
#endif
    }
}
