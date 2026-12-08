using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace NavisHelper.WPF
{
    internal sealed class FilteredObjectTable<TRow> where TRow : class
    {
        private readonly PanelLocalizationBindings _bindings;
        private readonly ListCollectionView _view;
        private readonly DockPanel _filterBar;
        private string _query = string.Empty;

        internal FilteredObjectTable(PanelLocalizationBindings bindings, IList rows,
            Func<TRow, string> objectName, Action<IReadOnlyList<TRow>> remove)
        {
            _bindings = bindings;
            _view = new ListCollectionView(rows)
            {
                Filter = row => row is TRow item && (_query.Length == 0 ||
                    (objectName(item) ?? string.Empty).IndexOf(_query, StringComparison.OrdinalIgnoreCase) >= 0)
            };
            Grid = new DataGrid
            {
                AutoGenerateColumns = false, IsReadOnly = true,
                CanUserAddRows = false, CanUserDeleteRows = false, CanUserReorderColumns = false,
                SelectionMode = DataGridSelectionMode.Extended, SelectionUnit = DataGridSelectionUnit.FullRow,
                HeadersVisibility = DataGridHeadersVisibility.Column, ItemsSource = _view,
            };
            UiTheme.ApplyTableSelectionStyle(Grid, verticalGridLines: false);

            var filter = new TextBox { MinWidth = 60 };
            var label = new TextBlock { Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            bindings.BindText(label, "Panel_Objects_NameFilter");
            bindings.BindAction(filter, "FilteredObjectTable.FilterName",
                () => AutomationProperties.SetName(filter, bindings.Text("Panel_Objects_NameFilter")));
            filter.TextChanged += (sender, args) =>
            {
                _query = filter.Text.Trim();
                Update(_view.Refresh);
            };
            _filterBar = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            DockPanel.SetDock(label, Dock.Left);
            _filterBar.Children.Add(label);
            _filterBar.Children.Add(filter);
            Element = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(_filterBar, Dock.Top);
            Element.Children.Add(_filterBar);
            Element.Children.Add(Grid);

            var removeItem = new MenuItem();
            bindings.BindHeader(removeItem, "Panel_Objects_RemoveFromList");
            var menu = new ContextMenu();
            removeItem.Click += (sender, args) =>
            {
                if (!(menu.PlacementTarget is DataGridRow row) || !(row.Item is TRow item)) return;
                var targets = row.IsSelected ? SelectedRows : new[] { item };
                if (targets.Count != 0) Update(() => remove(targets));
            };
            menu.Items.Add(removeItem);
            var rowStyle = new Style(typeof(DataGridRow), Grid.RowStyle);
            rowStyle.Setters.Add(new Setter(FrameworkElement.ContextMenuProperty, menu));
            Grid.RowStyle = rowStyle;
        }

        internal DataGrid Grid { get; }
        internal DockPanel Element { get; }
        internal bool IsUpdating { get; private set; }
        internal IReadOnlyList<TRow> SelectedRows => Grid.SelectedItems.OfType<TRow>().ToList();

        internal void RefreshRows() => Update(_view.Refresh);

        internal void AddFilterAction(Button button)
        {
            DockPanel.SetDock(button, Dock.Right);
            _filterBar.Children.Insert(0, button);
        }

        internal void AddColumn(string property, string titleKey, DataGridLength width)
        {
            var column = new DataGridTextColumn { Binding = new Binding(property), Width = width };
            _bindings.BindColumnHeader(column, titleKey);
            Grid.Columns.Add(column);
        }

        private void Update(Action action)
        {
            var previous = IsUpdating;
            IsUpdating = true;
            try { action(); }
            finally { IsUpdating = previous; }
        }
    }
}
