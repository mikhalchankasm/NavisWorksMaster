using System;

namespace NavisHelper.Agent.Contracts
{
    public static class ViewpointCameraPresetPlanHelper
    {
        public static string Operation(ViewpointSetCameraRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            var operation = (request.Operation ?? "exact").Trim().ToLowerInvariant();
            if (operation == "exact" || operation == "projection" || operation == "top" || operation == "straighten" ||
                operation == "align_x" || operation == "align_y" || operation == "align_z") return operation;
            throw new ArgumentException("Unknown camera operation.", nameof(request));
        }

        public static ViewpointCameraPlan Build(ViewpointSetCameraRequest request, ViewpointCameraPlan current)
        {
            var operation = Operation(request);
            if (operation == "exact") return ViewpointCameraPlanHelper.Build(request);
            if (request.Position != null || request.Target != null || request.Direction != null || request.Up != null || request.HeightField.HasValue ||
                (operation != "projection" && request.Projection != null) || (operation != "top" && request.ZoomTo != null))
                throw new ArgumentException("Preset operations cannot mix exact camera inputs; only projection accepts projection and only top accepts zoomTo.");
            if (request.ZoomTo != null)
            {
                var box = request.ZoomTo.BoundingBox;
                if (box == null || !ViewpointCameraPlanHelper.IsFinitePoint(box.Min) || !ViewpointCameraPlanHelper.IsFinitePoint(box.Max))
                    throw new ArgumentException("top zoomTo requires a boundingBox with finite min/max.");
                var span = Add(box.Max, Scale(box.Min, -1));
                var center = Add(box.Min, Scale(span, 0.5));
                var offset = Math.Max(1, Math.Max(span.X, Math.Max(span.Y, span.Z)));
                return ViewpointCameraPlanHelper.Build(new ViewpointSetCameraRequest
                {
                    Position = Add(center, Point(0, 0, offset)), Target = center, Up = Point(0, 1, 0), Projection = "orthographic",
                    ZoomTo = request.ZoomTo, SaveName = request.SaveName, SaveFolderPath = request.SaveFolderPath,
                });
            }
            if (current == null || !current.HeightField.HasValue || !ViewpointCameraPlanHelper.IsFinitePoint(current.Position))
                throw new ArgumentException("Current camera framing is unavailable.");
            var direction = Unit(current.Direction);
            var distance = current.FocalDistance;
            var focus = Add(current.Position, Scale(direction, distance));
            var projection = operation == "projection" ? ViewpointCameraPlanHelper.NormalizeProjection(request.Projection) :
                operation == "top" ? "orthographic" : current.Projection;
            if (projection == null) throw new ArgumentException("projection must be perspective, orthographic, or ortho.");
            var keep = operation == "projection" || operation == "straighten";
            var noFocus = keep && projection == current.Projection && distance == 0;
            var height = ConvertHeight(current.Projection, projection, current.HeightField.Value, noFocus ? 1 : distance);
            var up = current.Up;
            if (operation == "top" || operation == "align_z") direction = Point(0, 0, -1);
            if (operation == "align_x") direction = Point(-1, 0, 0);
            if (operation == "align_y") direction = Point(0, -1, 0);
            if (operation != "projection") up = Math.Abs(direction.Z) > 1 - 1e-6 ? Point(0, 1, 0) : Point(0, 0, 1);
            // Validate unchanged camera positions in camera-relative coordinates to avoid losing a small displacement at large origins.
            var plan = ViewpointCameraPlanHelper.Build(new ViewpointSetCameraRequest
            {
                Position = keep ? Point(0, 0, 0) : Add(focus, Scale(direction, -distance)),
                Target = keep ? Scale(direction, noFocus ? 1 : distance) : focus, Up = up, Projection = projection, HeightField = height,
                SaveName = request.SaveName, SaveFolderPath = request.SaveFolderPath,
            });
            if (!keep && Math.Abs(plan.FocalDistance - distance) > distance * 1e-6)
                throw new ArgumentException("Document coordinates cannot preserve focal distance at this scale.");
            if (keep)
            {
                plan.Position = current.Position;
                plan.Target = !noFocus && ViewpointCameraPlanHelper.IsFinitePoint(focus) ? focus : null;
                plan.FocalDistance = distance;
            }
            return plan;
        }

        public static double ConvertHeight(string source, string target, double height, double distance)
        {
            if (double.IsNaN(distance) || double.IsInfinity(distance) || distance <= 0 ||
                double.IsNaN(height) || double.IsInfinity(height) || height <= 0 || (source == "perspective" && height >= Math.PI))
                throw new ArgumentException("Current camera must have finite positive focal distance and valid heightField.");
            if (source == target) return height;
            return target == "orthographic" ? distance * (2 * Math.Tan(height / 2)) : 2 * Math.Atan((height / distance) / 2);
        }

        public static bool ProjectionMatches(ViewpointCameraPlan plan, string observed)
        {
            return plan.Projection == ViewpointCameraPlanHelper.NormalizeProjection(observed);
        }

        public static bool OrientationMatches(ViewpointCameraPlan plan, Point3Info direction, Point3Info up)
        {
            try
            {
                var expectedDirection = Unit(plan.Direction);
                var requestedUp = Unit(plan.Up);
                var expectedUp = Unit(Add(requestedUp, Scale(expectedDirection, -Dot(requestedUp, expectedDirection))));
                return Near(expectedDirection, Unit(direction)) && Near(expectedUp, Unit(up));
            }
            catch (ArgumentException) { return false; }
        }

        // Rotation3D stores (X, Y, Z, W). Camera forward is local -Z; up is local +Y.
        public static void Orientation(double a, double b, double c, double d, out Point3Info direction, out Point3Info up)
        {
            direction = Point(-2 * (a * c + b * d), -2 * (b * c - a * d), -(1 - 2 * (a * a + b * b)));
            up = Point(2 * (a * b - c * d), 1 - 2 * (a * a + c * c), 2 * (b * c + a * d));
        }

        private static Point3Info Unit(Point3Info value)
        {
            if (!ViewpointCameraPlanHelper.IsFinitePoint(value)) throw new ArgumentException("Invalid camera vector.");
            var scale = Math.Max(Math.Abs(value.X), Math.Max(Math.Abs(value.Y), Math.Abs(value.Z)));
            if (scale == 0) throw new ArgumentException("Zero camera vector.");
            var scaled = Point(value.X / scale, value.Y / scale, value.Z / scale);
            return Scale(scaled, 1 / Math.Sqrt(Dot(scaled, scaled)));
        }
        private static bool Near(Point3Info a, Point3Info b)
        {
            return Math.Abs(a.X - b.X) <= 1e-6 && Math.Abs(a.Y - b.Y) <= 1e-6 && Math.Abs(a.Z - b.Z) <= 1e-6;
        }
        private static double Dot(Point3Info a, Point3Info b) { return a.X * b.X + a.Y * b.Y + a.Z * b.Z; }
        private static Point3Info Point(double x, double y, double z) { return new Point3Info { X = x, Y = y, Z = z }; }
        private static Point3Info Add(Point3Info a, Point3Info b) { return Point(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
        private static Point3Info Scale(Point3Info a, double n) { return Point(a.X * n, a.Y * n, a.Z * n); }
    }
}
