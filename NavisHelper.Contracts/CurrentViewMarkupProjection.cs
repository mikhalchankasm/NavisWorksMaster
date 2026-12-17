using System;

namespace NavisHelper.Agent.Contracts
{
    public static class CurrentViewMarkupProjection
    {
        // The host supplies official view projection: X/Y in pixels, Z is positive camera depth.
        // Return pixel bounds without clamping; clipping a marker would change its location.
        public static double[] ProjectBox(MarkupWorldBox box, Func<SpatialPoint, SpatialPoint> project,
            int width, int height, double padding, int minimumRadiusPixels, out string warning, double footprintScale = 1)
        {
            SpatialSearchOptionsHelper.ValidateBounds(box == null ? null : box.Min, box == null ? null : box.Max);
            if (width <= 0 || height <= 0 || minimumRadiusPixels < 1 || minimumRadiusPixels > 200)
                throw new ArgumentException("Active view dimensions must be positive; minScreenRadiusPixels must be from 1 to 200.");
            warning = null;
            var left = double.PositiveInfinity;
            var top = double.PositiveInfinity;
            var right = double.NegativeInfinity;
            var bottom = double.NegativeInfinity;
            var points = new System.Collections.Generic.List<SpatialPoint>(8);
            foreach (var x in Ends(box.Min.X, box.Max.X))
            foreach (var y in Ends(box.Min.Y, box.Max.Y))
            foreach (var z in Ends(box.Min.Z, box.Max.Z))
            {
                var p = project(new SpatialPoint { X = x, Y = y, Z = z });
                if (p == null || !Finite(p.X) || !Finite(p.Y) || !Finite(p.Z) || p.Z <= 1e-9)
                {
                    warning = "World box skipped: behind/crossing the camera plane or projection unavailable.";
                    return null;
                }
                points.Add(p);
                left = Math.Min(left, p.X);
                top = Math.Min(top, p.Y);
                right = Math.Max(right, p.X);
                bottom = Math.Max(bottom, p.Y);
            }
            if (right < 0 || left > width || bottom < 0 || top > height || Separated(points, width, height))
            {
                warning = "World box skipped: outside the active frame.";
                return null;
            }
            var centerX = (left + right) / 2;
            var centerY = (top + bottom) / 2;
            var radiusX = Math.Max((right - left) * (1 + padding) / 2, minimumRadiusPixels);
            var radiusY = Math.Max((bottom - top) * (1 + padding) / 2, minimumRadiusPixels);
            var rect = new[] { centerX - radiusX, centerY - radiusY, centerX + radiusX, centerY + radiusY };
            foreach (var coordinate in rect)
                if (!Finite(coordinate) || coordinate < int.MinValue || coordinate > int.MaxValue)
                {
                    warning = "World box skipped: projected bounds exceed the supported screen coordinate range.";
                    return null;
                }
            if (centerX - radiusX * footprintScale < 0 || centerY - radiusY * footprintScale < 0
                || centerX + radiusX * footprintScale > width || centerY + radiusY * footprintScale > height)
                warning = "World box mark crosses the active frame; coordinates were preserved without clamping.";
            return rect;
        }

        public static double CameraDepth(SpatialPoint point, SpatialPoint camera, double a, double b, double c, double d)
        {
            var norm = a * a + b * b + c * c + d * d;
            if (!Finite(norm) || norm <= 1e-24) return double.NaN;
            // Negative camera Z, using the inverse Navisworks quaternion (A/B/C vector, D scalar).
            return -((2 * a * c + 2 * d * b) * (point.X - camera.X)
                + (2 * b * c - 2 * d * a) * (point.Y - camera.Y)
                + (norm - 2 * a * a - 2 * b * b) * (point.Z - camera.Z)) / norm;
        }

        private static double[] Ends(double a, double b) { return a == b ? new[] { a } : new[] { a, b }; }

        // The screen axes were checked above. All projected hull edge normals occur among corner pairs.
        private static bool Separated(System.Collections.Generic.List<SpatialPoint> points, int width, int height)
        {
            foreach (var point in points)
                if (point.X >= 0 && point.X <= width && point.Y >= 0 && point.Y <= height) return false;
            for (int i = 0; i < points.Count; ++i)
            for (int j = 0; j < i; ++j)
            {
                var nx = points[i].Y - points[j].Y;
                var ny = points[j].X - points[i].X;
                var low = Math.Min(0, nx * width) + Math.Min(0, ny * height);
                var high = Math.Max(0, nx * width) + Math.Max(0, ny * height);
                if (points.TrueForAll(p => nx * p.X + ny * p.Y < low)
                    || points.TrueForAll(p => nx * p.X + ny * p.Y > high)) return true;
            }
            return false;
        }

        private static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }
    }
}
