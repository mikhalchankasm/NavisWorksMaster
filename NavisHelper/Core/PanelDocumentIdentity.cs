using System; using System.Collections.Generic; using Autodesk.Navisworks.Api; namespace NavisHelper.Core {
    /// <summary>Captures a <see cref="Document"/> reference and model roots to detect in-place File &gt; Open.</summary>
    internal sealed class PanelDocumentIdentity {
        private readonly Document _document;
        private readonly List<ModelItem> _roots;
        private Dictionary<ModelItem, ModelItem> _itemRoots;
        private bool _hasUnresolvedItem;
        private HashSet<ModelItem> _unverifiedItems;
        private PanelDocumentIdentity(Document document, List<ModelItem> roots, Dictionary<ModelItem, ModelItem> itemRoots = null,
            bool hasUnresolvedItem = false, HashSet<ModelItem> unverifiedItems = null)
        {
            _document = document;
            _roots = roots;
            _itemRoots = itemRoots;
            _hasUnresolvedItem = hasUnresolvedItem;
            _unverifiedItems = unverifiedItems;
        }
        public static PanelDocumentIdentity Capture(Document doc, IEnumerable<ModelItem> items = null, PanelDocumentIdentity previous = null)
        {
            if (doc == null) return null;
            try
            {
                Dictionary<ModelItem, ModelItem> map = null;
                var r = items != null ? CaptureItemRoots(items, out map, previous != null && ReferenceEquals(previous._document,
                    doc) ? previous._itemRoots : null) : null;
                return new PanelDocumentIdentity(doc, r != null && r.Count > 0 ? r : CaptureDocumentRoots(doc), map);
            }
            catch (Exception ex)
            {
                Logger.Warn("Failed to capture panel document identity: " + ex.Message, "DocumentIdentity");
                return null;
            }
        }
        public static PanelDocumentIdentity FromRootSet(Document doc, HashSet<ModelItem> roots, Dictionary<ModelItem,
            ModelItem> itemRoots = null) => doc == null || roots == null ? null : new PanelDocumentIdentity(doc, new List<ModelItem>(roots), itemRoots);
        public static PanelDocumentIdentity FromDocumentUnresolved(Document doc)
        {
            if (doc == null) return null;
            try
            {
                return new PanelDocumentIdentity(doc, CaptureDocumentRoots(doc), null, true);
            }
            catch (Exception ex)
            {
                Logger.Warn("Failed to capture unresolved panel identity: " + ex.Message, "DocumentIdentity");
                return new PanelDocumentIdentity(doc, new List<ModelItem>(), null, true);
            }
        }
        internal Document Document => _document;
        internal bool IsEmpty => _hasUnresolvedItem || _roots == null || _roots.Count == 0;
        private static bool IsStaleHandleException(Exception ex) => ex is ObjectDisposedException || (ex.Message?.IndexOf("Disposed",
            StringComparison.OrdinalIgnoreCase) ?? -1) >= 0 || (ex.Message?.IndexOf("NativeHandle",
            StringComparison.OrdinalIgnoreCase) ?? -1) >= 0 || (ex.Message?.IndexOf("WeakRef", StringComparison.OrdinalIgnoreCase) ?? -1) >= 0;
        public static HashSet<ModelItem> CaptureRootSet(Document doc)
        {
            try
            {
                return new HashSet<ModelItem>(CaptureDocumentRoots(doc));
            }
            catch (Exception ex)
            {
                Logger.Warn("Failed to read active document roots: " + ex.Message, "DocumentIdentity");
                return null;
            }
        }
        internal static bool TryResolveInactiveRoots(Document doc, PanelDocumentIdentity identity, out HashSet<ModelItem> rootSet, out bool staleOrDisposed)
        {
            rootSet = null;
            staleOrDisposed = false;
            try
            {
                if (doc == null || doc.IsClear)
                {
                    staleOrDisposed = true;
                    return false;
                }
                var set = new HashSet<ModelItem>();
                if (doc.Models != null) foreach (Model m in doc.Models) if (m?.RootItem != null) set.Add(m.RootItem);
                rootSet = set;
                if (identity == null || !identity.TryHasAnyRoot(doc, rootSet, out var hasRoot)) return false;
                if (!hasRoot) staleOrDisposed = true;
                return hasRoot;
            }
            catch (Exception ex)
            {
                Logger.Warn("Failed to inspect inactive document roots: " + ex.Message, "DocumentIdentity");
                staleOrDisposed = IsStaleHandleException(ex);
                return false;
            }
        }
        public static bool TryIsItemInRootSet(ModelItem item, HashSet<ModelItem> rootSet, out bool inRootSet, PanelDocumentIdentity identity = null)
        {
            inRootSet = false;
            if (rootSet == null) return false;
            if (item == null) return true;
            if (identity?._itemRoots != null && identity._itemRoots.TryGetValue(item, out var knownRoot))
            {
                inRootSet = rootSet.Contains(knownRoot);
                return true;
            }
            try
            {
                inRootSet = rootSet.Contains(GetRoot(item));
                return true;
            }
            catch (Exception ex)
            {
                Logger.Warn("Failed to resolve item root: " + ex.Message, "DocumentIdentity");
                if (IsStaleHandleException(ex))
                {
                    inRootSet = false;
                    return true;
                }
                return false;
            }
        }
        public static bool IsItemInRootSet(ModelItem item, HashSet<ModelItem> rootSet) => TryIsItemInRootSet(item, rootSet, out var inRootSet) && inRootSet;
        public static ModelItemCollection PartitionForRestore<TVal>(ref ModelItemCollection items, HashSet<ModelItem> rootSet, Dictionary<ModelItem,
            TVal> originals, out Dictionary<ModelItem, TVal> unverifiedOriginals, PanelDocumentIdentity identity = null)
        {
            unverifiedOriginals = null;
            if (rootSet == null || items == null || items.Count == 0) return null;
            var live = new ModelItemCollection();
            ModelItemCollection unverified = null;
            foreach (var item in items)
            {
                if (!TryIsItemInRootSet(item, rootSet, out var inRoot, identity))
                {
                    if (unverified == null) unverified = new ModelItemCollection();
                    unverified.Add(item);
                    if (originals != null && originals.TryGetValue(item, out var o))
                    {
                        if (unverifiedOriginals == null) unverifiedOriginals = new Dictionary<ModelItem, TVal>();
                        unverifiedOriginals[item] = o;
                    }
                }
                else if (inRoot) live.Add(item);
            }
            items = live;
            return unverified;
        }
        public PanelDocumentIdentity Merge(PanelDocumentIdentity other)
        {
            if (other == null || !ReferenceEquals(_document, other._document)) return this;
            var merged = new HashSet<ModelItem>(_roots);
            foreach (var r in other._roots) merged.Add(r);
            Dictionary<ModelItem, ModelItem> map = _itemRoots != null || other._itemRoots != null ? new Dictionary<ModelItem,
                ModelItem>(_itemRoots ?? new Dictionary<ModelItem, ModelItem>()) : null;
            if (map != null && other._itemRoots != null) foreach (var kv in other._itemRoots) map[kv.Key] = kv.Value;
            return new PanelDocumentIdentity(_document, new List<ModelItem>(merged), map, _hasUnresolvedItem || other._hasUnresolvedItem);
        }
        internal PanelDocumentIdentity RetainForRootSet(IEnumerable<ModelItem> items, HashSet<ModelItem> rootSet)
        {
            if (_document == null || rootSet == null) return this;
            var map = new Dictionary<ModelItem, ModelItem>();
            var seen = new HashSet<ModelItem>();
            HashSet<ModelItem> unverified = null;
            foreach (var i in items)
            {
                if (i == null) continue;
                ModelItem r = null;
                var ok = _itemRoots != null && _itemRoots.TryGetValue(i, out r);
                if (!ok)
                {
                    try
                    {
                        r = GetRoot(i);
                        ok = true;
                    }
                    catch (Exception ex)
                    {
                        if (!IsStaleHandleException(ex)) (unverified ?? (unverified = new HashSet<ModelItem>())).Add(i);
                        Logger.Warn("Failed to retain item root: " + ex.Message, "DocumentIdentity");
                    }
                }
                if (ok && rootSet.Contains(r))
                {
                    map[i] = r;
                    seen.Add(r);
                }
            }
            if (seen.Count == 0 && unverified != null && _roots != null) foreach (var r in _roots) if (rootSet.Contains(r)) seen.Add(r);
            return new PanelDocumentIdentity(_document, new List<ModelItem>(seen), map, false, unverified);
        }
        public bool Matches(Document doc, HashSet<ModelItem> rootSet = null, bool requireExact = false) => CheckRoots(doc, true, rootSet, out _, requireExact);
        public bool HasAnyRoot(Document doc, HashSet<ModelItem> rootSet = null) => CheckRoots(doc, false, rootSet, out _);
        public bool TryMatches(Document doc, HashSet<ModelItem> rootSet, out bool matches, bool requireExact = false)
        {
            matches = CheckRoots(doc, true, rootSet, out var failed, requireExact);
            return !failed;
        }
        public bool TryHasAnyRoot(Document doc, HashSet<ModelItem> rootSet, out bool hasAny)
        {
            hasAny = CheckRoots(doc, false, rootSet, out var failed);
            return !failed;
        }
        private bool CheckRoots(Document doc, bool requireAll, HashSet<ModelItem> rootSet, out bool checkFailed, bool requireExact = false)
        {
            checkFailed = false;
            if (_document == null || doc == null || !ReferenceEquals(_document, doc) || _roots == null) return false;
            try
            {
                if (doc.IsClear) return requireAll && !_hasUnresolvedItem && _roots.Count == 0 && (_unverifiedItems == null || _unverifiedItems.Count == 0) &&
                    _document.IsClear;
                rootSet = rootSet ?? new HashSet<ModelItem>(CaptureDocumentRoots(doc));
                if (_roots.Count == 0 && (!requireAll || _unverifiedItems == null || _unverifiedItems.Count == 0)) return false;
                if (requireAll && (_hasUnresolvedItem || rootSet.Count < _roots.Count || (requireExact && rootSet.Count != _roots.Count))) return false;
                foreach (var r in _roots) if (rootSet.Contains(r) != requireAll) return !requireAll;
                if (requireAll && _unverifiedItems != null) foreach (var u in _unverifiedItems)
                {
                    if (!TryIsItemInRootSet(u, rootSet, out var ok, this))
                    {
                        checkFailed = true;
                        return false;
                    }
                    if (!ok) return false;
                }
                return requireAll;
            }
            catch (Exception ex)
            {
                checkFailed = true;
                Logger.Warn("Failed to validate panel document identity: " + ex.Message, "DocumentIdentity");
                return false;
            }
        }
        private static ModelItem GetRoot(ModelItem item)
        {
            var r = item;
            for (var p = r.Parent; p != null; p = r.Parent) r = p;
            return r;
        }
        private static List<ModelItem> CaptureItemRoots(IEnumerable<ModelItem> items, out Dictionary<ModelItem, ModelItem> itemRoots, Dictionary<ModelItem,
            ModelItem> cachedRoots = null)
        {
            var seen = new HashSet<ModelItem>();
            itemRoots = new Dictionary<ModelItem, ModelItem>();
            foreach (var i in items) if (i != null)
            {
                if (cachedRoots == null || !cachedRoots.TryGetValue(i, out var r)) r = GetRoot(i);
                itemRoots[i] = r;
                seen.Add(r);
            }
            return new List<ModelItem>(seen);
        }
        private static List<ModelItem> CaptureDocumentRoots(Document doc)
        {
            var roots = new List<ModelItem>();
            if (doc?.Models != null) foreach (Model m in doc.Models) if (m?.RootItem != null) roots.Add(m.RootItem);
            return roots;
        }
        } }
