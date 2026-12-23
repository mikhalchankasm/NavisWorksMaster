using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Session;

namespace NavisHelper.Agent.Services
{
    internal sealed class ItemAppearanceService
    {
        public ItemAppearanceResponse Read(Document document, ItemAppearanceRequest request, MatchSessionStore sessionStore)
        {
            request = request ?? new ItemAppearanceRequest();
            var items = ResolveGeometry(document, request.MatchHandles, request.UseSelection, sessionStore);
            var maxItems = ItemAppearanceRules.ClampMaxItems(request.MaxItems);
            var response = new ItemAppearanceResponse { ItemCount = items.Count, Truncated = items.Count > maxItems };
            foreach (var item in items)
            {
                var info = ReadAppearance(item);
                if (info.ColorOverridden || info.TransparencyOverridden)
                    response.OverriddenItemCount++;
                if (response.Items.Count < maxItems)
                {
                    info.DisplayName = item.DisplayName;
                    info.Path = SearchService.PrintItemPath(item);
                    response.Items.Add(info);
                }
            }
            return response;
        }

        public ResetAppearanceResponse Reset(Document document, ResetAppearanceRequest request, MatchSessionStore sessionStore,
            ClashIsolationService isolation)
        {
            request = request ?? new ResetAppearanceRequest();
            if (request.ResetAllPermanent == true)
            {
                var permanent = ItemAppearanceRules.ResetPermanent(request, isolation.HasActiveIsolationFor(document),
                    CheckResetBudget, () =>
                    {
                        using (var tx = document.BeginTransaction("NavisHelper MCP reset_appearance"))
                        {
                            CheckResetBudget();
                            document.Models.ResetAllPermanentMaterials();
                            CheckResetBudget();
                            tx.Commit();
                        }
                    });
                if (permanent.PermanentResetApplied)
                    RequestRedraw(document, permanent);
                return permanent;
            }
            if (request.ResetAllTemporary == true)
            {
                var temporary = ItemAppearanceRules.ResetTemporary(request, isolation.HasActiveIsolationFor(document),
                    CheckResetBudget, () => document.Models.ResetAllTemporaryMaterials());
                if (temporary.TemporaryResetApplied)
                    RequestRedraw(document, temporary);
                return temporary;
            }

            List<ModelItem> items;
            var response = ItemAppearanceRules.PrepareReset(
                ResolveTargets(document, request.MatchHandles, request.UseSelection, sessionStore, CheckResetBudget), request.Apply == true,
                target => ExpandGeometry(target, CheckResetBudget),
                item =>
                {
                    var info = ReadAppearance(item);
                    return info.ColorOverridden || info.TransparencyOverridden;
                },
                CheckResetBudget, out items);
            if (!response.Apply)
                return response;
            if (items.Count == 0)
            {
                response.Message = "No geometry items to reset; nothing changed.";
                return response;
            }

            // Every item is reset, not only those counted as overridden: the count compares
            // values rounded for display, so a transparency of 0.4 % or a colour within one
            // byte would be missed, and resetting an item without an override changes nothing.
            var targets = new ModelItemCollection();
            targets.AddRange(items);
            CheckResetBudget();
            using (var tx = document.BeginTransaction("NavisHelper reset appearance"))
            {
                CheckResetBudget();
                document.Models.ResetPermanentMaterials(targets);
                tx.Commit();
            }
            response.ResetItemCount = items.Count;
            response.Message = "Appearance overrides reset to original materials as one undo step.";
            RequestRedraw(document, response);
            return response;
        }

        private static void RequestRedraw(Document document, ResetAppearanceResponse response)
        {
            try
            {
                if (document.ActiveView != null)
                    document.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All);
            }
            catch (Exception exception)
            {
                response.Warnings.Add("Could not request redraw: " + exception.Message);
            }
        }

        private static ItemAppearanceInfo ReadAppearance(ModelItem item)
        {
            var geometry = item.Geometry;
            var original = geometry.OriginalColor;
            var current = geometry.PermanentColor;
            var info = new ItemAppearanceInfo
            {
                OriginalColorHex = original == null ? null : ItemAppearanceRules.ToHex(original.R, original.G, original.B),
                OriginalTransparency = ItemAppearanceRules.ToPercent(geometry.OriginalTransparency),
                CurrentColorHex = current == null ? null : ItemAppearanceRules.ToHex(current.R, current.G, current.B),
                CurrentTransparency = ItemAppearanceRules.ToPercent(geometry.PermanentTransparency),
            };
            info.ColorOverridden = ItemAppearanceRules.ColorDiffers(info.OriginalColorHex, info.CurrentColorHex);
            info.TransparencyOverridden = info.OriginalTransparency != info.CurrentTransparency;
            return info;
        }

        private static List<ModelItem> ResolveGeometry(Document document, IList<string> handles, bool? useSelection,
            MatchSessionStore sessionStore)
        {
            return ResolveTargets(document, handles, useSelection, sessionStore, () => { })
                .Distinct().ToList().SelectMany(target => ExpandGeometry(target, () => { })).Distinct().ToList();
        }

        private static IEnumerable<ModelItem> ExpandGeometry(ModelItem target, Action checkpoint)
        {
            if (target.HasGeometry)
                yield return target;
            else
                foreach (var item in target.Descendants)
                {
                    checkpoint();
                    if (item.HasGeometry) yield return item;
                }
        }

        private static void CheckResetBudget()
        {
            var deadline = HostRequestDeadline.Current;
            if (deadline != null && deadline.ShouldStop)
                throw new AgentCommandException(deadline.IsCancelled ? ErrorCodes.OperationCancelled : ErrorCodes.RequestTimeout,
                    "reset_appearance stopped before mutation during target/geometry/material preparation.");
        }

        private static IEnumerable<ModelItem> ResolveTargets(Document document, IList<string> handles, bool? useSelection,
            MatchSessionStore sessionStore, Action checkpoint)
        {
            var error = ItemAppearanceRules.DescribeTargetError(handles, useSelection);
            if (error != null)
                throw new AgentCommandException(ErrorCodes.SchemaViolation, error);

            checkpoint();
            if (useSelection == true)
            {
                foreach (var item in document.CurrentSelection.SelectedItems)
                {
                    checkpoint();
                    if (item != null) yield return item;
                }
            }
            else
            {
                foreach (var handle in handles.Where(value => !string.IsNullOrWhiteSpace(value)))
                {
                    checkpoint();
                    IList<ModelItem> resolved;
                    string reason;
                    if (!sessionStore.TryGet(handle, out resolved, out reason) || resolved == null)
                    {
                        var detail = string.IsNullOrWhiteSpace(reason) ? "stale or not found" : reason;
                        throw new AgentCommandException(ErrorCodes.StaleMatchReference,
                            "matchHandle '" + handle + "' cannot be resolved (" + detail + "). Re-run find_items or pass useSelection=true to inspect the current selection.");
                    }
                    foreach (var item in resolved)
                    {
                        checkpoint();
                        if (item != null) yield return item;
                    }
                }
            }
        }
    }
}
