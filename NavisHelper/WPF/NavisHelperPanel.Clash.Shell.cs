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
using System.Windows.Controls;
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
        private Border _clashTreeOverlay;
        private System.Windows.Controls.Primitives.ToggleButton _clashTreePanelToggle;
        private bool _suppressClashTreeToggleEvents;
        private System.Windows.Controls.Primitives.ToggleButton _clashSettingsToggle;
        private System.Windows.Controls.Primitives.ToggleButton _clashOnlyPairToggle;
        private bool _suppressClashPairToggleEvents;
        private Border _clashSettingsOverlay;
        private bool _clashGroupPanelVisible;
        private double _clashGroupPanelSavedWidth = 360;

        private TabItem CreateClashTab()
        {
            var savedClashSettings = ClashSettings.Load();
            var testGridStar = ClampClashStar(savedClashSettings.TestGridHeightStar, 1);
            var clashAreaStar = ClampClashStar(savedClashSettings.ClashAreaHeightStar, 2);
            var groupPanelWidth = Math.Max(280, savedClashSettings.ClashGroupPanelWidth);
            _clashGroupPanelSavedWidth = Math.Min(440, groupPanelWidth);
            // Flyouts always start closed; visibility is transient UI state.
            _clashGroupPanelVisible = false;

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });   // 0: верхние команды
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });   // 1: тесты / фильтр
            _clashTestGridRow = new RowDefinition { Height = new GridLength(testGridStar, GridUnitType.Star), MinHeight = 80 };
            root.RowDefinitions.Add(_clashTestGridRow); // 2: тесты грид
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });                       // 3: splitter
            _clashListRow = new RowDefinition { Height = new GridLength(clashAreaStar, GridUnitType.Star), MinHeight = 120 };
            root.RowDefinitions.Add(_clashListRow); // 4: коллизии + навигация
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });   // 5: настройки и действия
            root.Margin = new Thickness(4);

            var topBar = new WrapPanel { Margin = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
            var loadTestsBtn = ClashTopBarButton(
                "Panel_Clash_Top_LoadTests",
                "Panel_Clash_Top_LoadTests_ToolTip",
                LoadClashTests);
            var runSelectedTestsBtn = ClashTopBarButton(
                "Panel_Clash_Top_RunSelected",
                "Panel_Clash_Top_RunSelected_ToolTip",
                RunSelectedClashTests,
                ButtonKind.Primary);
            RegisterClashInteractiveButton(runSelectedTestsBtn);
            var runAllTestsBtn = ClashTopBarButton(
                "Panel_Clash_Top_RunAll",
                "Panel_Clash_Top_RunAll_ToolTip",
                RunAllClashTests,
                ButtonKind.Primary);
            RegisterClashInteractiveButton(runAllTestsBtn);
            var refreshBtn = ClashTopBarButton(
                "Panel_Clash_Top_Refresh",
                "Panel_Clash_Top_Refresh_ToolTip",
                RefreshClashDataFromDocumentManually);
            RegisterClashInteractiveButton(refreshBtn);
            var deleteZeroTestsBtn = ClashTopBarButton(
                "Panel_Clash_Top_DeleteZero",
                "Panel_Clash_Top_DeleteZero_ToolTip",
                DeleteZeroClashTests,
                ButtonKind.Destructive);
            RegisterClashInteractiveButton(deleteZeroTestsBtn);
            var checkAllTestsBtn = ClashTopBarButton(
                "Panel_Clash_Top_ExternalCheck",
                "Panel_Clash_Top_ExternalCheck_ToolTip",
                null,
                ButtonKind.Primary);
            RegisterClashInteractiveButton(checkAllTestsBtn);
            checkAllTestsBtn.Click += (s, e) =>
            {
                if (RejectClashInteractiveBusy("External clash check command"))
                    return;

                SetClashInteractiveControlsEnabled(false);
                using (NavisHelper.Agent.AgentRuntime.BeginInteractiveOperation("External clash check command"))
                {
                    try
                    {
                        ExecutePlugin("RunSaveClashReport.MS");
                        LoadClashTests();
                    }
                    finally
                    {
                        SetClashInteractiveControlsEnabled(true);
                    }
                }
            };
            topBar.Children.Add(BuildClashToolbarGroup(loadTestsBtn, runSelectedTestsBtn, runAllTestsBtn));
            topBar.Children.Add(BuildClashToolbarGroup(refreshBtn, deleteZeroTestsBtn, checkAllTestsBtn));

            _clashTreePanelToggle = new System.Windows.Controls.Primitives.ToggleButton
            {
                Height = 24,
                Padding = new Thickness(8, 0, 8, 0),
                FontSize = 11,
                Cursor = Cursors.Hand,
                IsChecked = _clashGroupPanelVisible,
                VerticalAlignment = VerticalAlignment.Center
            };
            _panelLocalizationBindings.BindContent(
                _clashTreePanelToggle,
                "Panel_Clash_TreeToggle");
            _panelLocalizationBindings.BindToolTip(
                _clashTreePanelToggle,
                "Panel_Clash_GroupTree_ToolTip");
            _clashTreePanelToggle.Checked += (s, e) =>
            {
                if (!_suppressClashTreeToggleEvents)
                    SetClashGroupPanelVisible(true);
            };
            _clashTreePanelToggle.Unchecked += (s, e) =>
            {
                if (!_suppressClashTreeToggleEvents)
                    SetClashGroupPanelVisible(false);
            };

            _clashSettingsToggle = new System.Windows.Controls.Primitives.ToggleButton
            {
                Content = "⚙",
                Height = 24,
                Padding = new Thickness(8, 0, 8, 0),
                FontSize = 11,
                Cursor = Cursors.Hand,
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _panelLocalizationBindings.BindToolTip(
                _clashSettingsToggle,
                "Panel_Clash_Settings_Description");

            var rightPanelsGroup = BuildClashToolbarGroup(_clashTreePanelToggle, _clashSettingsToggle);
            rightPanelsGroup.Margin = new Thickness(6, 0, 0, 0);
            var topBarHost = new DockPanel { Margin = new Thickness(0, 0, 0, 6), LastChildFill = true };
            DockPanel.SetDock(rightPanelsGroup, Dock.Right);
            topBarHost.Children.Add(rightPanelsGroup);
            topBarHost.Children.Add(topBar);
            Grid.SetRow(topBarHost, 0);
            root.Children.Add(topBarHost);

            var testHeader = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
            testHeader.Children.Add(ClashCaption("Panel_Clash_Caption_Tests"));
            _testFilterBox = new TextBox
            {
                Height = 22,
                Margin = new Thickness(0, 0, 0, 2),
                Padding = new Thickness(2, 0, 20, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = 11
            };
            _testFilterBox.AcceptsReturn = false;
            var testFilterLabel = BindPanelText(
                new TextBlock { Foreground = Brushes.Gray, FontSize = 11, IsHitTestVisible = false, Margin = new Thickness(5, 3, 0, 0) },
                "Panel_TestFilter");
            var testFilterClearBtn = BuildInlineFilterClearButton(_testFilterBox);
            _testFilterBox.TextChanged += (s, e) =>
            {
                var hasText = !string.IsNullOrEmpty(_testFilterBox.Text);
                testFilterClearBtn.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
                if (hasText)
                    testFilterLabel.Visibility = Visibility.Collapsed;
                else if (!_testFilterBox.IsKeyboardFocusWithin)
                    testFilterLabel.Visibility = Visibility.Visible;
                FilterTestGrid();
            };
            var testFilterContainer = new Grid();
            testFilterContainer.Children.Add(_testFilterBox);
            testFilterContainer.Children.Add(testFilterLabel);
            testFilterContainer.Children.Add(testFilterClearBtn);
            _testFilterBox.GotFocus += (s, e) => testFilterLabel.Visibility = Visibility.Collapsed;
            _testFilterBox.LostFocus += (s, e) => { if (string.IsNullOrEmpty(_testFilterBox.Text)) testFilterLabel.Visibility = Visibility.Visible; };
            testHeader.Children.Add(testFilterContainer);
            Grid.SetRow(testHeader, 1);
            root.Children.Add(testHeader);

            _testGrid = new DataGrid
            {
                AutoGenerateColumns = false, IsReadOnly = true,
                SelectionMode = DataGridSelectionMode.Extended,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                FontSize = 11, RowHeight = 22
            };
            UiTheme.ApplyTableSelectionStyle(_testGrid, verticalGridLines: false);
            var testNameStyle = new Style(typeof(TextBlock));
            testNameStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            testNameStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding("StatusToolTip")));
            var testTotalStyle = new Style(typeof(TextBlock));
            testTotalStyle.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            testTotalStyle.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
            testTotalStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding("StatusToolTip")));

            var testNameColumn = new DataGridTextColumn { Binding = new System.Windows.Data.Binding("Name"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 120, ElementStyle = testNameStyle };
            var totalColumn = new DataGridTextColumn { Binding = new System.Windows.Data.Binding("Total"), Width = new DataGridLength(44), ElementStyle = testTotalStyle };
            _panelLocalizationBindings.BindColumnHeader(testNameColumn, "Panel_Test");
            _panelLocalizationBindings.BindColumnHeader(totalColumn, "Panel_Total");
            _testGrid.Columns.Add(testNameColumn);
            _testGrid.Columns.Add(totalColumn);
            _testGrid.Columns.Add(BuildClashTestStatusCountColumn("New", "NewBrush", "NewWeight", "Panel_Clash_Column_New", 38));
            _testGrid.Columns.Add(BuildClashTestStatusCountColumn("Active", "ActiveBrush", "ActiveWeight", "Panel_Clash_Column_Active", 38));
            _testGrid.Columns.Add(BuildClashTestStatusCountColumn("Reviewed", "ReviewedBrush", "ReviewedWeight", "Panel_Clash_Column_Reviewed", 42));
            _testGrid.Columns.Add(BuildClashTestStatusCountColumn("Approved", "ApprovedBrush", "ApprovedWeight", "Panel_Clash_Column_Approved", 38));
            _testGrid.Columns.Add(BuildClashTestStatusCountColumn("Resolved", "ResolvedBrush", "ResolvedWeight", "Panel_Clash_Column_Resolved", 38));
            _testGrid.Columns.Add(BuildClashTestStatusBarColumn());
            ScrollViewer.SetHorizontalScrollBarVisibility(_testGrid, ScrollBarVisibility.Auto);
            ScrollViewer.SetVerticalScrollBarVisibility(_testGrid, ScrollBarVisibility.Auto);
            _panelLocalizationBindings.BindAction(
                _testGrid,
                "Clash.TestGridToolTips",
                RefreshClashTestRowToolTips);
            _testGrid.SelectionChanged += (s, e) =>
            {
                UpdateClashTestCountFooter();
                if (!_suppressClashTestSelectionChanged)
                    OnClashTestSelected();
            };
            _testGrid.PreviewMouseRightButtonDown += OnClashTestGridRightClick;
            _testGrid.ContextMenu = BuildClashTestContextMenu();

            var testCountFooterBar = UiTheme.CreateTableFooterBarWithBadges(out _clashTestCountFooter, out _clashTestStatusBadgesPanel);
            _panelLocalizationBindings.BindAction(
                _clashTestCountFooter,
                "Clash.TestCountFooter",
                UpdateClashTestCountFooter);
            UpdateClashTestCountFooter();

            var testGridWithOverlay = UiTheme.WrapTableWithScrollToSelectedOverlay(_testGrid, out var testScrollToSelectedBtn);
            _panelLocalizationBindings.BindContent(testScrollToSelectedBtn, "Panel_Table_ScrollToSelected");
            _panelLocalizationBindings.BindToolTip(testScrollToSelectedBtn, "Panel_Table_ScrollToSelected_ToolTip");

            var testTableHost = new Grid();
            testTableHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            testTableHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(testGridWithOverlay, 0);
            testTableHost.Children.Add(testGridWithOverlay);
            Grid.SetRow(testCountFooterBar, 1);
            testTableHost.Children.Add(testCountFooterBar);
            Grid.SetRow(testTableHost, 2);
            root.Children.Add(testTableHost);

            var splitter = new GridSplitter
            {
                Height = 8, HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(WpfColor.FromRgb(0xDF, 0xE3, 0xE8)),
                ResizeDirection = GridResizeDirection.Rows,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                ShowsPreview = false,
                Cursor = Cursors.SizeNS
            };
            _panelLocalizationBindings.BindToolTip(
                splitter,
                "Panel_Clash_TableSplitter_ToolTip");
            splitter.MouseEnter += (s, e) => splitter.Background = new SolidColorBrush(WpfColor.FromRgb(0xC7, 0xD4, 0xE4));
            splitter.MouseLeave += (s, e) => splitter.Background = new SolidColorBrush(WpfColor.FromRgb(0xDF, 0xE3, 0xE8));
            splitter.DragCompleted += (s, e) => SaveClashSettings();
            Grid.SetRow(splitter, 3);
            root.Children.Add(splitter);

            var clashListLayout = new Grid();
            _clashGrid = new DataGrid
            {
                AutoGenerateColumns = false, IsReadOnly = false,
                SelectionMode = DataGridSelectionMode.Extended,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.All,
                HorizontalGridLinesBrush = UiTheme.GridLine,
                VerticalGridLinesBrush = UiTheme.GridLine,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                FontSize = 11, RowHeight = 22
            };
            UiTheme.ApplyTableSelectionStyle(_clashGrid, verticalGridLines: true);
            ScrollViewer.SetHorizontalScrollBarVisibility(_clashGrid, ScrollBarVisibility.Auto);
            ScrollViewer.SetVerticalScrollBarVisibility(_clashGrid, ScrollBarVisibility.Auto);
            var statusTextStyle = BuildClashCellTextStyle("Status");
            statusTextStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("StatusBrush")));
            statusTextStyle.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
            var statusColumn = new DataGridTextColumn { Binding = new System.Windows.Data.Binding("Status"), Width = new DataGridLength(38), IsReadOnly = true, ElementStyle = statusTextStyle };
            var resultNameColumn = new DataGridTextColumn { Binding = new System.Windows.Data.Binding("Name"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true, ElementStyle = BuildClashCellTextStyle("Name") };
            var groupNameColumn = new DataGridTextColumn
            {
                Binding = new System.Windows.Data.Binding("GroupName")
                {
                    Mode = System.Windows.Data.BindingMode.TwoWay,
                    UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.LostFocus
                },
                Width = new DataGridLength(125),
                IsReadOnly = false,
                ElementStyle = BuildClashCellTextStyle("GroupName")
            };
            var distanceColumn = new DataGridTextColumn { Binding = new System.Windows.Data.Binding("Distance"), Width = new DataGridLength(72), IsReadOnly = true, ElementStyle = BuildClashCellTextStyle("Distance") };
            _panelLocalizationBindings.BindColumnHeader(statusColumn, "Panel_St");
            _panelLocalizationBindings.BindColumnHeader(resultNameColumn, "Panel_Clash_Column_Name");
            _panelLocalizationBindings.BindColumnHeader(groupNameColumn, "Panel_GroupName");
            _panelLocalizationBindings.BindColumnHeader(distanceColumn, "Panel_Dist");
            _clashGroupNameColumn = groupNameColumn;
            _clashGrid.Columns.Add(statusColumn);
            _clashGrid.Columns.Add(resultNameColumn);
            _clashGrid.Columns.Add(groupNameColumn);
            _clashGrid.Columns.Add(distanceColumn);
            _clashGrid.Columns.Add(new DataGridTextColumn { Header = "A", Binding = new System.Windows.Data.Binding("ItemA"), Width = new DataGridLength(80), IsReadOnly = true, ElementStyle = BuildClashCellTextStyle("ItemA") });
            _clashGrid.Columns.Add(new DataGridTextColumn { Header = "B", Binding = new System.Windows.Data.Binding("ItemB"), Width = new DataGridLength(80), IsReadOnly = true, ElementStyle = BuildClashCellTextStyle("ItemB") });
            _clashGrid.SelectionChanged += (s, e) =>
            {
                UpdateClashResultCountFooter();
                if (!_suppressClashResultSelectionChanged)
                    UpdateClashGroupingTrees();
            };
            _clashGrid.BeginningEdit += OnClashGridBeginningEdit;
            _clashGrid.CellEditEnding += OnClashGridCellEditEnding;
            _clashGrid.MouseDoubleClick += (s, e) =>
            {
                if (RejectClashInteractiveBusy("Preview Clash result from grid double-click"))
                    return;

                PreviewSelectedClash();
            };
            _clashGrid.PreviewKeyDown += OnClashGridPreviewKeyDown;
            _clashGrid.PreviewMouseRightButtonDown += OnClashResultGridRightClick;
            _clashGrid.ContextMenuOpening += OnClashResultContextMenuOpening;
            _clashGrid.ContextMenu = BuildClashResultContextMenu();
            _clashGrid.ContextMenu.Closed += (s, e) => _clashContextMenuItem = null;
            _panelLocalizationBindings.BindAction(
                _clashGrid,
                "Clash.GridRows",
                RefreshClashGridLocalization);
            var clashGridWithOverlay = UiTheme.WrapTableWithScrollToSelectedOverlay(_clashGrid, out var clashScrollToSelectedBtn);
            _panelLocalizationBindings.BindContent(clashScrollToSelectedBtn, "Panel_Table_ScrollToSelected");
            _panelLocalizationBindings.BindToolTip(clashScrollToSelectedBtn, "Panel_Table_ScrollToSelected_ToolTip");
            clashListLayout.Children.Add(clashGridWithOverlay);

            var resultCountFooterBar = UiTheme.CreateTableFooterBar(out _clashResultCountFooter);
            _panelLocalizationBindings.BindAction(
                _clashResultCountFooter,
                "Clash.ResultCountFooter",
                UpdateClashResultCountFooter);
            UpdateClashResultCountFooter();

            var clashArea = new Grid();
            clashArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            clashArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            clashArea.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 60 });
            clashArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var clashCaption = ClashCaption("Panel_Clash_Caption_Clashes");
            clashCaption.Margin = new Thickness(0, 0, 0, 2);
            Grid.SetRow(clashCaption, 0);
            clashArea.Children.Add(clashCaption);
            var clashFilters = BuildClashFilterPanel();
            Grid.SetRow(clashFilters, 1);
            clashArea.Children.Add(clashFilters);
            Grid.SetRow(clashListLayout, 2);
            clashArea.Children.Add(clashListLayout);
            Grid.SetRow(resultCountFooterBar, 3);
            clashArea.Children.Add(resultCountFooterBar);

            // Тонкая рамка вместо GroupBox — экономит место по вертикали и горизонтали
            var clashListGroup = new Border
            {
                BorderBrush = UiTheme.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(6, 2, 6, 6),
                Margin = new Thickness(0, 0, 0, 4),
                Child = clashArea
            };
            Grid.SetRow(clashListGroup, 4);
            root.Children.Add(clashListGroup);

            var settings = new StackPanel { Margin = new Thickness(0, 6, 0, 2) };

            var colorsRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            colorsRow.Children.Add(BindPanelText(
                new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.Gray, Margin = new Thickness(0, 0, 12, 0), FontSize = 11 },
                "Panel_Highlight"));
            colorsRow.Children.Add(new TextBlock { Text = "A", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), FontSize = 11 });
            _clashColorA = MakeColorCombo(1); // Красный
            colorsRow.Children.Add(_clashColorA);
            colorsRow.Children.Add(new TextBlock { Text = "B", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0), FontSize = 11 });
            _clashColorB = MakeColorCombo(4); // Оранжевый
            colorsRow.Children.Add(_clashColorB);
            settings.Children.Add(colorsRow);

            var sectionBoxRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            _clashUseSectionBox = new CheckBox
            {
                Content = BindPanelText(
                    new TextBlock { FontSize = 11, LineHeight = 13 },
                    "Panel_Clash_EnableDuringNavigation"),
                IsChecked = true,
                Margin = new Thickness(0, 0, 10, 2),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            };
            _clashUseSectionBox.Unchecked += (s, e) => SectionBoxHelper.Disable();
            sectionBoxRow.Children.Add(_clashUseSectionBox);
            var boxModePanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 0)
            };
            _clashBoxModePointRadio = new RadioButton { GroupName = "ClashBoxMode", IsChecked = true, FontSize = 11, Margin = new Thickness(0, 1, 8, 0) };
            _clashBoxModeItemsRadio = new RadioButton { GroupName = "ClashBoxMode", FontSize = 11, Margin = new Thickness(0, 1, 0, 0) };
            _panelLocalizationBindings.BindContent(_clashBoxModePointRadio, "Panel_FromPoint");
            _panelLocalizationBindings.BindContent(_clashBoxModeItemsRadio, "Panel_ByObjects");
            _clashBoxModePointRadio.Checked += (s, e) => ScheduleClashPreviewRefresh();
            _clashBoxModeItemsRadio.Checked += (s, e) => ScheduleClashPreviewRefresh();
            boxModePanel.Children.Add(_clashBoxModePointRadio);
            boxModePanel.Children.Add(_clashBoxModeItemsRadio);
            var boxModeGroup = ClashGroupBox("Panel_Bounds", boxModePanel, 0);
            boxModeGroup.Padding = new Thickness(6, 2, 6, 3);
            boxModeGroup.Margin = new Thickness(0, 0, 10, 2);
            sectionBoxRow.Children.Add(boxModeGroup);

            var offsetBlock = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2) };
            offsetBlock.Children.Add(BindPanelText(
                new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), FontSize = 11, Foreground = Brushes.DimGray },
                "Panel_Offset"));
            var offsetSliderBlock = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            _clashOffsetSlider = new Slider
            {
                Minimum = 0,
                Maximum = 10000,
                Value = 1000,
                Width = 135,
                TickFrequency = 250,
                IsSnapToTickEnabled = true,
                TickPlacement = System.Windows.Controls.Primitives.TickPlacement.BottomRight,
                IsMoveToPointEnabled = true,
                AutoToolTipPlacement = System.Windows.Controls.Primitives.AutoToolTipPlacement.TopLeft,
                AutoToolTipPrecision = 0
            };
            var offsetLabel = new TextBlock
            {
                Text = UiLocalizationService.Current.Format(
                    "Panel_Common_Millimetres_Format",
                    1000),
                MinWidth = 60,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold
            };
            _clashOffsetSlider.ValueChanged += (s, ev) =>
            {
                offsetLabel.Text = UiLocalizationService.Current.Format(
                    "Panel_Common_Millimetres_Format",
                    (int)_clashOffsetSlider.Value);
                ScheduleClashPreviewRefresh();
            };
            offsetSliderBlock.Children.Add(_clashOffsetSlider);
            offsetBlock.Children.Add(offsetSliderBlock);
            offsetBlock.Children.Add(offsetLabel);
            sectionBoxRow.Children.Add(offsetBlock);
            settings.Children.Add(PanelSectionCard("Panel_SectionBox", sectionBoxRow));

            var contextTransparencyRow = new WrapPanel();
            _clashContextTrans = new CheckBox
            {
                IsChecked = false,
                Margin = new Thickness(0, 1, 14, 4),
                FontSize = 11
            };
            _panelLocalizationBindings.BindContent(
                _clashContextTrans,
                "Panel_ContextTransparency");
            _panelLocalizationBindings.BindToolTip(
                _clashContextTrans,
                "Panel_Clash_Transparency_Description");
            contextTransparencyRow.Children.Add(_clashContextTrans);
            var transBlock = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2) };
            transBlock.Children.Add(BindPanelText(
                new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), FontSize = 11, Foreground = Brushes.DimGray },
                "Panel_Level"));
            var transSliderBlock = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            _clashTransSlider = new Slider
            {
                Minimum = 0,
                Maximum = 100,
                Value = 70,
                Width = 150,
                TickFrequency = 10,
                IsSnapToTickEnabled = true,
                TickPlacement = System.Windows.Controls.Primitives.TickPlacement.BottomRight,
                IsMoveToPointEnabled = true,
                AutoToolTipPlacement = System.Windows.Controls.Primitives.AutoToolTipPlacement.TopLeft,
                AutoToolTipPrecision = 0
            };
            _panelLocalizationBindings.BindToolTip(
                _clashTransSlider,
                "Panel_Clash_Transparency_ToolTip");
            var transLabel = new TextBlock { Text = "70%", MinWidth = 40, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontSize = 11, FontWeight = FontWeights.SemiBold };
            _clashTransSlider.ValueChanged += (s, ev) => transLabel.Text = $"{(int)_clashTransSlider.Value}%";
            transSliderBlock.Children.Add(_clashTransSlider);
            transSliderBlock.Children.Add(new TextBlock
            {
                Text = "0             50            100",
                Foreground = Brushes.Gray,
                FontSize = 9,
                Margin = new Thickness(4, -3, 0, 0),
                TextAlignment = TextAlignment.Center
            });
            transBlock.Children.Add(transSliderBlock);
            transBlock.Children.Add(transLabel);
            contextTransparencyRow.Children.Add(transBlock);
            settings.Children.Add(PanelSectionCard("Panel_ViewingTransparency", contextTransparencyRow));

            var viewpointOptionsRow = new WrapPanel();
            _clashDualViewpoints = new CheckBox
            {
                IsChecked = false,
                Margin = new Thickness(0, 1, 14, 4),
                FontSize = 11
            };
            _panelLocalizationBindings.BindContent(_clashDualViewpoints, "Panel_Clash_DualViewpoints_Label");
            _panelLocalizationBindings.BindToolTip(
                _clashDualViewpoints,
                "Panel_Clash_DualViewpoints_ToolTip");
            viewpointOptionsRow.Children.Add(_clashDualViewpoints);
            _clashGroupMarkersForViewpoints = new CheckBox
            {
                IsChecked = true,
                Margin = new Thickness(0, 1, 14, 4),
                FontSize = 11
            };
            _panelLocalizationBindings.BindContent(
                _clashGroupMarkersForViewpoints,
                "Panel_CenterMarks");
            _panelLocalizationBindings.BindToolTip(
                _clashGroupMarkersForViewpoints,
                "Panel_Clash_MarkersForViewpoint_ToolTip");
            viewpointOptionsRow.Children.Add(_clashGroupMarkersForViewpoints);
            settings.Children.Add(PanelSectionCard("Panel_Views_Group_Viewpoints", viewpointOptionsRow));

            SetGlobalStatusResource("Panel_Clash_LoadTestsFirst", Brushes.Gray);

            // Frequently used result actions grouped into compact color-accented cards below the result list.
            _clashOnlyPairToggle = ClashActionToggle(
                "Panel_Clash_Action_OnlyPair",
                "Panel_Clash_Action_OnlyPair_ToolTip");
            _clashOnlyPairToggle.Checked += (s, e) =>
            {
                if (!_suppressClashPairToggleEvents)
                    EnableSelectedClashPairIsolation();
            };
            _clashOnlyPairToggle.Unchecked += (s, e) =>
            {
                if (!_suppressClashPairToggleEvents)
                    DisableSelectedClashPairIsolation();
            };

            var viewActions = new WrapPanel();
            viewActions.Children.Add(_clashOnlyPairToggle);
            viewActions.Children.Add(ClashActionButton("Panel_Clash_Action_ShowAll", "Panel_Clash_Action_ShowAll_ToolTip", ShowAllAfterClashPairIsolation));
            viewActions.Children.Add(ClashActionButton("Panel_Clash_Action_Section", "Panel_Clash_Action_Section_ToolTip", SectionBoxHelper.Toggle));
            viewActions.Children.Add(ClashActionButton("Panel_Clash_Action_Plane", "Panel_Clash_Action_Plane_ToolTip", ToggleSelectionPlane));
            viewActions.Children.Add(ClashActionButton("Panel_Context", "Panel_Clash_Action_Context_ToolTip", ApplyClashSelectionTransparency));
            viewActions.Children.Add(ClashActionButton("Panel_Reset", "Panel_Clash_Action_ResetView_ToolTip", ResetClashView, kind: ButtonKind.Destructive));

            var markerActions = new WrapPanel();
            markerActions.Children.Add(BuildClashMarkerControl());
            markerActions.Children.Add(ClashActionButton("Panel_Clash_Action_Marks", "Panel_Clash_Action_Marks_ToolTip", DrawSelectedClashCenterMarkers));

            var exportActions = new WrapPanel();
            exportActions.Children.Add(ClashActionButton("Panel_Clash_Action_SaveViewpoint", "Panel_Clash_Action_SaveViewpoint_ToolTip", SaveCurrentClashManualViewpoint));
            exportActions.Children.Add(ClashActionButton("Panel_Clash_Action_Gif", "Panel_Clash_Action_Gif_ToolTip", CreateClashOrbitGif));
            exportActions.Children.Add(ClashActionButton("Panel_Clash_Action_Bcf", "Panel_Clash_Action_Bcf_ToolTip", ExportSelectedClashesToBcf));
            List<ClashTestSelection> bcfImportSelectedTests = null;
            exportActions.Children.Add(ClashActionButton(
                "Panel_Clash_Action_BcfImport", "Panel_Clash_Action_BcfImport_ToolTip",
                new ClashBcfImportWorkflow(
                    () =>
                    {
                        bcfImportSelectedTests = CaptureSelectedClashTestSelections();
                        return BeginLocalClashMutationRefresh();
                    },
                    (resourceKey, color, arguments) =>
                        ScheduleLocalClashMutationRefresh(bcfImportSelectedTests, resourceKey, color, arguments),
                    CancelLocalClashMutationRefresh).ImportBcfToSavedViewpoints));
            exportActions.Children.Add(ClashActionButton("Panel_Clash_Action_AssignedTo", "Panel_Clash_Action_AssignedTo_ToolTip", SetClashAssignedToPrompt));

            var actionCards = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
            actionCards.Children.Add(BuildClashActionGroupCard(
                "Panel_Clash_ActionGroup_View",
                WpfColor.FromRgb(0xF4, 0xF8, 0xFD),
                WpfColor.FromRgb(0xC7, 0xD8, 0xEC),
                WpfColor.FromRgb(0x2B, 0x5B, 0x84),
                viewActions));
            actionCards.Children.Add(BuildClashActionGroupCard(
                "Panel_Clash_ActionGroup_Markers",
                WpfColor.FromRgb(0xFD, 0xF9, 0xF2),
                WpfColor.FromRgb(0xE6, 0xD5, 0xB8),
                WpfColor.FromRgb(0x8A, 0x5A, 0x19),
                markerActions));
            actionCards.Children.Add(BuildClashActionGroupCard(
                "Panel_Clash_ActionGroup_Export",
                WpfColor.FromRgb(0xF3, 0xFA, 0xF5),
                WpfColor.FromRgb(0xC4, 0xDF, 0xCC),
                WpfColor.FromRgb(0x26, 0x66, 0x3B),
                exportActions));

            var resultActions = new StackPanel { Margin = new Thickness(0, 2, 0, 0) };
            resultActions.Children.Add(BindPanelText(new TextBlock
            {
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiTheme.TextSecondary,
                Margin = new Thickness(0, 0, 0, 2)
            }, "Panel_ResultActions"));
            resultActions.Children.Add(actionCards);
            Grid.SetRow(resultActions, 5);
            root.Children.Add(resultActions);

            // Настройки — оверлей справа (открывается тумблером в топ-баре);
            // не отнимает высоту у таблиц в отличие от прежнего Expander.
            var overlayHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var overlayClose = new Button
            {
                Content = "✕",
                Width = 22,
                Height = 22,
                FontSize = 11,
                Cursor = Cursors.Hand,
                Style = UiTheme.ButtonStyle(ButtonKind.Neutral)
            };
            _panelLocalizationBindings.BindToolTip(
                overlayClose,
                "Panel_CloseSettings");
            overlayClose.Click += (s, e) => _clashSettingsToggle.IsChecked = false;
            DockPanel.SetDock(overlayClose, Dock.Right);
            overlayHeader.Children.Add(overlayClose);
            overlayHeader.Children.Add(BindPanelText(new TextBlock
            {
                FontSize = UiTheme.FontBody,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            }, "Panel_ClashSettings"));

            var overlayLayout = new Grid();
            overlayLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            overlayLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(overlayHeader, 0);
            overlayLayout.Children.Add(overlayHeader);
            var overlayScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = settings
            };
            Grid.SetRow(overlayScroll, 1);
            overlayLayout.Children.Add(overlayScroll);

            _clashSettingsOverlay = new Border
            {
                Background = UiTheme.CardBg,
                BorderBrush = UiTheme.BorderStrong,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Right,
                Width = 340,
                MinWidth = 0,
                MaxWidth = 340,
                Visibility = Visibility.Collapsed,
                Child = overlayLayout
            };
            Grid.SetRow(_clashSettingsOverlay, 1);
            Grid.SetRowSpan(_clashSettingsOverlay, 5);
            Panel.SetZIndex(_clashSettingsOverlay, 100);
            root.Children.Add(_clashSettingsOverlay);

            var treeOverlayHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var treeOverlayClose = new Button
            {
                Content = "✕",
                Width = 22,
                Height = 22,
                FontSize = 11,
                Cursor = Cursors.Hand,
                Style = UiTheme.ButtonStyle(ButtonKind.Neutral)
            };
            _panelLocalizationBindings.BindToolTip(
                treeOverlayClose,
                "Panel_CloseTree");
            treeOverlayClose.Click += (s, e) => _clashTreePanelToggle.IsChecked = false;
            DockPanel.SetDock(treeOverlayClose, Dock.Right);
            treeOverlayHeader.Children.Add(treeOverlayClose);
            treeOverlayHeader.Children.Add(BindPanelText(new TextBlock
            {
                FontSize = UiTheme.FontBody,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            }, "Panel_Clash_ObjectTree_Header"));

            var treeOverlayLayout = new Grid();
            treeOverlayLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            treeOverlayLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            treeOverlayLayout.Children.Add(treeOverlayHeader);
            var clashTreePanel = BuildClashGroupingTreePanel();
            clashTreePanel.Margin = new Thickness(0);
            Grid.SetRow(clashTreePanel, 1);
            treeOverlayLayout.Children.Add(clashTreePanel);

            _clashTreeOverlay = new Border
            {
                Background = UiTheme.CardBg,
                BorderBrush = UiTheme.BorderStrong,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Right,
                Width = _clashGroupPanelSavedWidth,
                MinWidth = 0,
                MaxWidth = 440,
                Visibility = Visibility.Collapsed,
                Child = treeOverlayLayout
            };
            Grid.SetRow(_clashTreeOverlay, 1);
            Grid.SetRowSpan(_clashTreeOverlay, 5);
            Panel.SetZIndex(_clashTreeOverlay, 101);
            root.Children.Add(_clashTreeOverlay);
            root.SizeChanged += (sender, args) =>
            {
                _clashSettingsOverlay.Width = Math.Min(340, Math.Max(0, args.NewSize.Width));
                _clashTreeOverlay.Width = Math.Min(_clashGroupPanelSavedWidth, Math.Max(0, args.NewSize.Width));
            };

            _clashSettingsToggle.Checked += (s, e) =>
            {
                if (_clashTreePanelToggle.IsChecked == true)
                    _clashTreePanelToggle.IsChecked = false;
                _clashSettingsOverlay.Visibility = Visibility.Visible;
            };
            _clashSettingsToggle.Unchecked += (s, e) =>
            {
                _clashSettingsOverlay.Visibility = Visibility.Collapsed;
                SaveClashSettings();
            };

            // Загрузка сохранённых настроек
            try
            {
                var cs = savedClashSettings;
                if (cs.ColorAIndex >= 0 && cs.ColorAIndex < _clashColorA.Items.Count) _clashColorA.SelectedIndex = cs.ColorAIndex;
                if (cs.ColorBIndex >= 0 && cs.ColorBIndex < _clashColorB.Items.Count) _clashColorB.SelectedIndex = cs.ColorBIndex;
                _clashOffsetSlider.Value = cs.OffsetMm;
                SetClashBoxModeControls(cs.BoxMode);
                _clashUseSectionBox.IsChecked = cs.UseSectionBox;
                _clashContextTrans.IsChecked = cs.UseContextTransparency;
                _clashDualViewpoints.IsChecked = cs.UseDualClashViewpoints;
                _clashGroupMarkersForViewpoints.IsChecked = cs.UseGroupCenterMarkersForViewpoints;
                _clashTransSlider.Value = cs.TransparencyPercent;
            }
            catch (Exception ex) { Logger.Warn("Failed to load Clash tab settings: " + ex, "ClashUI"); }

            var tab = new TabItem { Content = root };
            _panelLocalizationBindings.BindHeader(tab, "Panel_Tab_Clashes");
            return tab;
        }

        /// <summary>
        /// Показывает/скрывает дерево группировки как оверлей поверх Clash UI.
        /// </summary>
        private void SetClashGroupPanelVisible(bool visible, bool save = true)
        {
            _clashGroupPanelVisible = visible;
            if (_clashTreeOverlay != null)
                _clashTreeOverlay.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

            if (visible && _clashSettingsToggle?.IsChecked == true)
                _clashSettingsToggle.IsChecked = false;

            if (_clashTreePanelToggle != null && _clashTreePanelToggle.IsChecked != visible)
            {
                _suppressClashTreeToggleEvents = true;
                try
                {
                    _clashTreePanelToggle.IsChecked = visible;
                }
                finally
                {
                    _suppressClashTreeToggleEvents = false;
                }
            }

            if (save && !visible) SaveClashSettings();
        }

        private TextBlock ClashCaption(string resourceKey)
        {
            var caption = new TextBlock
            {
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.Gray,
                Margin = new Thickness(0, 4, 0, 2)
            };
            _panelLocalizationBindings.BindText(caption, resourceKey);
            return caption;
        }

        private static double ClampClashStar(double value, double fallback)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0.1)
                return fallback;
            return Math.Min(value, 10000);
        }

        /// <summary>Тонкая вертикальная линия между группами кнопок в ряду действий.</summary>
        private static Border ClashActionsDivider()
        {
            return new Border
            {
                Width = 1,
                Height = 22,
                Background = UiTheme.Border,
                Margin = new Thickness(2, 0, 6, 4),
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        private static Border BuildClashToolbarGroup(params UIElement[] items)
        {
            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            for (var i = 0; i < items.Length; i++)
            {
                if (items[i] is FrameworkElement element)
                    element.Margin = i == items.Length - 1 ? new Thickness(0) : new Thickness(0, 0, 4, 0);
                panel.Children.Add(items[i]);
            }

            return new Border
            {
                Background = new SolidColorBrush(WpfColor.FromRgb(0xF4, 0xF6, 0xF9)),
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(0xD8, 0xDE, 0xE8)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(3, 2, 3, 2),
                Margin = new Thickness(0, 0, 6, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = panel
            };
        }

        private Button BuildInlineFilterClearButton(TextBox targetBox)
        {
            var clearBtn = new Button
            {
                Content = "✕",
                Width = 18,
                Height = 18,
                Padding = new Thickness(0),
                FontSize = 10,
                Foreground = Brushes.DimGray,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 2, 2),
                Cursor = Cursors.Hand,
                Focusable = false,
                Visibility = Visibility.Collapsed
            };
            _panelLocalizationBindings.BindToolTip(clearBtn, "Panel_ClearFilter_ToolTip");
            clearBtn.Click += (s, e) =>
            {
                targetBox.Clear();
                targetBox.Focus();
            };
            return clearBtn;
        }

        private Border BuildClashActionGroupCard(
            string headerResourceKey,
            WpfColor backgroundColor,
            WpfColor borderColor,
            WpfColor headerColor,
            UIElement content)
        {
            var layout = new StackPanel();
            layout.Children.Add(BindPanelText(new TextBlock
            {
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(headerColor),
                Margin = new Thickness(0, 0, 0, 3)
            }, headerResourceKey));
            layout.Children.Add(content);

            return new Border
            {
                Background = new SolidColorBrush(backgroundColor),
                BorderBrush = new SolidColorBrush(borderColor),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 4, 2, 1),
                Margin = new Thickness(0, 0, 6, 4),
                Child = layout
            };
        }

        private static Border ClashSeparator()
        {
            return new Border
            {
                Height = 1,
                Background = new SolidColorBrush(WpfColor.FromRgb(0xDD, 0xDD, 0xDD)),
                Margin = new Thickness(0, 4, 0, 4)
            };
        }

        private GroupBox ClashGroupBox(
            string headerResourceKey,
            UIElement content,
            double minWidth)
        {
            var group = new GroupBox
            {
                Content = content,
                Padding = new Thickness(8, 5, 8, 6),
                Margin = new Thickness(0, 0, 8, 6),
                FontSize = 11,
                FontWeight = FontWeights.Normal
            };
            if (!string.IsNullOrWhiteSpace(headerResourceKey))
                _panelLocalizationBindings.BindHeader(group, headerResourceKey);

            if (minWidth > 0)
                group.MinWidth = minWidth;

            if (content is FrameworkElement element)
                element.Margin = new Thickness(0);

            return group;
        }

        private DataGridTextColumn BuildClashTestStatusCountColumn(
            string valueProperty,
            string brushProperty,
            string weightProperty,
            string headerResourceKey,
            double width)
        {
            var elementStyle = new Style(typeof(TextBlock));
            elementStyle.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            elementStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(brushProperty)));
            elementStyle.Setters.Add(new Setter(TextBlock.FontWeightProperty, new System.Windows.Data.Binding(weightProperty)));
            elementStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding("StatusToolTip")));

            var column = new DataGridTextColumn
            {
                Binding = new System.Windows.Data.Binding(valueProperty),
                Width = new DataGridLength(width),
                ElementStyle = elementStyle
            };
            _panelLocalizationBindings.BindColumnHeader(column, headerResourceKey);
            return column;
        }

        private DataGridTemplateColumn BuildClashTestStatusBarColumn()
        {
            var barFactory = new FrameworkElementFactory(typeof(ClashStatusBarVisual));
            barFactory.SetBinding(ClashStatusBarVisual.CountsProperty, new System.Windows.Data.Binding("StatusCounts"));
            barFactory.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding("StatusToolTip"));
            var column = new DataGridTemplateColumn
            {
                Width = new DataGridLength(72),
                SortMemberPath = "ApprovedRatio",
                CellTemplate = new DataTemplate { VisualTree = barFactory }
            };
            _panelLocalizationBindings.BindColumnHeader(column, "Panel_Clash_Column_StatusBar");
            return column;
        }

        private void RefreshClashTestRowToolTips()
        {
            if (_allTestRows == null || _allTestRows.Length == 0) return;
            foreach (var row in _allTestRows)
            {
                if (row != null) row.StatusToolTip = FormatClashTestStatusToolTip(row);
            }
            _testGrid?.Items.Refresh();
        }

        private void UpdateClashTestStatusBadges()
        {
            if (_clashTestStatusBadgesPanel == null) return;
            _clashTestStatusBadgesPanel.Children.Clear();
            if (_testGrid == null) return;

            System.Collections.IEnumerable source = _testGrid.SelectedItems.Count > 0
                ? (System.Collections.IEnumerable)_testGrid.SelectedItems
                : _testGrid.Items;

            int sumNew = 0, sumActive = 0, sumReviewed = 0, sumApproved = 0, sumResolved = 0;
            var anyRows = false;
            foreach (var item in source)
            {
                if (!(item is ClashTestRow row)) continue;
                anyRows = true;
                sumNew += row.New; sumActive += row.Active; sumReviewed += row.Reviewed;
                sumApproved += row.Approved; sumResolved += row.Resolved;
            }
            if (!anyRows) return;

            AddClashTestStatusBadgeIfNonZero(sumNew, "Panel_Clash_Column_New", "Panel_Clash_Status_New", UiTheme.ClashStatusNew, UiTheme.ClashStatusNewBg, UiTheme.ClashStatusNewBorder);
            AddClashTestStatusBadgeIfNonZero(sumActive, "Panel_Clash_Column_Active", "Panel_Clash_Status_Active", UiTheme.ClashStatusActive, UiTheme.ClashStatusActiveBg, UiTheme.ClashStatusActiveBorder);
            AddClashTestStatusBadgeIfNonZero(sumReviewed, "Panel_Clash_Column_Reviewed", "Panel_Clash_Status_Reviewed", UiTheme.ClashStatusReviewed, UiTheme.ClashStatusReviewedBg, UiTheme.ClashStatusReviewedBorder);
            AddClashTestStatusBadgeIfNonZero(sumApproved, "Panel_Clash_Column_Approved", "Panel_Clash_Status_Approved", UiTheme.ClashStatusApproved, UiTheme.ClashStatusApprovedBg, UiTheme.ClashStatusApprovedBorder);
            AddClashTestStatusBadgeIfNonZero(sumResolved, "Panel_Clash_Column_Resolved", "Panel_Clash_Status_Resolved", UiTheme.ClashStatusResolved, UiTheme.ClashStatusResolvedBg, UiTheme.ClashStatusResolvedBorder);
        }

        private void AddClashTestStatusBadgeIfNonZero(int count, string shortLabelKey, string fullStatusKey, Brush foreground, Brush background, Brush borderBrush)
        {
            if (count <= 0 || _clashTestStatusBadgesPanel == null) return;
            var text = UiLocalizationService.Current.Format("Panel_Clash_TestFooterBadge_Format", PanelUi(shortLabelKey), count);
            _clashTestStatusBadgesPanel.Children.Add(UiTheme.CreateStatusBadge(text, foreground, background, borderBrush, PanelUi(fullStatusKey)));
        }
    }
}
