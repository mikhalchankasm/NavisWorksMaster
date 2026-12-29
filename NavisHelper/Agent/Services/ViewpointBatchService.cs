using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Session;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    /// <summary>
    /// Saves many viewpoints from position, target and up in one call. Navisworks computes each
    /// orientation; the camera, selection, redlines and visibility are put back afterwards (#1249).
    /// </summary>
    internal sealed class ViewpointBatchService
    {
        private readonly DocumentCommandService _viewpointCommands;

        public ViewpointBatchService(DocumentCommandService viewpointCommands)
        {
            _viewpointCommands = viewpointCommands ?? throw new ArgumentNullException(nameof(viewpointCommands));
        }

        public CreateViewpointsBatchResponse Execute(Document document, CreateViewpointsBatchRequest request, MatchSessionStore sessionStore)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            if (sessionStore == null) throw new ArgumentNullException(nameof(sessionStore));
            if (document.ActiveView == null || document.CurrentViewpoint == null)
                throw new AgentCommandException(ErrorCodes.NoActiveView, "There is no active view.");
            if (document.SavedViewpoints == null || document.SavedViewpoints.RootItem == null)
                throw new AgentCommandException(ErrorCodes.SavedViewpointNotFound, "The active document has no saved viewpoints collection.");

            List<ViewpointBatchPlanItem> plan;
            try
            {
                plan = ViewpointBatchRules.Plan(request, DocumentCommandService.NormalizeFolderPath);
            }
            catch (ArgumentException exception)
            {
                throw new AgentCommandException(ErrorCodes.SchemaViolation, exception.Message);
            }

            // Every handle is read before the first save: saving changes the document, which can clear the handles.
            var isolated = ResolveIsolation(plan, sessionStore);
            using (var current = document.CurrentViewpoint.CreateCopy())
                ResolveHeightFields(plan, ViewpointCameraCommandService.ReadCamera(current));
            var response = new CreateViewpointsBatchResponse { Apply = request.Apply == true, ViewCount = plan.Count };
            for (var index = 0; index < plan.Count; index++)
            {
                ThrowIfStopped();
                response.Views.Add(new ViewpointBatchResult
                {
                    Index = index,
                    Name = plan[index].Name,
                    FolderPath = plan[index].FolderPath,
                    IsolatedItemCount = isolated[index]?.Count,
                    NameConflict = HasNameConflict(document, plan[index]),
                });
            }
            response.ConflictCount = response.Views.Count(view => view.NameConflict);
            if (response.ConflictCount > 0 && response.Apply)
                throw new AgentCommandException(ErrorCodes.ViewpointNameConflict, response.ConflictCount +
                    " viewpoint name(s) already exist in their target folders, for example views[" +
                    response.Views.First(view => view.NameConflict).Index + "]. Nothing was saved.");
            if (response.ConflictCount > 0)
                response.Warnings.Add(response.ConflictCount + " viewpoint name(s) already exist in their target folders; apply=true will fail.");
            if (!response.Apply)
            {
                response.Message = "Dry-run: no viewpoints were saved and the active view was not changed.";
                return response;
            }

            Save(document, plan, isolated, response);
            response.Applied = response.CreatedCount > 0;
            response.Partial = response.CreatedCount < response.ViewCount;
            response.Message = "Saved " + response.CreatedCount + " of " + response.ViewCount + " viewpoints.";
            return response;
        }

        private void Save(Document document, IList<ViewpointBatchPlanItem> plan, IList<List<ModelItem>> isolated,
            CreateViewpointsBatchResponse response)
        {
            var view = document.ActiveView;
            using (var savedSelection = new ModelItemCollection())
            using (var savedViewpoint = document.CurrentViewpoint.CreateCopy())
            {
                savedSelection.AddRange(document.CurrentSelection.SelectedItems);
                var savedRedlines = view.GetRedlines();
                var isolation = new TemporaryIsolation(document);
                var isolationReady = false;
                try
                {
                    for (var index = 0; index < plan.Count; index++)
                    {
                        var deadline = HostRequestDeadline.Current;
                        if (deadline != null && deadline.ShouldStop)
                        {
                            MarkNotCreated(response, index, "the request was " +
                                (deadline.IsCancelled ? "cancelled" : "stopped at the host request deadline"));
                            break;
                        }
                        try
                        {
                            if (isolated[index] != null && !isolationReady)
                                isolation.Apply(isolated[index]);
                            isolationReady = true;
                            SaveView(document, plan[index], isolated[index] != null, savedViewpoint, response);
                            response.Views[index].Created = true;
                            response.CreatedCount++;
                        }
                        catch (Exception exception)
                        {
                            response.Views[index].Error = exception.Message;
                        }

                        // Several cameras on the same objects keep the isolation instead of rebuilding it.
                        if (isolationReady && index + 1 < plan.Count && ReferenceEquals(isolated[index + 1], isolated[index]))
                            continue;
                        isolationReady = false;
                        string restoreError;
                        if (!isolation.TryRestore(out restoreError))
                        {
                            // The next views would be saved with the wrong objects hidden.
                            MarkNotCreated(response, index + 1, "the visibility of the model could not be restored: " + restoreError);
                            break;
                        }
                    }
                }
                finally
                {
                    string restoreError;
                    if (!isolation.TryRestore(out restoreError))
                        response.Warnings.Add("Could not restore visibility: " + restoreError + " Some objects may still be hidden or shown.");
                    Restore(() => document.CurrentViewpoint.CopyFrom(savedViewpoint), "camera", response);
                    Restore(() => RestoreRedlines(view, savedRedlines), "redlines", response);
                    Restore(() => document.CurrentSelection.CopyFrom(savedSelection), "selection", response);
                    Restore(() => view.RequestDelayedRedraw(ViewRedrawRequests.All), "the redraw", response);
                }
            }
        }

        private void SaveView(Document document, ViewpointBatchPlanItem item, bool isolated, Viewpoint original,
            CreateViewpointsBatchResponse response)
        {
            using (var candidate = original.CreateCopy())
            {
                ViewpointCameraCommandService.ApplyPlan(candidate, item.Camera, "exact");
                document.CurrentViewpoint.CopyFrom(candidate);
            }
            using (var applied = document.CurrentViewpoint.CreateCopy())
            {
                var observed = ViewpointCameraCommandService.ReadCamera(applied);
                if (!ViewpointCameraPresetPlanHelper.ProjectionMatches(item.Camera, observed.Projection) ||
                    !ViewpointCameraPresetPlanHelper.OrientationMatches(item.Camera, observed.Direction, observed.Up))
                    throw new InvalidOperationException("Navisworks did not accept the requested projection or orientation; the view was not saved.");
            }
            RedlineJsonSanitizer.SetSupportedRedlines(document.ActiveView, ItemViewpointsService.EmptyRedlines, response.Warnings);
            // Hiding a large model takes time; a view must not appear after the request was stopped.
            if (HostRequestDeadline.Current?.ShouldStop == true)
                throw new OperationCanceledException("Not created: the request was stopped before the view was saved.");
            _viewpointCommands.CreateViewpoint(document, new CreateViewpointRequest
            {
                Name = item.Name, FolderPath = item.FolderPath, SaveAppearanceOverrides = isolated, Apply = true,
            });
        }

        private static bool HasNameConflict(Document document, ViewpointBatchPlanItem item)
        {
            GroupItem folder;
            bool folderExists;
            int createdFolders;
            DocumentCommandService.TryResolveSavedViewpointFolder(document.SavedViewpoints, item.FolderPath, false,
                out folder, out folderExists, out createdFolders);
            return folderExists && DocumentCommandService.SavedItemExists(folder, item.Name);
        }

        private static void ResolveHeightFields(IList<ViewpointBatchPlanItem> plan, ViewpointCameraPlan current)
        {
            for (var index = 0; index < plan.Count; index++)
            {
                try { plan[index].Camera.HeightField = ViewpointBatchRules.ResolveHeightField(plan[index].Camera, current); }
                catch (ArgumentException exception)
                {
                    throw new AgentCommandException(ErrorCodes.SchemaViolation, "views[" + index + "]: " + exception.Message + " Nothing was saved.");
                }
            }
        }

        /// <summary>Views that isolate the same handles share one list, so many cameras on one large object stay cheap.</summary>
        private static List<List<ModelItem>> ResolveIsolation(IList<ViewpointBatchPlanItem> plan, MatchSessionStore store)
        {
            var known = new Dictionary<string, List<ModelItem>>(StringComparer.OrdinalIgnoreCase);
            var isolated = new List<List<ModelItem>>();
            for (var index = 0; index < plan.Count; index++)
            {
                var handles = plan[index].IsolateHandles;
                var key = string.Concat(handles.Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(handle => handle, StringComparer.OrdinalIgnoreCase).Select(handle => handle.Length + ":" + handle));
                List<ModelItem> items = null;
                if (handles.Count > 0 && !known.TryGetValue(key, out items))
                    known[key] = items = ResolveItems(handles, store, "views[" + index + "].isolateHandles");
                isolated.Add(items);
            }
            return isolated;
        }

        private static List<ModelItem> ResolveItems(IList<string> handles, MatchSessionStore store, string source)
        {
            var items = new HashSet<ModelItem>();
            foreach (var handle in handles)
            {
                ThrowIfStopped();
                IList<ModelItem> matches;
                string reason;
                if (!store.TryGet(handle, out matches, out reason) || matches == null)
                    throw new AgentCommandException(ErrorCodes.StaleMatchReference,
                        source + ": " + handle + " is stale or was not found. " + reason + " Nothing was saved. Re-run find_items and retry.");
                items.UnionWith(matches.Where(item => item != null));
            }
            // Isolating nothing would save a view with the whole model hidden.
            if (items.Count == 0)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, source + " hold no items. Nothing was saved.");
            return items.ToList();
        }

        private static void MarkNotCreated(CreateViewpointsBatchResponse response, int firstSkipped, string reason)
        {
            for (var index = firstSkipped; index < response.Views.Count; index++)
                response.Views[index].Error = "Not created: " + reason + ".";
            response.Warnings.Add("Stopped after " + response.CreatedCount + " of " + response.ViewCount + " viewpoints: " + reason + ".");
        }

        private static void ThrowIfStopped()
        {
            if (HostRequestDeadline.Current?.ShouldStop == true)
                throw new OperationCanceledException("The request was stopped during the checks. Nothing was saved.");
        }

        private static void RestoreRedlines(View view, string saved)
        {
            view.SetRedlines(saved);
            // Navisworks can drop markup it does not accept here without an error.
            int before, after;
            if (ClashDocumentStateService.TryCountRedlinePrimitives(saved, out before) && before > 0 &&
                (!ClashDocumentStateService.TryCountRedlinePrimitives(view.GetRedlines(), out after) || after < before))
                throw new InvalidOperationException("Navisworks did not accept all of the " + before + " marks.");
        }

        private static void Restore(Action action, string state, CreateViewpointsBatchResponse response)
        {
            try { action(); }
            catch (Exception exception) { response.Warnings.Add("Could not restore " + state + ": " + exception.Message); }
        }

        /// <summary>
        /// Hides everything but the given items and remembers exactly what it changed.
        /// Objects that were already hidden inside a given item stay hidden.
        /// </summary>
        private sealed class TemporaryIsolation
        {
            private readonly Document _document;
            private ModelItemCollection _hidden;
            private ModelItemCollection _revealed;

            public TemporaryIsolation(Document document)
            {
                _document = document;
            }

            public void Apply(IEnumerable<ModelItem> items)
            {
                var kept = new HashSet<ModelItem>(items);
                var path = new HashSet<ModelItem>();
                foreach (var item in kept)
                {
                    ThrowIfStopped();
                    for (var parent = item.Parent; parent != null && path.Add(parent); parent = parent.Parent) { }
                }

                var revealed = new ModelItemCollection();
                var wasHidden = new HashSet<ModelItem>();
                foreach (var item in kept.Concat(path).Distinct())
                {
                    ThrowIfStopped();
                    if (!item.IsHidden) continue;
                    revealed.Add(item);
                    wasHidden.Add(item);
                }
                // Remembered before each change, so a failed native call can still be undone.
                _revealed = revealed;
                if (revealed.Count > 0)
                    _document.Models.SetHidden(revealed, false);

                var hidden = new ModelItemCollection();
                try
                {
                    using (var roots = _document.Models.CreateCollectionFromRootItems())
                        foreach (ModelItem root in roots)
                            ViewpointIsolationRules.CollectOutside(root, item => item.Children, item => item.IsHidden,
                                kept, path, wasHidden, hidden.Add, ThrowIfStopped);
                }
                catch
                {
                    hidden.Dispose();
                    throw;
                }
                _hidden = hidden;
                if (hidden.Count > 0)
                    _document.Models.SetHidden(hidden, true);
            }

            public bool TryRestore(out string error)
            {
                // Each half is tried on its own: a failure to show objects must not keep the others revealed.
                var showError = SetBack(ref _hidden, false);
                var hideError = SetBack(ref _revealed, true);
                error = showError ?? hideError;
                return error == null;
            }

            private string SetBack(ref ModelItemCollection items, bool hidden)
            {
                try
                {
                    if (items != null && items.Count > 0)
                        _document.Models.SetHidden(items, hidden);
                    items?.Dispose();
                    items = null;
                    return null;
                }
                catch (Exception exception)
                {
                    return exception.Message;
                }
            }

            private static void ThrowIfStopped()
            {
                if (HostRequestDeadline.Current?.ShouldStop == true)
                    throw new OperationCanceledException("The request was stopped while the objects to hide were being collected.");
            }
        }
    }
}
