using System;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.Agent.Services
{
    // Owned by the host's UI thread. All times come from a single monotonic clock.
    internal sealed class AutomationClearanceGuard
    {
        private const long SettleMs = 6000;
        private const long CooldownMs = 3000;
        private object _renderedView;
        private long _readyAt;
        private bool _inProgress;

        internal int Generation { get; private set; }

        internal static bool Applies(int apiMajor, bool automated)
        {
            // Navisworks Manage 2026 ships Autodesk.Navisworks.Api 23.x.
            return apiMajor == 23 && automated;
        }

        internal void Reset()
        {
            Generation++;
            _renderedView = null;
        }

        internal void ObserveCapture(int generation, object view, CaptureCurrentViewResponse capture, long now)
        {
            if (generation != Generation || view == null || capture == null || !capture.Apply || !capture.Captured ||
                capture.ImageWidth <= 0 || capture.ImageHeight <= 0 || Equals(_renderedView, view))
                return;
            _renderedView = view;
            _readyAt = now + SettleMs;
        }

        internal string Check(object view, long now)
        {
            if (view == null || !Equals(_renderedView, view))
            {
                if (_renderedView != null)
                    Reset();
                return "Navisworks 2026 Automation needs a rendered view. Run capture_current_view with apply=true on this view, then wait 6 seconds.";
            }
            if (_inProgress)
                return "A native clearance calculation is already running.";
            if (now < _readyAt)
                return "Navisworks 2026 Automation clearance is settling. Retry after " + (_readyAt - now) + " ms.";
            return null;
        }

        internal static string CheckItem(string side, bool hasGeometry, bool hasChildren)
        {
            return hasGeometry && !hasChildren ? null :
                "Navisworks 2026 Automation requires geometry leaves on side " + side +
                ". Narrow the selection with find_items_by_bbox(includeContainers=false) and pass a leaf match handle.";
        }

        internal string TryBegin(object view, long now)
        {
            var error = Check(view, now);
            if (error == null)
                _inProgress = true;
            return error;
        }

        internal void Finish(long now)
        {
            _inProgress = false;
            _readyAt = Math.Max(_readyAt, now + CooldownMs);
        }
    }
}
