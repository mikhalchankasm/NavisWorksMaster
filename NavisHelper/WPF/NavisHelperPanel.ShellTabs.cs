using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NavisHelper.Core.Localization;
using WpfColor = System.Windows.Media.Color;

namespace NavisHelper.WPF
{
    public partial class NavisHelperPanel : UserControl
    {
        // ============================================================
        //  ВКЛАДКА: Инструменты
        // ============================================================

        private UIElement CreateToolsContent()
        {
            var stack = new StackPanel { Margin = new Thickness(8) };

            stack.Children.Add(CreateGroupHeader("Panel_Colors_Group_Coloring"));
            var paintRow = new WrapPanel();
            var colorsByNameBtn = Btn("colors_by_name", "\U0001F3A8", "Panel_Colors_ByName_Action", "Panel_Colors_ByName_ToolTip", "ColorsByName.CBC", ButtonKind.Primary);
            colorsByNameBtn.Margin = new Thickness(0, 2, 4, 2);
            paintRow.Children.Add(colorsByNameBtn);
            paintRow.Children.Add(ActionBtn("color_by_property", "\U0001F9EE", "Panel_Colors_Property_Action", "Panel_Colors_Property_Action_ToolTip", OnColorByProperty, requiresSelection: true));
            var overridePdmsBtn = Btn("override_pdms", "\U0001F527", "Panel_Colors_OverridePdms_Action", "Panel_Colors_OverridePdms_ActionObjectColors", "HideItems.CBC");
            overridePdmsBtn.Margin = new Thickness(0, 2, 4, 2);
            paintRow.Children.Add(overridePdmsBtn);
            paintRow.Children.Add(ActionBtn("reset_color_overrides", "\U0001F504", "Panel_ResetOverrides", "Panel_Colors_ResetOverrides_ToolTip", ResetAllOverrides, kind: ButtonKind.Destructive));
            stack.Children.Add(paintRow);

            stack.Children.Add(CreateMatchColorSection());

            stack.Children.Add(CreateColorTransferSection());

            stack.Children.Add(CreateColorHistorySection());

            return stack;
        }

        private UIElement CreateQuickActions()
        {
            const double width = 30;
            var row = new WrapPanel();

            Button Icon(string drawing, string title, string tooltip, Action action,
                bool needsSelection = false, ButtonKind kind = ButtonKind.Neutral)
            {
                var button = ViewIconButton.Create(_panelLocalizationBindings, drawing, title, tooltip, action, width, kind);
                if (needsSelection) _selectionGating.Register(button);
                return button;
            }

            void AddNavigation(string drawing, string title, string tooltip, Action navigate)
            {
                row.Children.Add(Icon(drawing, title, tooltip, () => TreeNavigation.SafeExecute(navigate), needsSelection: true));
            }

            AddNavigation("M10,16 V3 M4,9 L10,3 L16,9", "Panel_Parent", "Panel_Model_Parent_ToolTip", TreeNavigation.SelectParents);
            AddNavigation("M10,2 V15 M4,9 L10,15 L16,9", "Panel_Child", "Panel_Model_Child_ToolTip", TreeNavigation.SelectChildren);
            AddNavigation("M2,9 H18 M6,5 L2,9 L6,13 M14,5 L18,9 L14,13",
                "Panel_Sibling", "Panel_Model_Siblings_ToolTip", TreeNavigation.SelectSiblings);
            AddNavigation("M3,2 V11 H8 M8,11 L12,5 H18 V11 L14,16 H8 Z",
                "Panel_Leaf", "Panel_Model_Leaves_ToolTip", TreeNavigation.SelectLeafNodes);
            AddNavigation("M8,2 H12 V6 H8 Z M10,6 V9 M4,12 V9 H16 V12 M10,9 V12 M2,12 H6 V16 H2 Z M8,12 H12 V16 H8 Z M14,12 H18 V16 H14 Z",
                "Panel_AllUnder", "Panel_Model_AllDescendants_ToolTip", TreeNavigation.SelectAllUnder);

            row.Children.Add(Icon("M4,2 H16 V16 L10,12 L4,16 Z M7,7 H13 M10,4 V10",
                "Panel_Remember", "Panel_Model_MemorySave_ToolTip", () => SaveSelectionSetSlot(0), needsSelection: true));
            var recall = Icon("M5,2 H16 V16 L10,12 L5,16 M2,9 H10 M5,6 L2,9 L5,12",
                "Panel_Restore", null, () => RecallSelectionSetSlot(0));
            var recallDescription = new TextBlock();
            _panelLocalizationBindings.BindText(recallDescription, "Panel_Model_MemoryRestore_ToolTip");
            _selectionMemoryText = new TextBlock { FontSize = 11, Margin = new Thickness(0, 3, 0, 0) };
            _panelLocalizationBindings.BindAction(_selectionMemoryText, "SelectionMemory.Status", UpdateSelectionMemoryIndicator);
            var recallTooltip = new StackPanel();
            recallTooltip.Children.Add(recallDescription);
            recallTooltip.Children.Add(_selectionMemoryText);
            recall.ToolTip = recallTooltip;
            row.Children.Add(recall);
            row.Children.Add(Icon("M3,7 A5,5 0 1 1 13,7 A5,5 0 1 1 3,7 M12,11 L18,17 M5,7 H11 M8,4 V10",
                "Panel_SaveSearch", "Panel_Colors_SearchSet_Action_ToolTip", OnCreateSearchSelectionSet));

            row.Children.Add(Icon("M6,4 H17 V16 H6 Z M3,13 V1 H14 M8,8 H15 M8,12 H15", "Panel_CopyNames",
                "Panel_Model_CopyNames_ToolTip", () => ExecutePlugin("CopySelectedNames.CBC"), needsSelection: true));
            row.Children.Add(Icon("M3,9 A7,7 0 1 1 17,9 A7,7 0 1 1 3,9 M10,8 V13 M10,5 V5.3",
                "Panel_Bounds", "Panel_Model_BoundsInfo_ToolTip", ShowSelectionBounds, needsSelection: true));
            row.Children.Add(Icon("M2,3 H18 L12,9 V15 L8,17 V9 Z", "Panel_Model_FilterList_Action",
                "Panel_Model_FilterList_ToolTip", () => ExecutePlugin("FilterModels.COMPANY")));

            row.Children.Add(Icon("M2,6 L10,2 L18,6 V13 L10,17 L2,13 Z M2,6 L10,10 L18,6 M10,10 V17",
                "Panel_Section_FitSelection_Action", "Panel_Section_Show_ToolTip", ShowSelectionSectionBox, true, ButtonKind.Section));
            foreach (var button in new[] { CreateMarkSelectionButton(width), CreateCenterPointsButton(width), CreateSelectionNamesButton(width) })
            {
                button.Style = UiTheme.ButtonStyle(ButtonKind.Markup);
                row.Children.Add(button);
            }

            var resetSection = Icon("M3,8 A7,7 0 1 1 5,14 M3,3 V8 H8", "Panel_Reset",
                "Panel_Section_Reset_ToolTip", ResetSelectionSectionBox, kind: ButtonKind.Section);
            var extraCommands = CreateViewMarkupButtons().Concat(CreateExtraMarkerButtons()).ToArray();
            foreach (var button in extraCommands)
                button.Style = UiTheme.ButtonStyle(ButtonKind.Markup);
            _commandBar = new PanelCommandBar(_panelLocalizationBindings, row,
                new[] { resetSection }.Concat(extraCommands).Concat(new[] { CreateClearLiveMarkingsButton() }),
                ShowSettings, () => ExecutePlugin("AboutNavisHelper.CBC"),
                ShowPanelCommandHandler.ShowMode, _panelUiSettings.MiniButtonSize,
                size => { _panelUiSettings.MiniButtonSize = size; _panelUiSettings.Save(); });
            return _commandBar.Element;
        }

        // ============================================================
        //  ВКЛАДКА: AI Цвета
        // ============================================================

        private UIElement CreateAIColorsContent()
        {
            // Grid: верхняя (Auto), лог (Star)
            var grid = new Grid { Margin = new Thickness(8) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                     // 0: настройки
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 1: лог — тянется

            // === Верхняя часть (фиксированная) ===
            var topStack = new StackPanel();

            var settingsHint = new TextBlock
            {
                FontSize = 10,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(120, 120, 120)),
                Margin = new Thickness(0, 0, 0, 6)
            };
            _panelLocalizationBindings.BindText(
                settingsHint,
                "Panel_Colors_Ai_ReadyHint");
            topStack.Children.Add(settingsHint);

            // --- Цветовая схема ---
            topStack.Children.Add(BindPanelText(
                new TextBlock { FontSize = 12, Margin = new Thickness(0, 4, 0, 4) },
                "Panel_ColorScheme"));

            _schemeListBox = new ListBox { Height = 220, Margin = new Thickness(0, 0, 0, 6), FontSize = 12 };
            foreach (ColorSchemeType scheme in Enum.GetValues(typeof(ColorSchemeType)))
                _schemeListBox.Items.Add(CreateSchemeListItem(scheme));

            try { _schemeListBox.SelectedIndex = (int)AIConfig.Instance.GetColorSchemeType() - 1; }
            catch { _schemeListBox.SelectedIndex = 0; }

            _schemeListBox.SelectionChanged += OnSchemeSelectionChanged;
            topStack.Children.Add(_schemeListBox);

            topStack.Children.Add(BindPanelText(
                new TextBlock { FontSize = 12, Margin = new Thickness(0, 0, 0, 4) },
                "Panel_PalettePreview"));
            _previewPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            topStack.Children.Add(_previewPanel);
            UpdateColorPreview();

            topStack.Children.Add(CreateSeparator());

            // --- Кнопка запуска ---
            _aiApplyButton = new Button
            {
                Content = MakeLocalizedButtonContent(
                    "ai_color",
                    "\U0001F3A8",
                    "Panel_Colors_AiApply_Action"),
                Height = 36, FontSize = 13,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 6), Cursor = Cursors.Hand,
                Style = UiTheme.ButtonStyle(ButtonKind.Primary)
            };
            _panelLocalizationBindings.BindToolTip(
                _aiApplyButton,
                "Panel_Colors_Ai_Apply_ToolTip");
            _aiApplyButton.Click += OnApplyColorScheme;
            topStack.Children.Add(_aiApplyButton);

            _localPaletteButton = new Button
            {
                Height = 32,
                FontSize = 12,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6),
                Cursor = Cursors.Hand,
                Style = UiTheme.ButtonStyle(ButtonKind.Neutral)
            };
            _panelLocalizationBindings.BindContent(
                _localPaletteButton,
                "Panel_Colors_Ai_LocalPalette_Action");
            _panelLocalizationBindings.BindToolTip(
                _localPaletteButton,
                "Panel_Colors_Ai_LocalPalette_ToolTip");
            _localPaletteButton.Click += OnApplyLocalPalette;
            topStack.Children.Add(_localPaletteButton);

            var dataNotice = new TextBlock
            {
                FontSize = 10,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(
                    WpfColor.FromRgb(120, 120, 120)),
                Margin = new Thickness(0, 0, 0, 6)
            };
            _panelLocalizationBindings.BindText(
                dataNotice,
                "Panel_Colors_Ai_DataNotice");
            topStack.Children.Add(dataNotice);

            topStack.Children.Add(CreateSeparator());

            // --- Заголовок + кнопки лога ---
            var logHeader = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            logHeader.Children.Add(BindPanelText(
                new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
                "Panel_ModelResponse"));

            var logBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(logBtns, Dock.Right);

            var copyBtn = new Button
            {
                FontSize = 10, Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(4, 0, 0, 0), Cursor = Cursors.Hand,
                Style = UiTheme.ButtonStyle(ButtonKind.Neutral)
            };
            _panelLocalizationBindings.BindContent(copyBtn, "Panel_Copy");
            _panelLocalizationBindings.BindToolTip(
                copyBtn,
                "Panel_Colors_Ai_CopyResponse_ToolTip");
            copyBtn.Click += (s, e) =>
            {
                try
                {
                    if (!string.IsNullOrEmpty(_aiResponseLog?.Text))
                    {
                        var text = _aiResponseLog.Text;
                        Exception threadEx = null;
                        var thread = new System.Threading.Thread(() =>
                        {
                            try
                            {
                                System.Windows.Forms.Clipboard.SetText(text);
                            }
                            catch (Exception ex2)
                            {
                                threadEx = ex2;
                            }
                        });
                        thread.SetApartmentState(System.Threading.ApartmentState.STA);
                        thread.Start();
                        thread.Join(2000);
                        if (threadEx != null)
                            MessageBox.Show(
                                UiLocalizationService.Current.Format(
                                    "Panel_Common_CopyFailed_Format",
                                    threadEx.Message),
                                PanelUi("Panel_Colors_Ai_Title"));
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        UiLocalizationService.Current.Format(
                            "Panel_Common_CopyFailed_Format",
                            ex.Message),
                        PanelUi("Panel_Colors_Ai_Title"));
                }
            };
            logBtns.Children.Add(copyBtn);

            var saveBtn = new Button
            {
                FontSize = 10, Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(4, 0, 0, 0), Cursor = Cursors.Hand,
                Style = UiTheme.ButtonStyle(ButtonKind.Neutral)
            };
            _panelLocalizationBindings.BindContent(saveBtn, "Panel_Save");
            _panelLocalizationBindings.BindToolTip(
                saveBtn,
                "Panel_Colors_Ai_SaveResponse_ToolTip");
            saveBtn.Click += OnSaveAIResponse;
            logBtns.Children.Add(saveBtn);

            logHeader.Children.Add(logBtns);
            topStack.Children.Add(logHeader);

            Grid.SetRow(topStack, 0);
            grid.Children.Add(topStack);

            // === Нижняя часть (тянется за формой) ===
            _aiResponseLog = new TextBox
            {
                MinHeight = 100,
                FontSize = 11,
                FontFamily = new FontFamily("Consolas"),
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = new SolidColorBrush(WpfColor.FromRgb(245, 245, 245)),
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(200, 200, 200)),
            };
            _panelLocalizationBindings.BindAction(
                _aiResponseLog,
                "Colors.AiOutcome",
                RefreshAIResponseOutcome);
            Grid.SetRow(_aiResponseLog, 1);
            grid.Children.Add(_aiResponseLog);

            return grid;
        }
    }
}

