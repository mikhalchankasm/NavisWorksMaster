using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.ComApi;
using Com = Autodesk.Navisworks.Api.Interop.ComApi;
using V = NavisHelper.Agent.Services.InnerCylinderPair.V;

namespace NavisHelper.Agent.Services
{
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class CylinderMeshReader : Com.InwSimplePrimitivesCB
    {
        private const int MaxTriangles = 8192;
        private readonly List<V> _points = new List<V>();
        private double[] _matrix;
        private bool _unsupported;

        internal static List<V> Read(ModelItem item)
        {
            if (item.Children.Any() || item.Geometry.PrimitiveCount > MaxTriangles) return null;
            var path = (Com.InwOaPath3)ComApiBridge.ToInwOaPath(item);
            var reader = new CylinderMeshReader();
            foreach (Com.InwOaFragment3 fragment in path.Fragments())
            {
                if (!item.Equals(ComApiBridge.ToModelItem(fragment.path))) return null;
                var transform = (Com.InwLTransform3f3)fragment.GetLocalToWorldMatrix();
                var m = ((Array)transform.Matrix).Cast<object>().Select(x => Convert.ToDouble(x)).ToArray();
                if (m.Length != 16 || m[3] != 0 || m[7] != 0 || m[11] != 0 || m[15] != 1) return null;
                reader._matrix = m;
                fragment.GenerateSimplePrimitives(Com.nwEVertexProperty.eNONE, reader);
                if (reader._unsupported) return null;
            }
            return reader._points;
        }

        private V World(Com.InwSimpleVertex vertex)
        {
            var coords = (Array)vertex.coord;
            var i = coords.GetLowerBound(0);
            var x = Convert.ToDouble(coords.GetValue(i));
            var y = Convert.ToDouble(coords.GetValue(i + 1));
            var z = Convert.ToDouble(coords.GetValue(i + 2));
            var m = _matrix;
            return new V(x * m[0] + y * m[4] + z * m[8] + m[12],
                x * m[1] + y * m[5] + z * m[9] + m[13], x * m[2] + y * m[6] + z * m[10] + m[14]);
        }

        public void Triangle(Com.InwSimpleVertex a, Com.InwSimpleVertex b, Com.InwSimpleVertex c)
        {
            if (_points.Count >= 3 * MaxTriangles) { _unsupported = true; return; }
            _points.Add(World(a));
            _points.Add(World(b));
            _points.Add(World(c));
        }
        public void Line(Com.InwSimpleVertex a, Com.InwSimpleVertex b) => _unsupported = true;
        public void Point(Com.InwSimpleVertex a) => _unsupported = true;
        public void SnapPoint(Com.InwSimpleVertex a) { }
    }
}
