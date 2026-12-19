using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Autodesk.Navisworks.Api;
using NavisHelper.Core;
using NwApplication = Autodesk.Navisworks.Api.Application;

namespace NavisHelper.WPF
{
    internal sealed class SurroundingsTransparencySection
    {
        private readonly SurroundingsTransparencyPreview _preview = new SurroundingsTransparencyPreview();
        private readonly Action<string, Brush, object[]> _setStatus;
        private readonly Slider _level;
        private readonly Button _reset;

        internal SurroundingsTransparencySection(PanelLocalizationBindings bindings, Action<string, Brush, object[]> setStatus)
        {
            _setStatus = setStatus;
            var label = new TextBlock { Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            bindings.BindText(label, "Panel_Surroundings_Level");
            var value = new TextBlock { Width = 37, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            _level = new Slider { Minimum = 0, Maximum = 100, Value = 50, TickFrequency = 1, IsSnapToTickEnabled = true };
            AutomationProperties.SetLabeledBy(_level, label);
            bindings.BindFormattedText(value, "Panel_Surroundings_Percent_Format", () => new object[] { _level.Value });
            _level.ValueChanged += (sender, args) =>
                value.Text = string.Format(bindings.Text("Panel_Surroundings_Percent_Format"), _level.Value);
            var sliderRow = new DockPanel { Margin = new Thickness(0, 3, 0, 4) };
            DockPanel.SetDock(value, Dock.Right);
            sliderRow.Children.Add(value);
            DockPanel.SetDock(label, Dock.Left);
            sliderRow.Children.Add(label);
            sliderRow.Children.Add(_level);

            var apply = CreateButton(bindings, "Panel_Surroundings_Apply", Apply, ButtonKind.Primary);
            _reset = CreateButton(bindings, "Panel_Reset", () => Reset(announce: true), ButtonKind.Neutral);
            _reset.IsEnabled = false;
            var actions = new WrapPanel();
            actions.Children.Add(apply);
            actions.Children.Add(_reset);
            var content = new StackPanel { Margin = new Thickness(4, 2, 4, 1) };
            content.Children.Add(sliderRow);
            content.Children.Add(actions);
            var header = new TextBlock { FontWeight = FontWeights.SemiBold, Foreground = UiTheme.GroupExport };
            bindings.BindText(header, "Panel_Surroundings_Title");
            Element = new Border
            {
                BorderBrush = UiTheme.SplitterHover, BorderThickness = new Thickness(1), Background = UiTheme.TableFooterBg,
                Margin = new Thickness(0, 2, 0, 7), Padding = new Thickness(5, 3, 5, 3), CornerRadius = new CornerRadius(4),
                Child = new Expander { IsExpanded = false, Header = header, Content = content, FontSize = UiTheme.FontBody }
            };
        }

        internal Border Element { get; }

        internal void ResetIfDocumentChanged(Document document, HashSet<ModelItem> roots)
        {
            if (_preview.IsActive && roots != null && !_preview.Matches(document, roots))
                Reset();
        }

        internal void Reset(bool announce = false)
        {
            if (!_preview.IsActive) return;
            Run(() =>
            {
                _preview.Reset();
                if (announce) _setStatus("Panel_Surroundings_Reset", Brushes.DarkGreen, Array.Empty<object>());
            });
        }

        private void Apply()
        {
            Run(() =>
            {
                var document = NwApplication.ActiveDocument;
                var selection = document?.CurrentSelection?.SelectedItems;
                if (selection == null || selection.IsEmpty)
                {
                    _setStatus("CommonNoSelection", Brushes.Orange, Array.Empty<object>());
                    return;
                }

                var applied = _preview.Apply(document, selection, _level.Value / 100);
                _setStatus(applied ? "Panel_Surroundings_Applied_Format" : "Panel_Surroundings_Empty",
                    applied ? Brushes.DarkGreen : Brushes.Orange, new object[] { _level.Value });
            });
        }

        private void Run(Action action)
        {
            try { action(); }
            catch (Exception ex)
            {
                Logger.Warn("Could not update surroundings transparency: " + ex.Message, "SurroundingsTransparency");
                _setStatus("Panel_Common_Error_Format", Brushes.Red, new object[] { ex.Message });
            }
            finally { _reset.IsEnabled = _preview.IsActive; }
        }

        private static Button CreateButton(PanelLocalizationBindings bindings, string key, Action action, ButtonKind kind)
        {
            var button = new Button
            {
                Style = UiTheme.ButtonStyle(kind), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 5, 2),
                HorizontalContentAlignment = HorizontalAlignment.Center, MinHeight = 26,
            };
            bindings.BindContent(button, key);
            button.Click += (sender, args) => action();
            return button;
        }
    }
}
