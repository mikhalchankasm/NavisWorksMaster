using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace NavisHelper.WPF
{
    internal static class ViewIconButton
    {
        internal static Button Create(PanelLocalizationBindings bindings, string drawing, string titleKey,
            string tooltipKey, Action action, double width = 34, ButtonKind kind = ButtonKind.Neutral)
        {
            var button = new Button
            {
                Width = width,
                Height = 27,
                Margin = new Thickness(0, 2, 4, 2),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Cursor = Cursors.Hand,
                Style = UiTheme.ButtonStyle(kind),
            };
            var icon = new Path
            {
                Data = Geometry.Parse(drawing),
                Width = 19,
                Height = 17,
                Stretch = Stretch.Uniform,
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false,
            };
            icon.SetBinding(Shape.StrokeProperty, new Binding(nameof(Button.Foreground)) { Source = button });
            button.Content = icon;
            if (tooltipKey != null) bindings.BindToolTip(button, tooltipKey);
            bindings.BindAction(button, "ViewIconButton.AutomationName",
                () => AutomationProperties.SetName(button, bindings.Text(titleKey)));
            ToolTipService.SetShowOnDisabled(button, true);
            button.Click += (sender, args) => action();
            return button;
        }
    }
}
