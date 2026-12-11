using System;
using System.Windows.Forms;
using System.Windows.Forms.Integration;
using Autodesk.Navisworks.Api.Plugins;
using NavisHelper.Agent;
using NavisHelper.WPF;

namespace NavisHelper
{
    [Plugin("NavisHelperDockPane", "CBC",
        DisplayName = "NavisHelper",
        ToolTip = "Панель инструментов NavisHelper")]
    [DockPanePlugin(400, 600, FixedSize = false, AutoScroll = true)]
    public class NavisHelperDockPanePlugin : DockPanePlugin
    {
        private static NavisHelperDockPanePlugin _activePane;
        private static ElementHost _host;
        private Panel _container;

        protected virtual bool IsCompact => false;

        public override Control CreateControlPane()
        {
            _container = new Panel { Dock = DockStyle.Fill };
            if (_activePane == null || Visible)
                Present();
            return _container;
        }

        public override void OnVisibleChanged()
        {
            base.OnVisibleChanged();
            if (Visible)
                Present();
        }

        internal static bool IsMiniVisible => _activePane?.IsCompact == true && _activePane.Visible;

        private void Present()
        {
            if (_container == null || ReferenceEquals(_activePane, this))
                return;

            if (_host == null)
            {
                var host = new ElementHost { Dock = DockStyle.Fill };
                try
                {
                    host.Child = new NavisHelperPanel();
                    host.CreateControl();
                    AgentRuntime.Initialize(host);
                    _host = host;
                }
                catch
                {
                    DisposeHost(host);
                    throw;
                }
            }

            // Move the WinForms host as a unit so both panes keep the same WPF panel and tab state.
            _container.Controls.Add(_host);
            ((NavisHelperPanel)_host.Child).SetCompactMode(IsCompact);
            var previous = _activePane;
            _activePane = this;
            if (previous?.Visible == true)
                previous.Visible = false;
        }

        public override void DestroyControlPane(Control pane)
        {
            if (ReferenceEquals(_container, pane))
                _container = null;

            if (!ReferenceEquals(_activePane, this))
            {
                pane.Dispose();
                return;
            }

            _activePane = null;
            var host = _host;
            _host = null;
            try { DisposeHost(host); }
            finally
            {
                try { pane.Dispose(); }
                finally { AgentRuntime.RestoreBackgroundControl(); }
            }
        }

        private static void DisposeHost(ElementHost host)
        {
            using (host)
            {
                IDisposable child = host.Child as IDisposable;
                try { host.Child = null; }
                finally { child?.Dispose(); }
            }
        }
    }

    [Plugin("NavisHelperMiniDockPane", "CBC", DisplayName = NavisHelperMiniDockPanePlugin.ProductName)]
    [DockPanePlugin(1150, 56, MinimumWidth = 140, MinimumHeight = 56, FixedSize = false, AutoScroll = false)]
    public sealed class NavisHelperMiniDockPanePlugin : NavisHelperDockPanePlugin
    {
        internal const string ProductName = "NavisHelper Mini";

        protected override bool IsCompact => true;
    }
}
