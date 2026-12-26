using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Interop;
using Autodesk.Navisworks.Api.Timeliner;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;

namespace NavisHelper.Agent.Host
{
    internal static class TimelinerSimulationHandler
    {
        internal static TimelinerSimulationResponse Execute(Document document, TimelinerSimulationRequest request)
        {
            try { return Run(document, request); }
            catch (ArgumentException ex) { throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message); }
            catch (NotSupportedException) { throw new AgentCommandException(ErrorCodes.CommandFailed, "Native TimeLiner simulation is unavailable."); }
        }
        private static TimelinerSimulationResponse Run(Document document, TimelinerSimulationRequest request)
        {
            TimelinerSimulation.Validate(request);
            if (document == null || document.IsDisposed || document.IsClear)
                throw new AgentCommandException(ErrorCodes.NoActiveDocument, "TimeLiner requires an active document.");
            var timeliner = DocumentTimeliner.TimelinerInstance(document);
            var helper = LcTlSimulationHelper.Instance;
            if (timeliner == null || helper == null) throw new NotSupportedException();
            var state = helper.GetSimulationState();
            if (helper.IsGUIActive() || state != LcTlSimulationHelperSimulationState.eSTOPPED_AT_START)
                throw new InvalidOperationException("TimeLiner simulation is already active or busy.");
            TimelinerTask task = null;
            var tasks = timeliner.Tasks.Cast<TimelinerTask>();
            var remaining = 10000;
            foreach (var segment in request.IndexPath.Split('/'))
            {
                AnimatorSceneQuery.CheckDeadline();
                var slot = int.Parse(segment, CultureInfo.InvariantCulture);
                if (slot >= remaining) throw new ArgumentException("TimeLiner lookup exceeds 10000 tasks.");
                remaining -= slot + 1;
                task = tasks.ElementAtOrDefault(slot);
                if (task == null) throw new ArgumentException("TimeLiner task indexPath does not exist.");
                tasks = task.Children.Cast<TimelinerTask>();
            }
            var measure = AnimatorPlayHandler.Prepare(document, new AnimatorPlayRequest { SceneId = request.SceneId }, out var scene, out _, out var count, out _);
            if (!task.IsEnabled || task.AnimationPath == null || task.AnimationPath.IsNull || !Equals(document.ResolveReference(task.AnimationPath), scene) ||
                task.AnimationBehavior != AnimationBehavior.Scale)
                throw new InvalidOperationException("TimeLiner animation link is missing, stale, disabled or not Scale.");
            var pending = new Stack<TimelinerTask>();
            var visited = new HashSet<TimelinerTask>();
            void Add(IEnumerable<TimelinerTask> children)
            {
                foreach (var child in children)
                {
                    AnimatorSceneQuery.CheckDeadline();
                    if (pending.Count + visited.Count >= 10000) throw new ArgumentException("TimeLiner tree is too large.");
                    pending.Push(child);
                }
            }
            Add(timeliner.Tasks.Cast<TimelinerTask>());
            while (pending.Count > 0)
            {
                AnimatorSceneQuery.CheckDeadline();
                var other = pending.Pop();
                if (!visited.Add(other) || visited.Count > 10000) throw new ArgumentException("TimeLiner tree is too large or cyclic.");
                if (!Equals(other, task) && other.IsEnabled && other.AnimationPath != null && !other.AnimationPath.IsNull)
                    throw new InvalidOperationException("Another TimeLiner animation could drive motion.");
                Add(other.Children.Cast<TimelinerTask>());
            }
            using (var player = new LcAnPlayer(document.State))
            {
                var engine = player.GetEngine();
                if (engine == null) throw new NotSupportedException();
                if (engine.IsActive() || engine.IsPlaying()) throw new InvalidOperationException("Animator is already active or busy.");
                var view = helper.GetViewType();
                using (HostRequestDeadline.BeginWithCap(15000))
                {
                    var result = TimelinerSimulation.Run(request, task.PlannedStartDate, task.PlannedEndDate,
                        () =>
                        {
                            // Reset a cold clock before native activation. Manual seeks can leave the UI at the range start.
                            if (helper.GetSimulationTime() == new DateTime(1970, 1, 1)) helper.Stop();
                            helper.SetGUIActive(true);
                            helper.Pause();
                            if (helper.GetViewType() != LcTlSimulationHelperViewType.ePLANNED || !helper.GetTimeControlsValid())
                                throw new NotSupportedException();
                            return Tuple.Create(helper.GetStartTime(), helper.GetEndTime());
                        },
                        date =>
                        {
                            helper.SetSimulationTime(date);
                            var observed = helper.GetSimulationTime();
                            return new TimelinerSimulationSample { ObservedDate = observed,
                                TaskActive = helper.IsActiveTask(task), Displacement = measure(false) };
                        },
                        () => { try { helper.Stop(); } finally { helper.SetGUIActive(false); } },
                        () =>
                        {
                            measure(true);
                            return !helper.IsGUIActive() && helper.GetSimulationState() == state &&
                                helper.GetViewType() == view && !engine.IsActive() && !engine.IsPlaying();
                        }, () => helper.GetSimulationTime());
                    result.GeometryCount = count;
                    return result;
                }
            }
        }
    }

    internal static class TimelinerAnimationHandler
    {
        private static readonly TimelinerAnimationPreview Preview = new TimelinerAnimationPreview();
        private static Action _unwatch;
        private static void Unwatch() { var release = _unwatch; _unwatch = null; release?.Invoke(); }
        internal static TimelinerAnimationResponse Execute(Document document, TimelinerAnimationRequest request)
        {
            try
            {
                if (request == null || !request.Apply) { Preview.Clear(); Unwatch(); }
                TimelinerAnimationResponse result = null;
                if (request != null && request.Apply)
                    Preview.Consume(request, () => { Unwatch(); result = Run(document, request); });
                else result = Run(document, request);
                return result;
            }
            catch (ArgumentException ex) { throw new AgentCommandException(ErrorCodes.SchemaViolation, ex.Message); }
            finally { if (request != null && request.Apply) Unwatch(); }
        }
        private static TimelinerAnimationResponse Run(Document document, TimelinerAnimationRequest request)
        {
            TimelinerAnimationPreview.Validate(request);
            if (document == null || document.IsDisposed || document.IsClear)
                throw new AgentCommandException(ErrorCodes.NoActiveDocument, "TimeLiner requires an active document.");
            var scene = AnimatorSceneReader.Resolve(document, request.SceneId) as LcAnScene;
            AnimatorSceneRow row = null;
            for (var offset = 0; offset < 1000 && row == null; offset += 100)
            {
                var page = AnimatorSceneReader.List(document, new AnimatorScenesRequest { Offset = offset, Limit = 100 });
                row = page.Scenes.SingleOrDefault(s => s.SceneId == request.SceneId);
                if (!page.HasMore) break;
            }
            if (scene == null || row == null || row.Kind != "object") throw new ArgumentException("An unambiguous object scene is required.");
            var timeline = DocumentTimeliner.TimelinerInstance(document);
            var before = Capture(document, timeline);
            var targetIndex = before.Rows.Tasks.FindIndex(t => t.IndexPath == request.IndexPath);
            if (targetIndex < 0) throw new ArgumentException("Task index path is stale or missing.");
            var target = before.Tasks[targetIndex];
            var prior = target.AnimationPath;
            var hasLink = prior != null && !prior.IsNull;
            var priorScene = hasLink ? document.ResolveReference(prior) : null;
            if (request.Apply) TimelinerAnimationPreview.GuardLink(hasLink, Equals(priorScene, scene));
            var result = new TimelinerAnimationResponse { Available = true, Task = before.Rows.Tasks[targetIndex], Scene = row,
                GeometryCount = before.Geometry[targetIndex].Length,
                GeometryNames = before.Geometry[targetIndex].Take(20).Select(i => i.DisplayName).ToArray(),
                PriorSceneName = priorScene?.DisplayName, PriorDocumentPartId = hasLink ? prior.DocumentPartId : null,
                PriorSavedItemId = hasLink ? prior.SavedItemId : null, PriorBehavior = target.AnimationBehavior.ToString(),
                SceneDurationSeconds = scene.CalcDuration(true) };
            if (hasLink && !Equals(priorScene, scene))
            {
                result.Reason = "A different or unresolved animation is assigned. Replacement is prohibited.";
                return result;
            }
            if (!request.Apply)
            {
                var identity = ClashIsolationDocumentIdentity.Capture(document);
                var models = document.Models.RootItems.ToArray();
                var sceneId = request.SceneId;
                var expiry = new System.Windows.Forms.Timer { Interval = 120000 };
                void Invalidate(object sender, EventArgs args) { Preview.Clear(); Unwatch(); }
                _unwatch = () =>
                {
                    expiry.Dispose();
                    if (document.IsDisposed) return;
                    document.TransactionBeginning -= Invalidate;
                    document.TransactionEnded -= Invalidate;
                    document.FilesUpdating -= Invalidate;
                    document.Models.CollectionChanged -= Invalidate;
                };
                expiry.Tick += Invalidate;
                expiry.Start();
                document.TransactionBeginning += Invalidate;
                document.TransactionEnded += Invalidate;
                document.FilesUpdating += Invalidate;
                document.Models.CollectionChanged += Invalidate;
                result.PreviewToken = Preview.Issue(request, () => !document.IsDisposed &&
                    ReferenceEquals(document, Application.ActiveDocument) && identity.Matches(document) &&
                    models.SequenceEqual(document.Models.RootItems) && Equals(scene, AnimatorSceneReader.Resolve(document, sceneId)) &&
                    Same(before, Capture(document, timeline), -1));
                return result;
            }
            using (var path = new SavedItemReference())
            using (var copy = target.CreateCopy())
            using (var transaction = document.BeginTransaction("NavisHelper timeliner_bind_animation"))
            {
                if (!Same(before, Capture(document, timeline), -1) || !Equals(scene, AnimatorSceneReader.Resolve(document, request.SceneId)))
                    throw new ArgumentException("Animation binding changed before the write; preview again.");
                LcAnSavedAnimationsElement.Get(document.State).MakePath(scene, path);
                if (path.IsNull || !Equals(document.ResolveReference(path), scene)) throw new InvalidOperationException("Scene reference is invalid.");
                copy.AnimationPath = path;
                copy.AnimationBehavior = AnimationBehavior.Scale;
                var index = int.Parse(request.IndexPath.Split('/').Last(), CultureInfo.InvariantCulture);
                void Edit()
                {
                    if (request.IndexPath.Contains("/")) timeline.TaskEdit(target.Parent, index, copy);
                    else timeline.TaskEdit(index, copy);
                }
                TimelinerAnimationPreview.WriteVerified(Edit, () =>
                {
                    var after = Capture(document, timeline);
                    if (!Same(before, after, targetIndex)) return false;
                    var saved = after.Tasks[targetIndex];
                    var reference = saved.AnimationPath;
                    result.ReadbackDocumentPartId = reference?.DocumentPartId;
                    result.ReadbackSavedItemId = reference?.SavedItemId;
                    result.ReadbackBehavior = saved.AnimationBehavior.ToString();
                    return reference != null && !reference.IsNull && TimelinerAnimationPreview.ReadbackMatches(
                        path.DocumentPartId, path.SavedItemId, result.ReadbackDocumentPartId, result.ReadbackSavedItemId,
                        Equals(document.ResolveReference(reference), scene), result.ReadbackBehavior);
                }, () => transaction.Commit());
            }
            result.Applied = result.Verified = true;
            return result;
        }
        private sealed class State
        {
            internal TimelinerSnapshot Rows;
            internal string Digest;
            internal readonly List<TimelinerTask> Tasks = new List<TimelinerTask>();
            internal readonly List<ModelItem[]> Geometry = new List<ModelItem[]>();
            internal readonly List<string> Links = new List<string>(), Behaviors = new List<string>();
        }
        private static State Capture(Document document, DocumentTimeliner timeline)
        {
            var state = new State { Rows = TimelinerReader.Read(document) };
            state.Digest = TimelinerCsv.Fingerprint(state.Rows);
            var seen = new HashSet<SavedItem>();
            var remaining = 100000;
            void Visit(IEnumerable<SavedItem> children, int depth)
            {
                foreach (var child in children)
                {
                    AnimatorSceneQuery.CheckDeadline();
                    var task = child as TimelinerTask;
                    if (task == null || depth > 128 || seen.Count >= 100000 || !seen.Add(task))
                        throw new ArgumentException("TimeLiner task hierarchy is ambiguous or too large.");
                    state.Tasks.Add(task);
                    using (var selected = task.Selection.GetSelectedItems(document))
                    {
                        if (selected.Count > remaining) throw new ArgumentException("Schedule exceeds 100000 assigned items.");
                        remaining -= selected.Count;
                        state.Geometry.Add(selected.ToArray());
                    }
                    state.Links.Add(Link(task)); state.Behaviors.Add(task.AnimationBehavior.ToString());
                    Visit(task.Children, depth + 1);
                }
            }
            Visit(timeline.Tasks, 0);
            if (state.Tasks.Count != state.Rows.Tasks.Count) throw new InvalidOperationException("Task snapshot mismatch.");
            return state;
        }
        private static string Link(TimelinerTask task)
        {
            var path = task.AnimationPath;
            return path == null || path.IsNull ? null : path.DocumentPartId.Length + ":" + path.DocumentPartId + path.SavedItemId;
        }
        private static bool Same(State before, State after, int edited)
        {
            if (before.Digest != after.Digest || before.Tasks.Count != after.Tasks.Count) return false;
            for (var i = 0; i < before.Tasks.Count; i++)
            {
                AnimatorSceneQuery.CheckDeadline();
                if (!new HashSet<ModelItem>(before.Geometry[i]).SetEquals(after.Geometry[i]) || (i != edited &&
                    (!Equals(before.Tasks[i], after.Tasks[i]) || before.Links[i] != after.Links[i] || before.Behaviors[i] != after.Behaviors[i])))
                    return false;
            }
            return true;
        }
    }
}
