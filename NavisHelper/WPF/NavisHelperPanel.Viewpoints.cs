using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Reflection;
using System.IO.Compression;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.VisualBasic;
using Path = System.IO.Path;
using NavisHelper.Core;
using NavisHelper.Core.Localization;
using NavisHelper.Interfaces;
using NavisHelper.Agent.Services;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using Autodesk.Navisworks.Api.ComApi;
using Autodesk.Navisworks.Api.Interop;
using WpfColor = System.Windows.Media.Color;
using NwApplication = Autodesk.Navisworks.Api.Application;
using NwColor = Autodesk.Navisworks.Api.Color;

namespace NavisHelper.WPF
{
    public partial class NavisHelperPanel : UserControl
    {
        private UIElement CreateImportExportContent()
        {
            var stack = new StackPanel { Margin = new Thickness(8) };
            var clearMarkings = CreateClearLiveMarkingsButton();
            clearMarkings.HorizontalAlignment = HorizontalAlignment.Left;
            stack.Children.Add(clearMarkings);

            var importRow = new WrapPanel();
            importRow.Children.Add(Btn("csv_import", "\U0001F4CA", "Panel_Model_ImportCsv_Action", "Panel_Model_ImportCsv_ToolTip", "CsvAttributeLoader.CSVL"));
            importRow.Children.Add(Btn("import_ps", "\U0001F4C4", "Panel_Model_ImportPsLists_Action", "Panel_Model_ImportPsLists_ToolTip", "ImportPslists.CBC"));
            stack.Children.Add(CreateGroupCard("Panel_Model_Group_Import", "\U0001F4E5", UiTheme.GroupImport, importRow));

            return stack;
        }

        // ============================================================
        //  ВКЛАДКА: Виды и разметка
        // ============================================================

        private UIElement CreateViewpointsContent()
        {
            var stack = new StackPanel { Margin = new Thickness(8) };

            stack.Children.Add(CreateViewIconGroup("Panel_Views_Group_Markup",
                ViewPluginIcon("M3,5 A2,2 0 1 1 7,5 A2,2 0 1 1 3,5 M12,4 A2,2 0 1 1 16,4 A2,2 0 1 1 12,4 M8,13 A2,2 0 1 1 12,13 A2,2 0 1 1 8,13",
                    "Panel_MarkSelection", "Panel_Views_MarkSelection_ToolTip", "MarkupViewpoint.CBC"),
                ViewPluginIcon("M2,11 L8,8 L18,11 L12,15 Z M10,2 V7 M7,5 L10,8 L13,5",
                    "Panel_Views_TopSection_Action", "Panel_Views_TopSection_ToolTip", "TopViewSection.CBC"),
                ViewPluginIcon("M2,3 H18 V15 H2 Z M6,7 H14 V11 H6 Z",
                    "Panel_BoundingRectangle", "Panel_Views_BoundsRectangle_ToolTip", "TopViewBoundingRect.CBC"),
                ViewPluginIcon("M2,9 L13,2 L18,9 L7,16 Z M6,7 L11,13 M10,4 L15,11",
                    "Panel_HatchBounds", "Panel_Views_BoundsHatch_ToolTip", "TopViewBoundingHatch.CBC")));

            stack.Children.Add(CreateViewIconGroup("Panel_Views_Group_SelectionMarkers",
                CreateSelectionWorldMarkerButton("M7,8 A3,3 0 1 1 13,8 A3,3 0 1 1 7,8 M2,5 V2 H5 M15,2 H18 V5 M18,11 V14 H15 M5,14 H2 V11",
                    "Panel_CenterPoints", "Panel_Views_CenterPoints_ToolTip", true, false),
                CreateSelectionWorldMarkerButton("M2,8 L7,3 H18 V13 H7 Z M9,6 H15 M9,10 H15",
                    "Panel_Views_SelectionNames", "Panel_Views_SelectionNames_ToolTip", false, true),
                CreateSelectionWorldMarkerButton("M2,8 A2,2 0 1 1 6,8 A2,2 0 1 1 2,8 M8,6 L11,3 H19 V13 H11 L8,10 M12,6 H16 M12,10 H16",
                    "Panel_Views_CenterPointsAndNames", "Panel_Views_CenterPointsAndNames_ToolTip", true, true),
                ViewPluginIcon("M4,12 L11,5 M7,15 L14,8 M4,8 L8,4 M11,15 L15,11 M2,9 H3 M16,9 H18",
                    "Panel_CenterMarker", "Panel_Views_CenterMarker_ToolTip", "SelectionHatchMarker.CBC", 38),
                ViewPluginIcon("M2,3 H18 V15 H2 Z M2,12 L11,3 M6,15 L18,3 M12,15 L18,9",
                    "Panel_BoundsMarker", "Panel_Views_BoundsMarker_ToolTip", "SelectionHatchBoundsMarker.CBC", 38),
                CreateClearLiveMarkingsButton()));

            stack.Children.Add(CreateGroupHeader("Panel_Views_Group_Viewpoints"));
            var vpRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            vpRow.Children.Add(Btn("sort_viewpoints", "\U0001F501", "Panel_Views_Sort_Action", "Panel_Views_Sort_ToolTip", "SortViewpoints.COMPANY"));
            vpRow.Children.Add(Btn("save_viewpoints", "\U0001F4BE", "Panel_Views_SaveList_Action", "Panel_Views_SaveList_ToolTip", "SaveViewpiontList.COMPANY"));
            stack.Children.Add(vpRow);

            stack.Children.Add(CreateGroupHeader("Panel_Views_Group_SelectionSectionBox"));

            var sectionPanel = new StackPanel();
            var controlsRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
            controlsRow.Children.Add(ActionBtn("selection_section_show", "\U0001F4CD", "Panel_Section_FitSelection_Action", "Panel_Section_Show_ToolTip", ShowSelectionSectionBox, 0, ButtonKind.Primary, true));
            controlsRow.Children.Add(ActionBtn("selection_section_reset", "\U0001F504", "Panel_Reset", "Panel_Section_Reset_ToolTip", ResetSelectionSectionBox, 0, ButtonKind.Destructive));
            sectionPanel.Children.Add(controlsRow);

            sectionPanel.Children.Add(CreateSectionAxisSliderRow(
                "Panel_Section_All", 0, 10000, 1000,
                "Panel_Section_ExpansionAll_ToolTip",
                out _selOffsetAllSlider,
                true));
            var expansionPanel = new UniformGrid { Columns = 3, Margin = new Thickness(0, 4, 0, 2) };
            expansionPanel.Children.Add(CreateSectionAxisSliderRow(
                "X+", 0, 10000, 0,
                "Panel_Section_ExpansionX_ToolTip",
                out _selOffsetXSlider, vertical: true));
            expansionPanel.Children.Add(CreateSectionAxisSliderRow(
                "Y+", 0, 10000, 0,
                "Panel_Section_ExpansionY_ToolTip",
                out _selOffsetYSlider, vertical: true));
            expansionPanel.Children.Add(CreateSectionAxisSliderRow(
                "Z+", 0, 10000, 0,
                "Panel_Section_ExpansionZ_ToolTip",
                out _selOffsetZSlider, vertical: true));
            var expansionExpander = new Expander
            {
                IsExpanded = false,
                FontSize = 11,
                Content = expansionPanel
            };
            _panelLocalizationBindings.BindHeader(
                expansionExpander,
                "Panel_Section_Expansion_GroupLabel");
            _panelLocalizationBindings.BindToolTip(
                expansionExpander,
                "Panel_Section_AxisExpansion_Description");
            sectionPanel.Children.Add(expansionExpander);

            var shiftPanel = new UniformGrid { Columns = 3, Margin = new Thickness(0, 4, 0, 2) };
            shiftPanel.Children.Add(CreateSectionAxisSliderRow(
                "X", -10000, 10000, 0,
                "Panel_Section_ShiftX_ToolTip",
                out _selShiftXSlider, vertical: true));
            shiftPanel.Children.Add(CreateSectionAxisSliderRow(
                "Y", -10000, 10000, 0,
                "Panel_Section_ShiftY_ToolTip",
                out _selShiftYSlider, vertical: true));
            shiftPanel.Children.Add(CreateSectionAxisSliderRow(
                "Z", -10000, 10000, 0,
                "Panel_Section_ShiftZ_ToolTip",
                out _selShiftZSlider, vertical: true));
            var shiftExpander = new Expander
            {
                IsExpanded = false,
                FontSize = 11,
                Content = shiftPanel
            };
            _panelLocalizationBindings.BindHeader(
                shiftExpander,
                "Panel_Section_Shift_GroupLabel");
            _panelLocalizationBindings.BindToolTip(
                shiftExpander,
                "Panel_Section_Shift_Description");
            sectionPanel.Children.Add(shiftExpander);

            var transLabel = new TextBlock { Text = "70%" };
            _selTransSlider = CreateViewSlider(
                0,
                100,
                70,
                10,
                PanelUi("Panel_Section_ContextTransparency_ToolTip"));
            _selTransSlider.ValueChanged += (s, e) =>
            {
                var value = (int)_selTransSlider.Value;
                transLabel.Text = $"{value}%";
                RefreshContextTransparencyToolTip();
                ScheduleSelectionSectionRefresh();
            };
            _panelLocalizationBindings.BindAction(
                _selTransSlider,
                "SelectionSection.ContextTransparencyToolTip",
                RefreshContextTransparencyToolTip);
            var contextSliderRow = CreateViewSliderRow(
                "Panel_Context",
                _selTransSlider,
                transLabel,
                "0%",
                "50%",
                "100%",
                PanelUi("Panel_Section_ContextTransparency_ToolTip"),
                86,
                48,
                true);

            var checkRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            _selUseSectionBox = new CheckBox
            {
                FontSize = 11,
                IsChecked = true,
                Margin = new Thickness(0, 0, 14, 4)
            };
            _panelLocalizationBindings.BindContent(_selUseSectionBox, "Panel_SectionBox");
            _panelLocalizationBindings.BindToolTip(
                _selUseSectionBox,
                "Panel_Section_Enable_ToolTip");
            _selContextTrans = new CheckBox
            {
                FontSize = 11,
                IsChecked = false,
                Margin = new Thickness(0, 0, 0, 4)
            };
            _panelLocalizationBindings.BindContent(
                _selContextTrans,
                "Panel_TransparentContext");
            _panelLocalizationBindings.BindToolTip(
                _selContextTrans,
                "Panel_Section_ApplyTransparency_ToolTip");
            _selUseSectionBox.Checked += (s, e) => ScheduleSelectionSectionRefresh();
            _selUseSectionBox.Unchecked += (s, e) => ScheduleSelectionSectionRefresh();
            _selContextTrans.Checked += (s, e) => ScheduleSelectionSectionRefresh();
            _selContextTrans.Unchecked += (s, e) => ScheduleSelectionSectionRefresh();
            checkRow.Children.Add(_selUseSectionBox);
            checkRow.Children.Add(_selContextTrans);
            sectionPanel.Children.Add(checkRow);
            contextSliderRow.SetBinding(VisibilityProperty, new Binding(nameof(CheckBox.IsChecked))
            {
                Source = _selContextTrans,
                Converter = new BooleanToVisibilityConverter(),
            });
            sectionPanel.Children.Add(contextSliderRow);

            _selectionSectionHistoryGrid = new DataGrid
            {
                AutoGenerateColumns = false,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                CanUserReorderColumns = false,
                IsReadOnly = true,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                SelectionMode = DataGridSelectionMode.Extended,
                SelectionUnit = DataGridSelectionUnit.FullRow,
                MaxHeight = 190,
                MinHeight = 82,
                ItemsSource = _selectionSectionHistory
            };
            UiTheme.ApplyTableSelectionStyle(_selectionSectionHistoryGrid, verticalGridLines: false);
            _panelLocalizationBindings.BindToolTip(
                _selectionSectionHistoryGrid,
                "Panel_Section_History_Description");
            var objectColumn = new DataGridTextColumn
            {
                Binding = new System.Windows.Data.Binding("ObjectName"),
                Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                MinWidth = 150
            };
            _panelLocalizationBindings.BindColumnHeader(objectColumn, "Panel_Object");
            _selectionSectionHistoryGrid.Columns.Add(objectColumn);
            var timeColumn = new DataGridTextColumn
            {
                Binding = new System.Windows.Data.Binding("AppliedAt"),
                Width = new DataGridLength(72)
            };
            _panelLocalizationBindings.BindColumnHeader(timeColumn, "Panel_Time");
            _selectionSectionHistoryGrid.Columns.Add(timeColumn);
            _selectionSectionHistoryGrid.SelectionChanged += OnSelectionSectionHistorySelectionChanged;
            _selectionSectionHistoryGrid.MouseDoubleClick += OnSelectionSectionHistoryDoubleClick;

            stack.Children.Add(new Border
            {
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(0xD7, 0xDE, 0xE8)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 2, 0, 6),
                Background = new SolidColorBrush(WpfColor.FromRgb(0xFA, 0xFB, 0xFD)),
                Child = sectionPanel
            });

            TextBlock historyCountFooter;
            var historyFooterBar = UiTheme.CreateTableFooterBar(out historyCountFooter);
            Action updateHistoryFooter = () =>
            {
                var count = _selectionSectionHistoryGrid?.Items?.Count ?? 0;
                var selected = _selectionSectionHistoryGrid?.SelectedItems?.Count ?? 0;
                historyCountFooter.Text = UiLocalizationService.Current.Format(
                    "Panel_Table_RecordCount_Format",
                    count,
                    selected);
            };
            _selectionSectionHistoryGrid.SelectionChanged += (s, e) => updateHistoryFooter();
            ((System.Collections.Specialized.INotifyCollectionChanged)_selectionSectionHistoryGrid.Items).CollectionChanged += (s, e) => updateHistoryFooter();
            _panelLocalizationBindings.BindAction(
                historyCountFooter,
                "Selection.HistoryCountFooter",
                updateHistoryFooter);
            updateHistoryFooter();

            var historyPanel = new DockPanel { LastChildFill = true };
            var historyTitle = new TextBlock
            {
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 4)
            };
            _panelLocalizationBindings.BindText(historyTitle, "Panel_RecentObjects");
            _panelLocalizationBindings.BindToolTip(
                historyTitle,
                "Panel_Clash_Grid_SelectionHint");
            DockPanel.SetDock(historyTitle, Dock.Top);
            historyPanel.Children.Add(historyTitle);
            DockPanel.SetDock(historyFooterBar, Dock.Bottom);
            historyPanel.Children.Add(historyFooterBar);
            historyPanel.Children.Add(_selectionSectionHistoryGrid);

            var historyBorder = new Border
            {
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(0xD7, 0xDE, 0xE8)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(8, 2, 8, 8),
                Background = new SolidColorBrush(WpfColor.FromRgb(0xFA, 0xFB, 0xFD)),
                Child = historyPanel
            };

            var tabLayout = new Grid();
            tabLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            tabLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = stack
            };
            Grid.SetRow(scroll, 0);
            tabLayout.Children.Add(scroll);
            Grid.SetRow(historyBorder, 1);
            tabLayout.Children.Add(historyBorder);

            return tabLayout;
        }

        private Button ViewPluginIcon(string drawing, string titleKey, string tooltipKey, string pluginId, double width = 34)
        {
            return ViewIconButton.Create(_panelLocalizationBindings, drawing, titleKey, tooltipKey,
                () => ExecutePlugin(pluginId), width);
        }

        private Button CreateSelectionWorldMarkerButton(string drawing, string titleKey, string tooltipKey, bool showCenters, bool showNames)
        {
            var button = ViewIconButton.Create(_panelLocalizationBindings, drawing, titleKey, tooltipKey,
                () => ShowSelectionWorldMarkers(showCenters, showNames), 38);
            _selectionGating.Register(button);
            return button;
        }

        private void ShowSelectionWorldMarkers(bool showCenters, bool showNames)
        {
            try
            {
                var warning = SelectionCenterDotMarker.MarkSelection(NwApplication.ActiveDocument, showCenters, showNames, out var count);
                SetGlobalStatusResource(warning ?? "Panel_Views_MarkersApplied_Format", warning == null ? Brushes.DarkGreen : Brushes.Orange, count);
            }
            catch (Exception ex)
            {
                Logger.Warn("Could not show selected world markers: " + ex.Message, "SelectionCenterDotMarker");
                SetGlobalStatusResource("Panel_Common_Error_Format", Brushes.Red, ex.Message);
            }
        }

        private Button CreateClearLiveMarkingsButton() => ViewIconButton.Create(_panelLocalizationBindings,
            "M2,10 L11,2 L17,8 L10,15 H6 Z M5,7 L12,13 M10,15 H18",
            "Panel_Views_ClearLiveMarkings", "Panel_Views_ClearLiveMarkings_ToolTip", ClearLiveMarkings, kind: ButtonKind.Destructive);

        private void ClearLiveMarkings()
        {
            var document = NwApplication.ActiveDocument;
            if (document == null || document.IsClear)
            {
                SetGlobalStatusResource("Panel_Common_NoActiveDocument", Brushes.Orange);
                return;
            }

            WorldMarkerOverlayService.ClearActiveMarkers(document);
            if (ClashMarkerTool.MarkerCount > 0) ClashMarkerTool.Hide();
            SetGlobalStatusResource("Panel_Views_LiveMarkingsCleared", Brushes.DarkGreen);
        }

        private GroupBox CreateViewIconGroup(string titleKey, params Button[] buttons)
        {
            var row = new WrapPanel();
            foreach (var button in buttons) row.Children.Add(button);
            var group = new GroupBox
            {
                Content = row, BorderBrush = UiTheme.GridLine, FontSize = 11,
                Padding = new Thickness(5, 3, 3, 3), Margin = new Thickness(0, 3, 0, 5),
            };
            _panelLocalizationBindings.BindHeader(group, titleKey);
            return group;
        }

        private FrameworkElement CreateSectionAxisSliderRow(
            string axis,
            double minimum,
            double maximum,
            double value,
            string tooltipResourceKey,
            out Slider slider,
            bool localizeAxis = false,
            bool vertical = false)
        {
            var valueLabel = new TextBlock();
            var axisSlider = CreateViewSlider(
                minimum,
                maximum,
                value,
                100,
                PanelUi(tooltipResourceKey));
            Action refreshToolTip = () =>
            {
                string tooltip = PanelUi(tooltipResourceKey);
                axisSlider.ToolTip = UiLocalizationService.Current.Format(
                    "Panel_Section_CurrentValue_FormatMmStep100Mm",
                    tooltip,
                    (int)axisSlider.Value);
                valueLabel.ToolTip = tooltip;
                valueLabel.Text = UiLocalizationService.Current.Format(
                    "Panel_Common_Millimetres_Format",
                    (int)axisSlider.Value);
            };
            axisSlider.ValueChanged += (s, e) =>
            {
                refreshToolTip();
                if (!_suppressSelectionSectionControlRefresh)
                    ScheduleSelectionSectionRefresh();
            };
            _panelLocalizationBindings.BindAction(
                axisSlider,
                "SelectionSection.AxisToolTip:" + tooltipResourceKey,
                refreshToolTip);
            slider = axisSlider;

            if (vertical)
            {
                axisSlider.Orientation = Orientation.Vertical;
                axisSlider.MinWidth = 0;
                axisSlider.Width = 28;
                axisSlider.Height = 84;
                axisSlider.HorizontalAlignment = HorizontalAlignment.Center;
                var label = new TextBlock { Text = axis, HorizontalAlignment = HorizontalAlignment.Center };
                AutomationProperties.SetLabeledBy(axisSlider, label);
                valueLabel.HorizontalAlignment = HorizontalAlignment.Center;
                var column = new StackPanel();
                column.Children.Add(label);
                column.Children.Add(axisSlider);
                column.Children.Add(valueLabel);
                return column;
            }

            return CreateViewSliderRow(
                axis,
                axisSlider,
                valueLabel,
                $"{(int)minimum}",
                $"{(int)((minimum + maximum) / 2.0)}",
                $"{(int)maximum}",
                PanelUi(tooltipResourceKey),
                38,
                72,
                localizeAxis);
        }

        private void RefreshContextTransparencyToolTip()
        {
            string tooltip = PanelUi(
                "Panel_Section_ContextTransparency_ToolTip");
            _selTransSlider.ToolTip = UiLocalizationService.Current.Format(
                "Panel_Section_CurrentValue_Format",
                tooltip,
                (int)_selTransSlider.Value);
        }

        private static Slider CreateViewSlider(double minimum, double maximum, double value, double tickFrequency, string tooltip)
        {
            return new Slider
            {
                Minimum = minimum,
                Maximum = maximum,
                Value = value,
                TickFrequency = tickFrequency,
                SmallChange = tickFrequency,
                LargeChange = tickFrequency,
                IsSnapToTickEnabled = true,
                TickPlacement = System.Windows.Controls.Primitives.TickPlacement.BottomRight,
                MinWidth = 80,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = tooltip
            };
        }

        private FrameworkElement CreateViewSliderRow(
            string labelText,
            Slider slider,
            TextBlock valueLabel,
            string minText,
            string midText,
            string maxText,
            string tooltip,
            double labelWidth,
            double valueWidth,
            bool localizeLabel = false)
        {
            var root = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 90 });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(valueWidth) });

            var label = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11
            };
            if (localizeLabel)
                _panelLocalizationBindings.BindText(label, labelText);
            else
                label.Text = labelText;
            Grid.SetColumn(label, 0);
            root.Children.Add(label);

            var sliderBlock = new StackPanel { Orientation = Orientation.Vertical };
            sliderBlock.Children.Add(slider);
            sliderBlock.Children.Add(CreateViewSliderScale(minText, midText, maxText));
            Grid.SetColumn(sliderBlock, 1);
            root.Children.Add(sliderBlock);

            valueLabel.HorizontalAlignment = HorizontalAlignment.Right;
            valueLabel.VerticalAlignment = VerticalAlignment.Center;
            valueLabel.TextAlignment = TextAlignment.Right;
            valueLabel.FontSize = 11;
            valueLabel.FontWeight = FontWeights.SemiBold;
            Grid.SetColumn(valueLabel, 2);
            root.Children.Add(valueLabel);

            return root;
        }

        private static Grid CreateViewSliderScale(string minText, string midText, string maxText)
        {
            var scale = new Grid { Margin = new Thickness(0, -2, 0, 0), IsHitTestVisible = false };
            scale.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            scale.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            scale.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var min = CreateViewSliderScaleLabel(minText, HorizontalAlignment.Left);
            var mid = CreateViewSliderScaleLabel(midText, HorizontalAlignment.Center);
            var max = CreateViewSliderScaleLabel(maxText, HorizontalAlignment.Right);
            Grid.SetColumn(min, 0);
            Grid.SetColumn(mid, 1);
            Grid.SetColumn(max, 2);
            scale.Children.Add(min);
            scale.Children.Add(mid);
            scale.Children.Add(max);
            return scale;
        }

        private static TextBlock CreateViewSliderScaleLabel(string text, HorizontalAlignment alignment)
        {
            return new TextBlock
            {
                Text = text,
                HorizontalAlignment = alignment,
                FontSize = 9,
                Foreground = Brushes.DimGray
            };
        }

        // ============================================================
        //  ВКЛАДКА: Коллизии
        // ============================================================
    }
}
