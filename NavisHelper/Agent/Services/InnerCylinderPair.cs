using System;
using System.Collections.Generic;
using System.Linq;

namespace NavisHelper.Agent.Services
{
    // Accept only complete regular triangulated walls. A box, display name or fitted radius alone proves nothing.
    internal sealed class InnerCylinderPair
    {
        internal struct V
        {
            private readonly double x, y, z;
            public V(double x, double y, double z) { this.x = x; this.y = y; this.z = z; }
            public static V operator +(V a, V b) => new V(a.x + b.x, a.y + b.y, a.z + b.z);
            public static V operator -(V a, V b) => new V(a.x - b.x, a.y - b.y, a.z - b.z);
            public static V operator *(V a, double s) => new V(a.x * s, a.y * s, a.z * s);
            public double Dot(V b) => x * b.x + y * b.y + z * b.z;
            public V Cross(V b) => new V(y * b.z - z * b.y, z * b.x - x * b.z, x * b.y - y * b.x);
            public double Length => Math.Sqrt(Dot(this));
            public V Unit => this * (1 / Length);
        }

        private V start, end;
        private double radius, apothem;

        public static int Select(List<V> first, List<V> second, out double r1, out double r2)
        {
            var a = Fit(first);
            var b = Fit(second);
            r1 = a?.radius ?? 0;
            r2 = b?.radius ?? 0;
            if (a == null || b == null) return -1;
            var da = a.end - a.start;
            var db = b.end - b.start;
            var depth = Math.Min(da.Length, db.Length);
            var tolerance = Math.Min(Math.Min(r1, r2), depth) * 0.0005;
            if (!(da.Unit.Cross(db.Unit).Length * Math.Max(r1, r2) <= tolerance)) return -1;
            if (!((a.start - b.start).Length <= tolerance && (a.end - b.end).Length <= tolerance) &&
                !((a.start - b.end).Length <= tolerance && (a.end - b.start).Length <= tolerance)) return -1;
            // Both fitted walls may deviate radially even when axial tolerance is tiny.
            var margin = 2 * tolerance + (r1 + r2) * 0.0001;
            if (r1 + margin < b.apothem) return 0;
            if (r2 + margin < a.apothem) return 1;
            return -1;
        }

        private static InnerCylinderPair Fit(List<V> vertices)
        {
            if (vertices == null || vertices.Count < 72 || vertices.Count % 3 != 0) return null;
            var origin = vertices[0];
            var points = vertices.Select(p => p - origin).ToArray();
            if (!points.All(p => p.Length < double.MaxValue)) return null;
            // Prefer a wide base for the axis, avoiding narrow, noise-sensitive cap triangles.
            var best = 0;
            double area = 0;
            for (var i = 0; i < points.Length; i += 3)
            {
                var size = (points[i + 1] - points[i]).Cross(points[i + 2] - points[i]).Length;
                if (size > area) { best = i; area = size; }
            }
            var u = points[best + 1] - points[best];
            var v = points[best + 2] - points[best];
            foreach (var candidate in new[] { u, v, v - u, u.Cross(v) })
            {
                if (!(candidate.Length > 0)) continue;
                var result = FitAxis(origin, points, candidate.Unit);
                if (result != null) return result;
            }
            return null;
        }

        private static InnerCylinderPair FitAxis(V origin, V[] points, V axis)
        {
            var z = points.Select(p => p.Dot(axis)).ToArray();
            var low = z.Min();
            var high = z.Max();
            var flat = points.Select((p, i) => p - axis * z[i]).ToArray();
            var a = flat.OrderByDescending(p => p.Length).First();
            var b = flat.OrderByDescending(p => (p - a).Length).First();
            var u = (b - a).Unit;
            var v = axis.Cross(u);
            var c = flat.Select(p => p - a).OrderByDescending(p => Math.Abs(v.Dot(p))).First();
            var width = (b - a).Length;
            if (!(Math.Abs(v.Dot(c)) > width * 0.1)) return null;
            var center = a + u * (width / 2) + v * ((c.Dot(c) - width * u.Dot(c)) / (2 * v.Dot(c)));
            var r = (center - a).Length;
            var eps = r * 0.0001;
            if (!(r > 0 && high - low > 2 * eps)) return null;
            var axialTolerance = Math.Min(eps, (high - low) * 0.0001);
            var top = z.Select(h => Math.Abs(high - h) <= axialTolerance).ToArray();
            var walls = new List<int>();
            for (var i = 0; i < points.Length; i++)
            {
                if (!top[i] && Math.Abs(low - z[i]) > axialTolerance) return null;
                if (i % 3 == 0 && (top[i] != top[i + 1] || top[i] != top[i + 2])) walls.Add(i);
            }
            int n = walls.Count / 2;
            if (n < 12 || walls.Count != 2 * n) return null;

            // Map every vertex to a ring station. Only cap triangles can use the center.
            var station = new int[points.Length];
            u = (a - center).Unit;
            v = axis.Cross(u);
            for (var i = 0; i < points.Length; i++)
            {
                var delta = flat[i] - center;
                if (delta.Length <= eps) { station[i] = -1; continue; }
                var step = 2 * Math.PI / n;
                var slot = (int)Math.Round(Math.Atan2(delta.Dot(v), delta.Dot(u)) / step);
                var expected = u * (r * Math.Cos(step * slot)) + v * (r * Math.Sin(step * slot));
                if (!((expected - delta).Length <= eps)) return null;
                station[i] = (slot + n) % n;
            }
            // Each sector needs one base edge on each ring and a shared diagonal.
            var tips = new int[2 * n];
            foreach (var i in walls)
            {
                var tip = top[i] == top[i + 1] ? 2 : top[i] == top[i + 2] ? 1 : 0;
                var left = station[i + (tip + 1) % 3];
                var right = station[i + (tip + 2) % 3];
                var other = station[i + tip];
                if (left < 0 || right < 0 || (other != left && other != right)) return null;
                int sector = (left + 1) % n == right ? left : (right + 1) % n == left ? right : -1;
                if (sector < 0) return null;
                int slot = 2 * sector + (top[i + tip] ? 1 : 0);
                if (tips[slot] != 0 || tips[slot ^ 1] == other + 1) return null;
                tips[slot] = other + 1;
            }
            return new InnerCylinderPair
            {
                start = origin + center + axis * low, end = origin + center + axis * high,
                radius = r, apothem = r * Math.Cos(Math.PI / n)
            };
        }
    }
}
