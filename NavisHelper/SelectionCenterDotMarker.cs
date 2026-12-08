using System;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Collections.Generic;
using System.Windows.Forms;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Plugins;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;
using NavisHelper.Core;
using NavisHelper.Core.Localization;
using Application = Autodesk.Navisworks.Api.Application;

namespace NavisHelper
{
    [Plugin("SelectionCenterDotMarker", "CBC", DisplayName = "Точки центров")]
    [AddInPlugin(AddInLocation.None)]
    public sealed class SelectionCenterDotMarker : AddInPlugin
    {
        private static int _selectionCenterDotBoundsFailureLogged;

        public override int Execute(params string[] parameters)
        {
            string title = UiLocalizationService.Current.GetString("SelectionCenterDotsTitle");
            var outcome = MarkSelection(Application.ActiveDocument, true, false, out _);
            if (outcome != null)
                MessageBox.Show(UiLocalizationService.Current.GetString(outcome), title,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }

        internal static string MarkSelection(Document document, bool showCenters, bool showNames, out int count)
        {
            count = 0;
            var selection = document == null || document.CurrentSelection == null ? null : document.CurrentSelection.SelectedItems;
            if (selection == null || selection.Count == 0)
                return "CommonNoSelection";

            const int limit = WorldMarkerOverlayPlanner.MaxStoredMarkers;
            const string group = "navishelper.panel-selection";
            var prefix = group + "-" + Guid.NewGuid().ToString("N") + "-";
            var markers = new List<WorldMarkerOverlaySpec>();
            foreach (ModelItem item in selection)
            {
                if (item == null) continue;
                try
                {
                    using (var bounds = item.BoundingBox())
                    {
                        if (bounds == null || bounds.IsEmpty) continue;
                        using (var center = bounds.Center)
                        {
                            if (!CanMark(center)) continue;
                            if (markers.Count == limit) return "Panel_Views_MarkerLimit";
                            markers.Add(new WorldMarkerOverlaySpec
                            {
                                Name = prefix + markers.Count.ToString(CultureInfo.InvariantCulture),
                                Group = group,
                                X = center.X, Y = center.Y, Z = center.Z,
                                Color = new WorldMarkerColor { R = 255, G = 150, B = 24 },
                                SizePx = showCenters ? 12 : WorldMarkerOverlayPlanner.MinSizePx,
                                Label = showNames ? GetLabel(item) : null,
                            });
                        }
                    }
                }
                catch (Exception ex)
                {
                    // Later failures are not logged to avoid flooding the log.
                    if (Interlocked.Exchange(ref _selectionCenterDotBoundsFailureLogged, 1) == 0)
                        Logger.Warn("Could not read item bounds or name for a selection marker: " + ex.Message, "SelectionCenterDotMarker");
                }
            }

            if (markers.Count == 0) return "SelectionCentersUnavailable";
            if (!WorldMarkerOverlayService.SetSelectionMarkers(document, markers, showCenters))
                return "Panel_Views_MarkerLimit";
            count = markers.Count;
            return null;
        }

        private static bool CanMark(Point3D center)
        {
            const double limit = WorldMarkerInputPolicy.MaxAbsoluteCoordinate;
            return center != null && Math.Abs(center.X) <= limit && Math.Abs(center.Y) <= limit && Math.Abs(center.Z) <= limit;
        }

        private static string GetLabel(ModelItem item)
        {
            var name = item.DisplayName;
            if (string.IsNullOrWhiteSpace(name)) name = item.ClassDisplayName ?? string.Empty;
            var cleaned = new StringBuilder(name.Length);
            for (var index = 0; index < name.Length; index++)
            {
                if (char.IsSurrogatePair(name, index))
                {
                    cleaned.Append(name, index, 2);
                    index++;
                }
                else if (!char.IsSurrogate(name[index]))
                    cleaned.Append(char.IsControl(name[index]) ? ' ' : name[index]);
            }

            var label = cleaned.ToString().Normalize(NormalizationForm.FormC).Trim();
            if (label.Length == 0) return UiLocalizationService.Current.GetString("Panel_Selection_HistoryObjectUnnamed");
            var length = Math.Min(label.Length, WorldMarkerInputPolicy.MaxLabelLength);
            if (char.IsHighSurrogate(label[length - 1])) length--;
            return label.Substring(0, length);
        }
    }
}
