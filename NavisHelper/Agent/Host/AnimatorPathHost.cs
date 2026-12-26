using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;
using NavisHelper.Agent.Services;
using V = NavisHelper.Agent.Services.InnerCylinderPair.V;

namespace NavisHelper.Agent.Host
{
    internal sealed class AnimatorPathHost
    {
        private readonly Document _document;
        private readonly ModelItem[] _items, _stationary, _roots;
        private readonly string[] _paths;
        private readonly double[][] _initial, _movingInitial;
        private readonly double _scale;
        private readonly Units _units;
        private readonly Func<ModelItem, double[]> _pose;
        private readonly ClashIsolationDocumentIdentity _identity;
        private readonly AnimatorPathCheck _check;
        private readonly Dictionary<ModelItem, Tuple<bool, ModelItem[]>> _scope;
        internal AnimatorPathHost(Document document, AnimatorPlayRequest request, IList<ModelItem> moving,
            IEnumerable<ModelItem> movingScope, double[][] movingInitial, Func<ModelItem, double[]> pose, double scale)
        {
            _document = document; _pose = pose; _scale = scale; _units = document.Units;
            _movingInitial = movingInitial;
            _identity = ClashIsolationDocumentIdentity.Capture(document); _roots = document.Models.RootItems.ToArray();
            string Path(ModelItem item) => string.Join("/", document.Models.CreateIndexPath(item));
            var movingPaths = moving.Select(Path).ToArray();
            AnimatorPathCheck.ValidatePaths(movingPaths.Concat(request.StationaryPaths).ToArray(), 1100);
            var pending = new Stack<ModelItem>();
            foreach (var path in request.StationaryPaths)
            {
                AnimatorSceneQuery.CheckDeadline();
                var item = document.Models.ResolveIndexPath(AnimatorPathCheck.ParsePath(path));
                if (item == null || item.IsDisposed || item.Parent == null || Path(item) != path)
                    throw new ArgumentException("Stationary path is missing, stale or a model root.");
                pending.Push(item);
            }
            var leaves = new List<ModelItem>();
            var visited = new HashSet<ModelItem>();
            var budget = 10000;
            while (pending.Count > 0)
            {
                AnimatorSceneQuery.CheckDeadline();
                var item = pending.Pop();
                if (item.IsDisposed || !visited.Add(item)) throw new ArgumentException("Invalid stationary geometry scope.");
                if (item.HasGeometry) leaves.Add(item);
                else if (!item.Children.Any()) throw new ArgumentException("Stationary scope contains unsupported leaves.");
                if (leaves.Count > 1000) throw new ArgumentException("Stationary geometry scope is too large.");
                foreach (var child in item.Children)
                {
                    if (--budget < 0) throw new ArgumentException("Stationary traversal is too large.");
                    pending.Push(child);
                }
            }
            _stationary = leaves.OrderBy(Path, StringComparer.Ordinal).ToArray();
            if (_stationary.Length == 0 || (long)moving.Count * _stationary.Length * (request.Steps + 1) > 10000)
                throw new ArgumentException("Incomplete geometry or excessive pair/sample work.");
            _items = moving.Concat(_stationary).ToArray(); _paths = _items.Select(Path).ToArray();
            _scope = visited.Concat(movingScope).ToDictionary(i => i, i => Tuple.Create(i.HasGeometry, i.Children.ToArray()));
            _initial = _stationary.Select(pose).ToArray();
            var triangles = 0;
            double[] Read(ModelItem item)
            {
                AnimatorSceneQuery.CheckDeadline();
                var vertices = CylinderMeshReader.Read(item);
                if (vertices == null || vertices.Count < 3 || vertices.Count % 3 != 0 || (triangles += vertices.Count / 3) > 32768)
                    throw new ArgumentException("Unsupported or incomplete triangle geometry.");
                return vertices.SelectMany(v => new[] { v.Dot(new V(1, 0, 0)) * scale,
                    v.Dot(new V(0, 1, 0)) * scale, v.Dot(new V(0, 0, 1)) * scale }).ToArray();
            }
            _check = new AnimatorPathCheck(movingPaths, moving.Select(Read).ToArray(),
                _stationary.Select(Path).ToArray(), _stationary.Select(Read).ToArray(), request.Steps);
            CheckState();
        }
        internal void CheckState()
        {
            // Cleanup must verify state even when the request has been cancelled or its deadline expired.
            if (_document.IsDisposed || !ReferenceEquals(_document, Application.ActiveDocument) || _document.Units != _units ||
                !_identity.Matches(_document) || !_roots.SequenceEqual(_document.Models.RootItems) || _items.Any(i => i.IsDisposed) ||
                _scope.Any(p => p.Key.IsDisposed || p.Key.HasGeometry != p.Value.Item1 || !p.Value.Item2.SequenceEqual(p.Key.Children)) ||
                !_paths.SequenceEqual(_items.Select(i => string.Join("/", _document.Models.CreateIndexPath(i)))))
                throw new InvalidOperationException("Animator path document or geometry identity changed.");
            AnimatorPathCheck.VerifyTransforms(_initial, _stationary.Select(_pose).ToArray(), _scale);
        }
        internal void Sample(AnimatorPlaySample measured)
        {
            CheckState();
            AnimatorPathCheck.VerifyTransforms(_movingInitial, _items.Take(_movingInitial.Length).Select(_pose).ToArray(), _scale, measured);
            _check.Sample(measured);
        }
        internal AnimatorPathResult Complete(AnimatorPlayResponse playback) { CheckState(); return _check.Complete(playback); }
    }
}
