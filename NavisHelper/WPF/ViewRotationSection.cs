using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using NavisHelper.Core;
using NwApplication = Autodesk.Navisworks.Api.Application;

namespace NavisHelper.WPF
{
    internal sealed class ViewRotationSection
    {
        private readonly Action<string, Brush, object[]> _setStatus;
        private readonly TextBox _angleInput = new TextBox
        {
            Text = "5", Width = 55, Height = 27,
            Margin = new Thickness(0, 2, 6, 2),
            VerticalContentAlignment = VerticalAlignment.Center,
        };

        internal ViewRotationSection(PanelLocalizationBindings bindings, Action<string, Brush, object[]> setStatus)
        {
            _setStatus = setStatus;
            var angleLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
            bindings.BindText(angleLabel, "Panel_Model_ViewRotation_Angle");
            AutomationProperties.SetLabeledBy(_angleInput, angleLabel);
            var input = new StackPanel { Orientation = Orientation.Horizontal };
            input.Children.Add(angleLabel);
            input.Children.Add(_angleInput);
            var row = new WrapPanel();
            row.Children.Add(input);
            row.Children.Add(ViewIconButton.Create(bindings, "M17,11 A7,7 0 1 0 3,11 M0,8 L3,11 L6,8",
                "Panel_Model_ViewRotation_Counterclockwise", "Panel_Model_ViewRotation_Counterclockwise", () => Rotate(false)));
            row.Children.Add(ViewIconButton.Create(bindings, "M3,11 A7,7 0 1 1 17,11 M14,8 L17,11 L20,8",
                "Panel_Model_ViewRotation_Clockwise", "Panel_Model_ViewRotation_Clockwise", () => Rotate(true)));
            Element = new GroupBox
            {
                Content = row, Padding = new Thickness(5, 3, 3, 3), BorderBrush = UiTheme.GridLine,
                Margin = new Thickness(0, 0, 0, 6), FontSize = 11,
            };
            bindings.BindHeader(Element, "Panel_Model_ViewRotation");
        }

        internal GroupBox Element { get; }

        private void Rotate(bool clockwise)
        {
            var input = _angleInput.Text.Trim().Replace(',', '.');
            if (!double.TryParse(input, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var degrees) ||
                !(degrees > 0 && degrees <= 360))
            {
                _setStatus("Panel_Model_ViewRotation_InvalidAngle", Brushes.Orange, Array.Empty<object>());
                _angleInput.Focus();
                return;
            }

            try
            {
                var document = NwApplication.ActiveDocument;
                if (document == null || document.IsClear || document.CurrentViewpoint == null)
                {
                    _setStatus("Panel_Common_NoActiveDocument", Brushes.Orange, Array.Empty<object>());
                    return;
                }

                ViewpointCameraHelper.RollCurrentView(document, clockwise ? degrees : -degrees);
                _setStatus("Panel_Model_ViewRotation_Applied", Brushes.DarkGreen, new object[] { degrees });
            }
            catch (Exception ex)
            {
                Logger.Warn("Could not rotate the current view: " + ex.Message, "ViewRotation");
                _setStatus("Panel_Common_Error_Format", Brushes.Red, new object[] { ex.Message });
            }
        }
    }
}
