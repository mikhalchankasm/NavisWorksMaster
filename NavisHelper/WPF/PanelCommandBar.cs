using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace NavisHelper.WPF
{
    internal sealed class PanelCommandBar
    {
        private const double Gap = 2;
        private readonly PanelLocalizationBindings _bindings;
        private readonly Button[] _commands;
        private readonly int _fullCommandCount;
        private readonly Button _mode;
        private readonly Button _settings;
        private readonly Button _about;
        private readonly Button _sizes;
        private readonly Button _more;
        private readonly ToolTip _status;
        private readonly DispatcherTimer _statusTimer;
        private int _size;
        private bool _compact;

        internal PanelCommandBar(PanelLocalizationBindings bindings, WrapPanel row, IEnumerable<Button> extras,
            Action showSettings, Action showAbout, Action<bool> changeMode, int initialSize, Action<int> saveSize)
        {
            _size = initialSize == 16 || initialSize == 48 ? initialSize : 32;
            _bindings = bindings;
            _fullCommandCount = row.Children.Count;
            foreach (var command in extras)
                row.Children.Add(command);
            _commands = row.Children.Cast<Button>().ToArray();

            _mode = ViewIconButton.Create(bindings, "M2,3 H18 V15 H2 Z M2,8 H18 M6,5.5 H6.5 M9,5.5 H9.5 M12,5.5 H12.5",
                "Panel_CommandBar_Mini", null, () => changeMode(!_compact), 28);
            bindings.BindAction(_mode, "CommandBar.Mode", UpdateModeLabel);
            _settings = ViewIconButton.Create(bindings,
                "M8.5,1 H11.5 L12,3.3 13.5,4 15.5,2.8 17.6,5 16.4,7 17,8.5 19,9 V12 L16.8,12.5 16.2,14 17.4,16 15.3,18.1 13.3,16.9 12,17.5 11.5,20 " +
                "H8.5 L8,17.5 6.7,16.9 4.7,18.1 2.6,16 3.8,14 3.2,12.5 1,12 V9 L3,8.5 3.6,7 2.4,5 4.5,2.8 6.5,4 8,3.3 Z M7,10.5 A3,3 0 1 1 13,10.5 A3,3 0 1 1 7,10.5",
                "Panel_CommandPalette_Settings_Title", "Panel_CommandPalette_Settings_Description", showSettings, 28, ButtonKind.Settings);
            _about = ViewIconButton.Create(bindings, "M2,10 A8,8 0 1 1 18,10 A8,8 0 1 1 2,10 M10,6 V6.3 M8.5,9 H10 V14 M8.5,14 H11.5",
                "Settings_About_Section", "Settings_About_Open_ToolTip", showAbout, 28);

            _sizes = new Button { Width = 36, Padding = new Thickness(0), Style = UiTheme.ButtonStyle(ButtonKind.Neutral) };
            bindings.BindToolTip(_sizes, "Panel_CommandBar_Size");
            bindings.BindAction(_sizes, "CommandBar.SizeName", UpdateSizeName);
            _sizes.ContextMenu = new ContextMenu { PlacementTarget = _sizes, Placement = PlacementMode.Bottom };
            foreach (int size in new[] { 16, 32, 48 })
            {
                var item = new MenuItem { Header = $"{size} × {size}", IsCheckable = true, Tag = size };
                item.Click += (sender, args) =>
                {
                    bool changed = _size != size;
                    _size = size;
                    UpdateLayout();
                    if (changed) saveSize(size);
                };
                _sizes.ContextMenu.Items.Add(item);
            }
            _more = ViewIconButton.Create(bindings, "M3,6 L10,12 L17,6", "Panel_CommandBar_More", "Panel_CommandBar_More",
                () => _more.ContextMenu.IsOpen = true, 24);
            _more.ContextMenu = new ContextMenu { PlacementTarget = _more, Placement = PlacementMode.Bottom };
            foreach (var command in _commands)
            {
                var item = new MenuItem();
                item.SetBinding(HeaderedItemsControl.HeaderProperty, new Binding { Source = command, Path = new PropertyPath("(0)", AutomationProperties.NameProperty) });
                item.SetBinding(UIElement.IsEnabledProperty, new Binding(nameof(Button.IsEnabled)) { Source = command });
                item.Click += (sender, args) => command.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (command.IsEnabled) command.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, command));
                }));
                _more.ContextMenu.Items.Add(item);
            }
            var layout = new DockPanel();
            foreach (var button in new[] { _mode, _settings, _about, _sizes, _more })
            {
                button.Margin = new Thickness(0);
                DockPanel.SetDock(button, Dock.Right);
                layout.Children.Add(button);
            }
            _sizes.Click += (sender, args) => _sizes.ContextMenu.IsOpen = true;
            layout.Children.Add(row);
            Element = new Border
            {
                Background = UiTheme.TableFooterBg, BorderBrush = UiTheme.GridLine, BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(4, 2, 4, 2), Child = layout, VerticalAlignment = VerticalAlignment.Top,
            };
            Element.SizeChanged += (sender, args) => UpdateOverflow();
            _status = new ToolTip { PlacementTarget = Element, Placement = PlacementMode.Bottom };
            _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            _statusTimer.Tick += (sender, args) => CloseStatus();
            UpdateLayout();
        }

        internal Border Element { get; }

        internal void SetCompact(bool compact)
        {
            if (_compact == compact) return;
            _compact = compact;
            CloseStatus();
            UpdateModeLabel();
            UpdateLayout();
        }

        internal void ShowStatus(string text)
        {
            if (!_compact || !Element.IsVisible || string.IsNullOrWhiteSpace(text))
                return;
            _status.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 };
            _status.IsOpen = true;
            _statusTimer.Stop();
            _statusTimer.Start();
        }

        internal void CloseStatus()
        {
            _statusTimer.Stop();
            _status.IsOpen = false;
        }

        private void UpdateModeLabel()
        {
            var label = _bindings.Text(_compact ? "Panel_CommandBar_Full" : "Panel_CommandBar_Mini");
            AutomationProperties.SetName(_mode, label);
            _mode.ToolTip = label;
        }

        private void UpdateLayout()
        {
            _settings.Height = _about.Height = _mode.Height = _sizes.Height = _more.Height = _compact ? Math.Max(22, _size) : 27;
            _sizes.Visibility = _compact ? Visibility.Visible : Visibility.Collapsed;
            _sizes.Content = _size.ToString();
            UpdateSizeName();
            foreach (MenuItem item in _sizes.ContextMenu.Items)
                item.IsChecked = (int)item.Tag == _size;
            foreach (var command in _commands)
            {
                command.Width = _compact ? _size : 30;
                command.Height = _compact ? _size : 27;
                command.Margin = _compact ? new Thickness(0, 0, Gap, 0) : new Thickness(0, 2, 4, 2);
                var icon = (Shape)command.Content;
                icon.Width = _compact ? _size * 0.66 : 19;
                icon.Height = _compact ? _size * 0.66 : 17;
            }
            UpdateOverflow();
        }

        private void UpdateSizeName() =>
            AutomationProperties.SetName(_sizes, $"{_bindings.Text("Panel_CommandBar_Size")} ({_size} × {_size})");

        private void UpdateOverflow()
        {
            double available = Element.ActualWidth - Element.Padding.Left - Element.Padding.Right;
            // Leave room for all five fixed controls even at Mini's minimum width of 140.
            bool narrow = _compact && available < 144;
            _settings.Width = _about.Width = _mode.Width = narrow ? 24 : 28;
            _sizes.Width = narrow ? 32 : 36;
            double free = available - _mode.Width - _settings.Width - _about.Width - _sizes.Width;
            bool overflow = _compact && free < _commands.Length * (_size + Gap);
            int visible = _compact
                ? Math.Max(0, (int)((free - (overflow ? _more.Width : 0)) / (_size + Gap)))
                : _fullCommandCount;
            _more.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
            for (int i = 0; i < _commands.Length; i++)
            {
                _commands[i].Visibility = i < visible ? Visibility.Visible : Visibility.Collapsed;
                ((MenuItem)_more.ContextMenu.Items[i]).Visibility = i < visible ? Visibility.Collapsed : Visibility.Visible;
            }
        }
    }
}
