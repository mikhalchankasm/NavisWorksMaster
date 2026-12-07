using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    public sealed class BcfNavisworksView
    {
        public SavedViewpointTransferCamera Camera { get; set; }
        public BoundingBoxInfo SectionBox { get; set; }
    }

    public static class BcfViewpointConversion
    {
        public static BcfViewpoint ToBcf(SavedViewpointTransferCamera camera, BoundingBoxInfo sectionBox, double metresPerModelUnit)
        {
            ValidateFactor(metresPerModelUnit);
            if (camera == null) throw new ArgumentNullException(nameof(camera));
            Check("Camera position", camera.PositionX, camera.PositionY, camera.PositionZ);
            Check("Camera rotation", camera.RotationA, camera.RotationB, camera.RotationC, camera.RotationD);
            Check("Camera HeightField", camera.HeightField);
            if (sectionBox != null && sectionBox.Min != null && sectionBox.Max != null)
            {
                CheckPoint(sectionBox.Min);
                CheckPoint(sectionBox.Max);
            }

            var q = NormalizeQuaternion(camera.RotationA, camera.RotationB, camera.RotationC, camera.RotationD);
            double x = q[0], y = q[1], z = q[2], w = q[3];
            var direction = new BcfVector(-2 * (x * z + y * w), -2 * (y * z - x * w), 2 * (x * x + y * y) - 1);
            var up = new BcfVector(2 * (x * y - z * w), 1 - 2 * (x * x + z * z), 2 * (y * z + x * w));
            var position = Scale(new BcfVector(camera.PositionX, camera.PositionY, camera.PositionZ), metresPerModelUnit);
            CheckVector(position, "Camera position");
            var result = new BcfViewpoint { Guid = Guid.Empty, DefaultVisibility = true };
            bool hasHeight = camera.HeightField.HasValue && camera.HeightField.Value > 0;
            if (string.Equals(camera.Projection, "orthographic", StringComparison.OrdinalIgnoreCase))
            {
                double height = hasHeight ? camera.HeightField.Value * metresPerModelUnit : 1.0;
                if (hasHeight && height < 2.2250738585072014E-308) height = 2.2250738585072014E-308;
                result.OrthogonalCamera = new BcfOrthogonalCamera
                {
                    ViewPoint = position, Direction = direction, UpVector = up,
                    ViewToWorldScale = height,
                };
                Check("Camera HeightField", result.OrthogonalCamera.ViewToWorldScale);
            }
            else
            {
                // Missing or out-of-range perspective HeightField defaults to a 60-degree field of view.
                result.PerspectiveCamera = new BcfPerspectiveCamera
                {
                    ViewPoint = position, Direction = direction, UpVector = up,
                    FieldOfView = hasHeight && camera.HeightField.Value < Math.PI ? camera.HeightField.Value * (180 / Math.PI) : 60,
                };
            }
            if (sectionBox != null && sectionBox.Min != null && sectionBox.Max != null)
                AddBoxPlanes(result.ClippingPlanes, sectionBox, metresPerModelUnit);
            return result;
        }

        public static BcfNavisworksView FromBcf(BcfViewpoint viewpoint, double metresPerModelUnit)
        {
            ValidateFactor(metresPerModelUnit);
            if (viewpoint == null) throw new ArgumentNullException(nameof(viewpoint));
            var perspective = viewpoint.PerspectiveCamera;
            var orthogonal = viewpoint.OrthogonalCamera;
            if (perspective != null)
                CheckCamera(perspective.ViewPoint, perspective.Direction, perspective.UpVector, perspective.FieldOfView, "BCF FieldOfView");
            else if (orthogonal != null)
                CheckCamera(orthogonal.ViewPoint, orthogonal.Direction, orthogonal.UpVector, orthogonal.ViewToWorldScale, "BCF ViewToWorldScale");
            if (viewpoint.ClippingPlanes != null)
            {
                foreach (var plane in viewpoint.ClippingPlanes)
                {
                    if (plane == null) throw new ArgumentException(nameof(viewpoint));
                    CheckVector(plane.Location, "Plane location");
                    CheckVector(plane.Direction, "Plane direction");
                }
            }

            var result = new BcfNavisworksView();
            if (perspective != null)
            {
                result.Camera = ImportCamera(perspective.ViewPoint, perspective.Direction, perspective.UpVector, metresPerModelUnit);
                result.Camera.Projection = "perspective";
                if (perspective.AspectRatio > 0 && !double.IsInfinity(perspective.AspectRatio.Value))
                    result.Camera.AspectRatio = perspective.AspectRatio;
                result.Camera.HeightField = perspective.FieldOfView > 0 && perspective.FieldOfView < 180
                    ? (double?)(perspective.FieldOfView * (Math.PI / 180)) : null;
            }
            else if (orthogonal != null)
            {
                result.Camera = ImportCamera(orthogonal.ViewPoint, orthogonal.Direction, orthogonal.UpVector, metresPerModelUnit);
                result.Camera.Projection = "orthographic";
                if (orthogonal.AspectRatio > 0 && !double.IsInfinity(orthogonal.AspectRatio.Value))
                    result.Camera.AspectRatio = orthogonal.AspectRatio;
                result.Camera.HeightField = orthogonal.ViewToWorldScale > 0
                    ? (double?)(orthogonal.ViewToWorldScale / metresPerModelUnit) : null;
                if (result.Camera.HeightField == 0)
                    result.Camera.HeightField = double.Epsilon;
                Check("BCF ViewToWorldScale", result.Camera.HeightField);
            }
            result.SectionBox = ImportBox(viewpoint.ClippingPlanes, metresPerModelUnit);
            return result;
        }

        private static SavedViewpointTransferCamera ImportCamera(BcfVector position, BcfVector direction, BcfVector up, double factor)
        {
            var d = Normalize(direction);
            // Scale first so projection cannot overflow when the supplied up vector is very large.
            double upScale = MaxAbs(up);
            var u = upScale == 0 ? up : Divide(up, upScale);
            u = Subtract(u, Scale(d, Dot(u, d)));
            if (Dot(u, u) < 1e-12)
            {
                var fallback = Math.Abs(d.Z) > 0.999 ? new BcfVector(0, 1, 0) : new BcfVector(0, 0, 1);
                u = Subtract(fallback, Scale(d, Dot(fallback, d)));
            }
            var z = Scale(d, -1);
            var x = Normalize(Cross(u, z));
            var y = Cross(z, x);
            var q = QuaternionFromColumns(x, y, z);
            position = Divide(position, factor);
            CheckVector(position, "Camera position");
            return new SavedViewpointTransferCamera
            {
                PositionX = position.X, PositionY = position.Y, PositionZ = position.Z,
                RotationA = q[0], RotationB = q[1], RotationC = q[2], RotationD = q[3],
            };
        }

        private static double[] QuaternionFromColumns(BcfVector x, BcfVector y, BcfVector z)
        {
            // Shepperd's method: select the trace or largest diagonal to avoid a small divisor near 180 degrees.
            double a, b, c, d, s;
            double trace = x.X + y.Y + z.Z;
            if (trace > 0)
            {
                s = 2 * Math.Sqrt(1 + trace);
                a = (y.Z - z.Y) / s; b = (z.X - x.Z) / s; c = (x.Y - y.X) / s; d = s / 4;
            }
            else if (x.X >= y.Y && x.X >= z.Z)
            {
                s = 2 * Math.Sqrt(1 + x.X - y.Y - z.Z);
                a = s / 4; b = (y.X + x.Y) / s; c = (z.X + x.Z) / s; d = (y.Z - z.Y) / s;
            }
            else if (y.Y >= z.Z)
            {
                s = 2 * Math.Sqrt(1 + y.Y - x.X - z.Z);
                a = (y.X + x.Y) / s; b = s / 4; c = (z.Y + y.Z) / s; d = (z.X - x.Z) / s;
            }
            else
            {
                s = 2 * Math.Sqrt(1 + z.Z - x.X - y.Y);
                a = (z.X + x.Z) / s; b = (z.Y + y.Z) / s; c = s / 4; d = (x.Y - y.X) / s;
            }
            return NormalizeQuaternion(a, b, c, d);
        }

        private static void AddBoxPlanes(List<BcfClippingPlane> planes, BoundingBoxInfo box, double factor)
        {
            var min = new[] { Math.Min(box.Min.X, box.Max.X), Math.Min(box.Min.Y, box.Max.Y), Math.Min(box.Min.Z, box.Max.Z) };
            var max = new[] { Math.Max(box.Min.X, box.Max.X), Math.Max(box.Min.Y, box.Max.Y), Math.Max(box.Min.Z, box.Max.Z) };
            var center = new[] { min[0] / 2 + max[0] / 2, min[1] / 2 + max[1] / 2, min[2] / 2 + max[2] / 2 };
            for (int axis = 0; axis < 3; axis++)
            {
                for (int side = 0; side < 2; side++)
                {
                    var location = (double[])center.Clone();
                    location[axis] = side == 0 ? min[axis] : max[axis];
                    var direction = new double[3];
                    direction[axis] = side == 0 ? -1 : 1;
                    var planeLocation = Scale(new BcfVector(location[0], location[1], location[2]), factor);
                    CheckVector(planeLocation, "Plane location");
                    planes.Add(new BcfClippingPlane
                    {
                        Location = planeLocation,
                        Direction = new BcfVector(direction[0], direction[1], direction[2]),
                    });
                }
            }
        }

        private static BoundingBoxInfo ImportBox(List<BcfClippingPlane> planes, double factor)
        {
            if (planes == null || planes.Count != 6) return null;
            var bounds = new double[6];
            var seen = new bool[6];
            var normals = new BcfVector[6];
            var locations = new BcfVector[6];
            foreach (var plane in planes)
            {
                if (MaxAbs(plane.Direction) == 0) return null;
                var normal = Normalize(plane.Direction);
                var direction = new[] { normal.X, normal.Y, normal.Z };
                int matched = -1;
                for (int axis = 0; axis < 3; axis++)
                {
                    if (Math.Abs(Math.Abs(direction[axis]) - 1) <= 1e-6 &&
                        Math.Abs(direction[(axis + 1) % 3]) <= 1e-6 && Math.Abs(direction[(axis + 2) % 3]) <= 1e-6)
                        matched = 2 * axis + (direction[axis] > 0 ? 1 : 0);
                }
                if (matched < 0 || seen[matched]) return null;
                seen[matched] = true;
                normals[matched] = normal;
                locations[matched] = plane.Location;
            }
            // Classify all six planes before computing bounds so non-boxes are independent of plane order.
            for (int i = 0; i < bounds.Length; i++)
            {
                var normal = normals[i];
                double component = i / 2 == 0 ? normal.X : i / 2 == 1 ? normal.Y : normal.Z;
                locations[i] = Divide(locations[i], factor);
                bounds[i] = Dot(locations[i], normal) / component;
                Check("Box bound", bounds[i]);
            }
            var center = new[] { bounds[0] / 2 + bounds[1] / 2, bounds[2] / 2 + bounds[3] / 2, bounds[4] / 2 + bounds[5] / 2 };
            for (int i = 0; i < bounds.Length; i++)
            {
                var normal = normals[i];
                var components = new[] { normal.X, normal.Y, normal.Z };
                int axis = i / 2, other1 = (axis + 1) % 3, other2 = (axis + 2) % 3;
                bounds[i] = (Dot(locations[i], normal) - components[other1] * center[other1] - components[other2] * center[other2])
                    / components[axis];
                Check("Box bound", bounds[i]);
            }
            if (bounds[0] > bounds[1] || bounds[2] > bounds[3] || bounds[4] > bounds[5]) return null;
            var size = new Point3Info { X = bounds[1] - bounds[0], Y = bounds[3] - bounds[2], Z = bounds[5] - bounds[4] };
            CheckPoint(size);
            return new BoundingBoxInfo
            {
                Min = new Point3Info { X = bounds[0], Y = bounds[2], Z = bounds[4] },
                Max = new Point3Info { X = bounds[1], Y = bounds[3], Z = bounds[5] },
                Center = new Point3Info
                {
                    X = bounds[0] / 2 + bounds[1] / 2, Y = bounds[2] / 2 + bounds[3] / 2, Z = bounds[4] / 2 + bounds[5] / 2,
                },
                Size = size,
            };
        }

        private static double[] NormalizeQuaternion(double x, double y, double z, double w)
        {
            double scale = Math.Max(Math.Max(Math.Abs(x), Math.Abs(y)), Math.Max(Math.Abs(z), Math.Abs(w)));
            if (scale == 0) throw new ArgumentException("Rotation");
            x /= scale; y /= scale; z /= scale; w /= scale;
            double length = Math.Sqrt(x * x + y * y + z * z + w * w);
            return new[] { x / length, y / length, z / length, w / length };
        }

        private static BcfVector Normalize(BcfVector v)
        {
            double scale = MaxAbs(v);
            if (scale == 0) throw new ArgumentException("Direction");
            v = Divide(v, scale);
            return Divide(v, Math.Sqrt(Dot(v, v)));
        }

        private static double MaxAbs(BcfVector v) => Math.Max(Math.Abs(v.X), Math.Max(Math.Abs(v.Y), Math.Abs(v.Z)));
        private static BcfVector Divide(BcfVector v, double n) => new BcfVector(v.X / n, v.Y / n, v.Z / n);
        private static BcfVector Scale(BcfVector v, double n) => new BcfVector(v.X * n, v.Y * n, v.Z * n);
        private static BcfVector Subtract(BcfVector a, BcfVector b) => new BcfVector(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        private static double Dot(BcfVector a, BcfVector b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        private static BcfVector Cross(BcfVector a, BcfVector b) =>
            new BcfVector(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        private static void ValidateFactor(double factor)
        {
            if (double.IsNaN(factor) || double.IsInfinity(factor) || factor <= 0)
                throw new ArgumentOutOfRangeException("metresPerModelUnit");
        }

        private static void Check(string input, params double?[] values)
        {
            foreach (var value in values)
                if (value.HasValue && (double.IsNaN(value.Value) || double.IsInfinity(value.Value)))
                    throw new ArgumentException(input + " must be finite.");
        }

        private static void CheckPoint(Point3Info point)
        {
            if (point != null) Check("Box bounds", point.X, point.Y, point.Z);
        }

        private static void CheckVector(BcfVector vector, string input) => Check(input, vector.X, vector.Y, vector.Z);

        private static void CheckCamera(BcfVector position, BcfVector direction, BcfVector up, double height, string heightInput)
        {
            CheckVector(position, "Camera position");
            CheckVector(direction, "Camera direction");
            CheckVector(up, "Camera up vector");
            Check(heightInput, height);
        }
    }
}
