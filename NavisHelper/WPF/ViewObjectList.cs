using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Controls;
using Autodesk.Navisworks.Api;
using NavisHelper.Core;

namespace NavisHelper.WPF
{
    internal sealed class ViewObjectList
    {
        private readonly ObservableCollection<Row> _rows = new ObservableCollection<Row>();
        private readonly FilteredObjectTable<Row> _table;
        private readonly Func<ModelItem, string> _objectName;
        private PanelDocumentIdentity _identity;

        internal ViewObjectList(PanelLocalizationBindings bindings, Button addSelected, Func<ModelItem, string> objectName)
        {
            _objectName = objectName;
            _table = new FilteredObjectTable<Row>(bindings, _rows, row => row.ObjectName, RemoveRows);
            _table.AddColumn(nameof(Row.ObjectName), "Panel_Object", new DataGridLength(2, DataGridLengthUnitType.Star));
            _table.AddColumn(nameof(Row.ParentName), "Panel_Parent", new DataGridLength(1, DataGridLengthUnitType.Star));
            _table.Grid.Height = 148;
            _table.AddFilterAction(addSelected);
        }

        internal DataGrid Grid => _table.Grid;
        internal DockPanel Element => _table.Element;

        internal void AddSelection(Document document)
        {
            var selection = document?.CurrentSelection?.SelectedItems;
            if (selection == null || selection.Count == 0) return;
            var roots = PanelDocumentIdentity.CaptureRootSet(document);
            if (roots == null) return;
            Prune(document, roots);

            var known = new HashSet<ModelItem>(_rows.Select(row => row.Item));
            var added = new List<Row>();
            foreach (ModelItem item in selection)
            {
                if (item != null && known.Add(item))
                    added.Add(new Row(item, _objectName(item), item.Parent?.DisplayName));
            }

            if (added.Count == 0) return;
            var nextIdentity = PanelDocumentIdentity.Capture(document, known, _identity);
            if (nextIdentity == null) return;
            _identity = nextIdentity;
            foreach (var row in added) _rows.Add(row);
        }

        internal ModelItemCollection CollectSelected(Document document)
        {
            if (document == null || _identity == null || _table.Grid.SelectedItems.Count == 0) return null;
            var roots = PanelDocumentIdentity.CaptureRootSet(document);
            if (roots == null) return null;
            Prune(document, roots);
            var items = new ModelItemCollection();
            foreach (var row in _table.SelectedRows)
            {
                if (PanelDocumentIdentity.TryIsItemInRootSet(row.Item, roots, out var inRoot, _identity) && inRoot)
                    items.Add(row.Item);
            }
            return items;
        }

        internal void Clear()
        {
            _identity = null;
            _rows.Clear();
        }

        internal void Prune(Document document, HashSet<ModelItem> roots)
        {
            if (_identity == null) return;
            if (!ReferenceEquals(document, _identity.Document))
            {
                Clear();
                return;
            }

            if (roots == null || !_identity.TryMatches(document, roots, out var matches) || matches) return;
            for (var index = _rows.Count - 1; index >= 0; index--)
            {
                if (PanelDocumentIdentity.TryIsItemInRootSet(_rows[index].Item, roots, out var inRoot, _identity) && !inRoot)
                    _rows.RemoveAt(index);
            }
            _identity = _rows.Count == 0 ? null : _identity.RetainForRootSet(_rows.Select(row => row.Item), roots);
        }

        private void RemoveRows(IReadOnlyList<Row> rows)
        {
            foreach (var row in rows) _rows.Remove(row);
            if (_rows.Count == 0) _identity = null;
        }

        private sealed class Row
        {
            internal Row(ModelItem item, string objectName, string parentName)
            {
                Item = item;
                ObjectName = objectName;
                ParentName = parentName;
            }

            internal ModelItem Item { get; }
            public string ObjectName { get; }
            public string ParentName { get; }
        }
    }
}
