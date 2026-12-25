using System;
using System.Collections.Generic;
using System.Globalization;

namespace NavisHelper.Agent.Contracts
{
    public sealed class SectionBoxRequest
    {
        public string Operation { get; set; }
        public SectionBoxGeometry Box { get; set; }
        public BoxVector3 Min { get; set; }
        public BoxVector3 Max { get; set; }
        public bool? Apply { get; set; }
    }

    public sealed class SectionBoxResponse
    {
        public string Operation { get; set; }
        public bool Apply { get; set; }
        public bool Applied { get; set; }
        public bool Enabled { get; set; }
        public SectionBoxGeometry Box { get; set; }
        public SectionBoxGeometry Readback { get; set; }
        public bool? ReadbackMatches { get; set; }
        public string Message { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public static class SectionBoxWriteRules
    {
        public static string Describe(SectionBoxRequest request)
        {
            var set = string.Equals(request?.Operation, "set", StringComparison.OrdinalIgnoreCase);
            var clear = string.Equals(request?.Operation, "clear", StringComparison.OrdinalIgnoreCase);
            var fit = string.Equals(request?.Operation, "fit_selection", StringComparison.OrdinalIgnoreCase);
            if (!set && !clear && !fit) return "operation must be set, clear or fit_selection.";
            if (clear || fit)
                return request.Box != null || request.Min != null || request.Max != null
                    ? request.Operation.ToLowerInvariant() + " takes no box, min or max." : null;
            if (request.Box != null ? request.Min != null || request.Max != null : request.Min == null || request.Max == null)
                return "set needs either box or both min and max.";
            return null;
        }

        public static SectionBoxGeometry PlanBox(SectionBoxRequest request, string units, Func<SectionBoxGeometry> fitSelection)
        {
            var error = Describe(request);
            if (error != null) throw new ArgumentException(error);
            if (request.Operation.Equals("clear", StringComparison.OrdinalIgnoreCase)) return null;
            var box = request.Operation.Equals("fit_selection", StringComparison.OrdinalIgnoreCase)
                ? fitSelection()
                : request.Box ?? FromMinMax(request.Min, request.Max, units);
            SectionBoxGeometryRules.Validate(box);
            if (!string.Equals(box.DocumentUnits, units, StringComparison.Ordinal))
                throw new ArgumentException("box.documentUnits must match the document units.");
            return box;
        }

        public static SectionBoxGeometry FromMinMax(BoxVector3 min, BoxVector3 max, string units)
        {
            // Validate each endpoint independently before checking strict ordering.
            SectionBoxGeometryRules.ValidateBounds(min, min);
            SectionBoxGeometryRules.ValidateBounds(max, max);
            if (max.X <= min.X || max.Y <= min.Y || max.Z <= min.Z)
                throw new ArgumentException("max must be greater than min on every axis.");
            var box = new SectionBoxGeometry
            {
                DocumentUnits = units,
                Center = Vector(min.X * 0.5 + max.X * 0.5, min.Y * 0.5 + max.Y * 0.5, min.Z * 0.5 + max.Z * 0.5),
                HalfExtents = Vector(max.X * 0.5 - min.X * 0.5, max.Y * 0.5 - min.Y * 0.5, max.Z * 0.5 - min.Z * 0.5),
                Axes = SectionBoxGeometryRules.AxesFromQuaternion(0, 0, 0, 1),
            };
            SectionBoxGeometryRules.Validate(box);
            return box;
        }

        public static bool ExceedsFramingWidth(SectionBoxGeometry box, double millimetersPerUnit)
        {
            if (box == null) return false;
            // Project all three local half-axes onto the two horizontal document axes.
            var h = box.HalfExtents;
            var a = box.Axes;
            var x = Math.Abs(a[0].X) * h.X + Math.Abs(a[1].X) * h.Y + Math.Abs(a[2].X) * h.Z;
            var y = Math.Abs(a[0].Y) * h.X + Math.Abs(a[1].Y) * h.Y + Math.Abs(a[2].Y) * h.Z;
            // Ignore round-off at exactly 60 m when projecting a rotated box.
            return Math.Max(x, y) * millimetersPerUnit > 30000 + 1e-8;
        }

        public static double[] QuaternionFromAxes(IList<BoxVector3> axes)
        {
            SectionBoxGeometryRules.Validate(new SectionBoxGeometry
            {
                DocumentUnits = "meters", Center = Vector(0, 0, 0), HalfExtents = Vector(1, 1, 1),
                Axes = axes == null ? null : new List<BoxVector3>(axes),
            });
            var a = axes[0]; var b = axes[1]; var c = axes[2];
            // Shepperd: select the largest squared component to avoid division by w near 180 degrees.
            // Each row is a rotated basis vector, the transpose of the usual column rotation matrix.
            var candidates = new[] { 1 + a.X - b.Y - c.Z, 1 - a.X + b.Y - c.Z,
                1 - a.X - b.Y + c.Z, 1 + a.X + b.Y + c.Z };
            var largest = 0;
            for (var i = 1; i < 4; i++)
                if (candidates[i] > candidates[largest]) largest = i;
            var s = 2 * Math.Sqrt(candidates[largest]);
            double[] q;
            switch (largest)
            {
                case 0: q = new[] { s / 4, (a.Y + b.X) / s, (a.Z + c.X) / s, (b.Z - c.Y) / s }; break;
                case 1: q = new[] { (a.Y + b.X) / s, s / 4, (b.Z + c.Y) / s, (c.X - a.Z) / s }; break;
                case 2: q = new[] { (a.Z + c.X) / s, (b.Z + c.Y) / s, s / 4, (a.Y - b.X) / s }; break;
                default: q = new[] { (b.Z - c.Y) / s, (c.X - a.Z) / s, (a.Y - b.X) / s, s / 4 }; break;
            }
            var length = Math.Sqrt(q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3]);
            for (var i = 0; i < 4; i++) q[i] /= length;
            return q;
        }

        public static string BuildClippingJson(SectionBoxGeometry box, double ex, double ey, double ez)
        {
            SectionBoxGeometryRules.Validate(box);
            var min = Vector(box.Center.X - box.HalfExtents.X, box.Center.Y - box.HalfExtents.Y, box.Center.Z - box.HalfExtents.Z);
            var max = Vector(box.Center.X + box.HalfExtents.X, box.Center.Y + box.HalfExtents.Y, box.Center.Z + box.HalfExtents.Z);
            SectionBoxGeometryRules.ValidateBounds(min, max);
            if (min.X == max.X || min.Y == max.Y || min.Z == max.Z)
                throw new ArgumentException("The box extents cannot be represented at this center.");
            return "{\"Type\":\"ClipPlaneSet\",\"Version\":1,\"OrientedBox\":{\"Type\":\"OrientedBox3D\",\"Version\":1,\"Box\":[" +
                JsonVector(min) + "," + JsonVector(max) + "],\"Rotation\":" + JsonVector(Vector(ex, ey, ez)) + "},\"Enabled\":true}";
        }

        private static BoxVector3 Vector(double x, double y, double z) => new BoxVector3 { X = x, Y = y, Z = z };
        private static string JsonVector(BoxVector3 v) => "[" + Number(v.X) + "," + Number(v.Y) + "," + Number(v.Z) + "]";
        private static string Number(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) throw new ArgumentException("Clipping coordinates must be finite.");
            return value.ToString("R", CultureInfo.InvariantCulture);
        }
    }
}
