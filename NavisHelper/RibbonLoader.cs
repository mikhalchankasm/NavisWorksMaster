using System;
using System.Reflection;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Autodesk.Navisworks.Api.Plugins;
using Autodesk.Windows;
using NavisHelper.Agent;
using NavisHelper.Core;
using NavisHelper.Core.Localization;

namespace NavisHelper
{
    [Plugin("NavisHelper.RibbonLoader", "NavisHelper", DisplayName = "NavisHelper")]
    public class RibbonLoader : EventWatcherPlugin
    {
        private DispatcherTimer _timer;
        private ExceptionObservation _exceptionObservation;

        internal static void EnsureAgentRuntimeInitialized()
        {
            AgentRuntime.Initialize(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        }

        public override void OnLoaded()
        {
            // Navisworks loads plugins on its UI thread; log writes from it must never wait on another process.
            Logger.MarkCurrentThreadNonBlocking();
            StopObservationAndTimer();
            _exceptionObservation = new ExceptionObservation();
            _exceptionObservation.Start();
            try
            {
                EnsureAgentRuntimeInitialized();
                _timer = new DispatcherTimer();
                _timer.Interval = TimeSpan.FromSeconds(2);
                _timer.Tick += OnTimerTick;
                _timer.Start();
            }
            catch
            {
                StopObservationAndTimer();
                throw;
            }
        }

        public override void OnUnloading()
        {
            try
            {
                AgentRuntime.Shutdown();
            }
            finally
            {
                StopObservationAndTimer();
            }
        }

        private void StopObservationAndTimer()
        {
            try
            {
                if (_timer != null)
                {
                    _timer.Stop();
                    _timer.Tick -= OnTimerTick;
                    _timer = null;
                }
            }
            finally
            {
                _exceptionObservation?.Dispose();
                _exceptionObservation = null;
            }
        }

        private void OnTimerTick(object sender, EventArgs e)
        {
            try
            {
                EnsureAgentRuntimeInitialized();

                var ribbon = ComponentManager.Ribbon;
                if (ribbon == null)
                    return;

                if (CreateRibbonButtons(ribbon))
                {
                    _timer.Stop();
                    _timer.Tick -= OnTimerTick;
                }
            }
            catch (Exception ex)
            {
                // Preserve the retry, but record its first failure once per plugin load.
                _exceptionObservation?.ReportRibbonRetry(ex);
            }
        }

        private bool CreateRibbonButtons(RibbonControl ribbon)
        {
            var tab = GetOrCreateTab(ribbon);
            if (tab == null)
                return false;

            var panel = GetOrCreatePanel(tab);
            RibbonButton showPanelButton = GetOrCreateButton(
                panel.Source,
                RibbonIds.ShowPanelButton,
                () => new RibbonButton
                {
                    ShowText = true,
                    ShowImage = true,
                    Size = RibbonItemSize.Large,
                    Orientation = System.Windows.Controls.Orientation.Vertical,
                    KeyTip = "NH",
                    CommandHandler = new ShowPanelCommandHandler(),
                    Image = LoadEmbeddedImage("NavisHelper.Resources.NavisHelper_16.png"),
                    LargeImage = LoadEmbeddedImage("NavisHelper.Resources.NavisHelper_32.png")
                });

            GetOrCreateButton(panel.Source, "NavisHelper.Button.MiniPanel", () => new RibbonButton
            {
                ShowText = true,
                ShowImage = true,
                Size = RibbonItemSize.Large,
                Orientation = System.Windows.Controls.Orientation.Vertical,
                Text = NavisHelperMiniDockPanePlugin.ProductName,
                KeyTip = "MN",
                CommandHandler = new ShowPanelCommandHandler(miniButton: true),
                Image = LoadEmbeddedImage("NavisHelper.Resources.NavisHelperMini_16.png"),
                LargeImage = LoadEmbeddedImage("NavisHelper.Resources.NavisHelperMini_32.png")
            });

            tab.Title = "NavisHelper";
            panel.Source.Title = "NavisHelper";
            showPanelButton.Text = "NavisHelper";
            showPanelButton.ToolTip = "NavisHelper";

            return true;
        }

        private static RibbonTab GetOrCreateTab(RibbonControl ribbon)
        {
            foreach (var existingTab in ribbon.Tabs)
            {
                if (existingTab.Id == RibbonIds.Tab)
                    return existingTab;
            }

            var tab = new RibbonTab
            {
                Id = RibbonIds.Tab,
                KeyTip = "NH"
            };
            ribbon.Tabs.Add(tab);

            return tab;
        }

        private static RibbonPanel GetOrCreatePanel(RibbonTab tab)
        {
            foreach (var existingPanel in tab.Panels)
            {
                if (existingPanel.Id == RibbonIds.Panel ||
                    (existingPanel.Source != null &&
                     existingPanel.Source.Id == RibbonIds.PanelSource))
                {
                    if (existingPanel.Source == null)
                    {
                        existingPanel.Source = new RibbonPanelSource
                        {
                            Id = RibbonIds.PanelSource,
                            KeyTip = "N"
                        };
                    }

                    return existingPanel;
                }
            }

            var source = new RibbonPanelSource
            {
                Id = RibbonIds.PanelSource,
                KeyTip = "N"
            };
            var panel = new RibbonPanel
            {
                Id = RibbonIds.Panel,
                Source = source
            };
            tab.Panels.Add(panel);

            return panel;
        }

        private static RibbonButton GetOrCreateButton(
            RibbonPanelSource source,
            string id,
            Func<RibbonButton> factory)
        {
            foreach (RibbonItem item in source.Items)
            {
                var existing = item as RibbonButton;
                if (existing != null && existing.Id == id)
                    return existing;
            }

            RibbonButton button = factory();
            button.Id = id;
            source.Items.Add(button);
            return button;
        }

        private static ImageSource LoadEmbeddedImage(string resourceName)
        {
            try
            {
                var assembly = Assembly.GetExecutingAssembly();
                using (var stream = assembly.GetManifestResourceStream(resourceName))
                {
                    if (stream == null)
                        return null;

                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.StreamSource = stream;
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    return bitmap;
                }
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Обработчик команды кнопки — открывает/закрывает DockPane.
    /// </summary>
    internal class ShowPanelCommandHandler : ICommand
    {
        private readonly bool _miniButton;

        internal ShowPanelCommandHandler(bool miniButton = false) { _miniButton = miniButton; }

        public event EventHandler CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object parameter)
        {
            return true;
        }

        public void Execute(object parameter) =>
            ShowPane(_miniButton && !NavisHelperDockPanePlugin.IsMiniVisible, toggle: !_miniButton);

        internal static void ShowMode(bool compact) => ShowPane(compact, toggle: false);

        private static void ShowPane(bool compact, bool toggle)
        {
            try
            {
                RibbonLoader.EnsureAgentRuntimeInitialized();

                var id = compact ? "NavisHelperMiniDockPane.CBC" : "NavisHelperDockPane.CBC";
                var pluginRecord = Autodesk.Navisworks.Api.Application.Plugins.FindPlugin(id);
                if (pluginRecord == null)
                {
                    RibbonCommandMessages.ShowPluginMissing(id);
                    return;
                }

                // Если плагин ещё не загружен — загрузить
                if (pluginRecord.IsLoaded == false)
                {
                    pluginRecord.LoadPlugin();
                }

                var dockPane = pluginRecord.LoadedPlugin as DockPanePlugin;
                if (dockPane == null)
                {
                    RibbonCommandMessages.ShowDockPaneLoadFailed(
                        pluginRecord.LoadedPlugin?.GetType().Name ?? "null");
                    return;
                }

                if (toggle && dockPane.Visible)
                    dockPane.Visible = false;
                else
                    dockPane.ActivatePane();
            }
            catch (Exception ex)
            {
                RibbonCommandMessages.ShowError(ex.Message);
            }
        }
    }

}
