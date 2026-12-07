using System;
using System.Collections.Generic;
using Autodesk.Navisworks.Api;
using NavisHelper.Core;

namespace NavisHelper.Agent.Services
{
    internal static class ClashDocumentStateService
    {
        public static ClashDocumentStateSnapshot Capture(Document document, string operationContext)
        {
            var snapshot = new ClashDocumentStateSnapshot();
            var warnings = new List<string>();
            try
            {
                snapshot.Viewpoint = document.CurrentViewpoint == null ? null : document.CurrentViewpoint.CreateCopy();
            }
            catch (Exception ex)
            {
                warnings.Add("viewpoint: " + ex.Message);
            }

            try
            {
                snapshot.Selection = new ModelItemCollection();
                if (document.CurrentSelection != null && document.CurrentSelection.SelectedItems != null)
                    snapshot.Selection.CopyFrom(document.CurrentSelection.SelectedItems);
            }
            catch (Exception ex)
            {
                snapshot.Selection = null;
                warnings.Add("selection: " + ex.Message);
            }

            try
            {
                if (document.ActiveView == null)
                {
                    snapshot.ClippingCaptureFailed = true;
                }
                else
                {
                    snapshot.ClippingPlanes = document.ActiveView.GetClippingPlanes();
                    snapshot.HasClippingPlanes = true;
                }
            }
            catch (Exception ex)
            {
                snapshot.ClippingCaptureFailed = true;
                warnings.Add("clipping: " + ex.Message);
            }

            try
            {
                if (document.ActiveView != null)
                {
                    snapshot.Redlines = document.ActiveView.GetRedlines();
                    snapshot.HasRedlines = true;
                }
            }
            catch (Exception ex)
            {
                warnings.Add("redlines: " + ex.Message);
            }

            if (warnings.Count > 0)
            {
                snapshot.Warning = "Could not capture original Navisworks view/selection/clipping before "
                    + operationContext + ": " + string.Join("; ", warnings);
                Logger.Error(snapshot.Warning, "ClashMcp");
            }

            return snapshot;
        }

        public static void RestoreViewpoint(Document document, ClashDocumentStateSnapshot snapshot)
        {
            if (document == null || snapshot == null || snapshot.Viewpoint == null || document.CurrentViewpoint == null)
                return;

            document.CurrentViewpoint.CopyFrom(snapshot.Viewpoint);
        }

        public static string RestoreAll(Document document, ClashDocumentStateSnapshot snapshot, string operationContext)
        {
            var warnings = new List<string>();
            var clippingWarning = RestoreClippingPlanes(document, snapshot);
            if (!string.IsNullOrEmpty(clippingWarning))
                warnings.Add(clippingWarning);

            try
            {
                RestoreViewpoint(document, snapshot);
            }
            catch (Exception ex)
            {
                var warning = "Could not restore Navisworks viewpoint after " + operationContext + ": " + ex.Message;
                Logger.Error(warning, "ClashMcp");
                warnings.Add(warning);
            }

            try
            {
                if (snapshot != null && snapshot.Selection != null)
                    document.CurrentSelection.CopyFrom(snapshot.Selection);
            }
            catch (Exception ex)
            {
                var warning = "Could not restore Navisworks selection after " + operationContext + ": " + ex.Message;
                Logger.Error(warning, "ClashMcp");
                warnings.Add(warning);
            }

            try
            {
                RestoreRedlines(document, snapshot);
            }
            catch (Exception ex)
            {
                var warning = "Could not restore Navisworks redlines after " + operationContext + ": " + ex.Message;
                Logger.Error(warning, "ClashMcp");
                warnings.Add(warning);
            }

            return string.Join("; ", warnings);
        }

        private static void RestoreRedlines(Document document, ClashDocumentStateSnapshot snapshot)
        {
            if (document == null || snapshot == null || !snapshot.HasRedlines || document.ActiveView == null)
                return;

            document.ActiveView.SetRedlines(snapshot.Redlines);
        }

        private static string RestoreClippingPlanes(Document document, ClashDocumentStateSnapshot snapshot)
        {
            if (snapshot != null && snapshot.ClippingCaptureFailed)
                return string.Empty;

            try
            {
                if (document == null)
                    return string.Empty;

                if (document.ActiveView == null)
                    return snapshot != null && snapshot.HasClippingPlanes
                        ? "Could not restore clipping planes: no active view."
                        : string.Empty;

                if (snapshot != null && snapshot.HasClippingPlanes && !string.IsNullOrWhiteSpace(snapshot.ClippingPlanes))
                {
                    if (!document.ActiveView.TrySetClippingPlanes(snapshot.ClippingPlanes))
                        document.ActiveView.SetClippingPlanes(snapshot.ClippingPlanes);
                    document.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.All);
                    return string.Empty;
                }

                SectionBoxHelper.Disable();
            }
            catch (Exception ex)
            {
                var warning = "Failed to restore clash report clipping planes: " + ex.Message;
                Logger.Error(warning, "ClashMcp");
                try
                {
                    SectionBoxHelper.Disable();
                }
                catch (Exception disableEx)
                {
                    var disableWarning = "Failed to disable section box after clipping restore failure: " + disableEx.Message;
                    Logger.Error(disableWarning, "ClashMcp");
                    warning += "; " + disableWarning;
                }

                return warning;
            }

            return string.Empty;
        }
    }

    internal sealed class ClashDocumentStateSnapshot
    {
        public Viewpoint Viewpoint;
        public ModelItemCollection Selection;
        public string ClippingPlanes = string.Empty;
        public bool HasClippingPlanes;
        public bool ClippingCaptureFailed;
        public string Redlines = string.Empty;
        public bool HasRedlines;
        public string Warning = string.Empty;
    }
}
