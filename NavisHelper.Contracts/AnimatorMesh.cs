using System;
using System.Numerics;

namespace NavisHelper.Agent.Contracts
{
    public enum AnimatorMeshContact { Separated, CandidateOnly, SurfaceContact }

    /// <summary>Immutable triangle surfaces in world millimeters; queries inspect only the translated endpoint.</summary>
    /// <remarks>
    /// Contact uses a 1e-6 mm projection tolerance, including coplanar edges and vertices. This is a floating-point
    /// predicate, not exact geometry. Coordinates (including translated endpoints) must be within +/-1e9 mm;
    /// unresolved altitudes and ill-conditioned faces are rejected. No containment, swept motion or fit inference.
    /// CandidateOnly means triangle boxes overlap but the narrow phase found no surface contact.
    /// </remarks>
    public sealed class AnimatorMesh
    {
        public const double Tolerance = 1e-6;
        public const int MaxTriangles = 8192;

        /// <summary>Share one budget across construction and all queries; exhaustion throws without a result.</summary>
        /// <remarks>Single-threaded budget: units charge triangle reads, hierarchy scans/visits and projection axes.</remarks>
        public sealed class WorkBudget
        {
            public int Remaining { get; private set; }
            public WorkBudget(int units)
            {
                if (units < 0) throw new ArgumentOutOfRangeException(nameof(units));
                Remaining = units;
            }
            internal void Spend()
            {
                AnimatorSceneQuery.CheckDeadline();
                if (Remaining == 0) throw new InvalidOperationException("Animator mesh work budget exhausted.");
                Remaining--;
            }
        }

        private struct V
        {
            public double X, Y, Z;
            public V(double x, double y, double z) { X = x; Y = y; Z = z; }
            public static V operator +(V a, V b) => new V(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
            public static V operator -(V a, V b) => new V(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            public static V operator /(V a, double d) => new V(a.X / d, a.Y / d, a.Z / d);
            public double Dot(V b) => X * b.X + Y * b.Y + Z * b.Z;
            public V Cross(V b) => new V(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
            public double Length => Math.Sqrt(Dot(this));
            public double At(int axis) => axis == 0 ? X : axis == 1 ? Y : Z;
            public static V Min(V a, V b) => new V(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
            public static V Max(V a, V b) => new V(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));
            public void Validate()
            {
                for (var i = 0; i < 3; i++)
                {
                    var value = At(i);
                    if (double.IsNaN(value) || double.IsInfinity(value)) throw new ArgumentException("Nonfinite mesh coordinate.");
                    if (Math.Abs(value) > 1e9) throw new NotSupportedException("Mesh coordinate exceeds numerical range.");
                }
            }
        }
        private struct Triangle { public V A, B, C, Normal; }
        private sealed class Node
        {
            public V Min, Max;
            public Node Left, Right;
            public int Triangle;
        }
        private readonly Triangle[] triangles;
        private readonly Node root;

        /// <summary>Zero-area triangles of the source mesh. They have no surface, so they take no part in contacts.</summary>
        public int SkippedTriangleCount { get; }

        public AnimatorMesh(double[] worldVertices, WorkBudget budget)
        {
            if (budget == null) throw new ArgumentNullException(nameof(budget));
            budget.Spend();
            if (worldVertices == null) throw new ArgumentNullException(nameof(worldVertices));
            if (worldVertices.Length == 0 || worldVertices.Length % 9 != 0 || worldVertices.Length / 9 > MaxTriangles)
                throw new ArgumentException("Expected 1 to 8192 flattened triangles.", nameof(worldVertices));
            triangles = new Triangle[worldVertices.Length / 9];
            var kept = 0;
            for (var i = 0; i < triangles.Length; i++)
            {
                budget.Spend();
                var j = i * 9;
                var a = new V(worldVertices[j], worldVertices[j + 1], worldVertices[j + 2]);
                var b = new V(worldVertices[j + 3], worldVertices[j + 4], worldVertices[j + 5]);
                var c = new V(worldVertices[j + 6], worldVertices[j + 7], worldVertices[j + 8]);
                a.Validate(); b.Validate(); c.Validate();
                var normal = (b - a).Cross(c - a);
                var length = normal.Length;
                if (length == 0)
                {
                    // Only a truly flat face has no surface; a normal lost to rounding may hide a contact (#1216).
                    if (IsFlat(a, b, c)) continue;
                    throw Unresolved();
                }
                var longest = Math.Max((b - a).Length, Math.Max((c - a).Length, (c - b).Length));
                // Cross-product error grows with edge length squared. Reject faces whose normal can
                // amplify double roundoff beyond the contact tolerance over the span of the triangle.
                var margin = 32 * 2.2204460492503131e-16 * longest * longest / Tolerance;
                if (length / longest <= Tolerance + margin) throw Unresolved();
                triangles[kept++] = new Triangle { A = a, B = b, C = c, Normal = normal / length };
            }
            if (kept == 0) throw new ArgumentException("The mesh has only zero-area triangles.", nameof(worldVertices));
            SkippedTriangleCount = triangles.Length - kept;
            Array.Resize(ref triangles, kept);
            root = Build(0, kept, budget);
        }

        private static NotSupportedException Unresolved() =>
            new NotSupportedException("Triangle altitude is below numerical resolution.");

        /// <summary>Exact test for repeated or collinear vertices.</summary>
        private static bool IsFlat(V a, V b, V c)
        {
            var u = new BigInteger[3];
            var v = new BigInteger[3];
            for (var axis = 0; axis < 3; axis++)
            {
                var origin = Exact(a.At(axis));
                u[axis] = Exact(b.At(axis)) - origin;
                v[axis] = Exact(c.At(axis)) - origin;
            }
            return u[1] * v[2] == u[2] * v[1] && u[2] * v[0] == u[0] * v[2] && u[0] * v[1] == u[1] * v[0];
        }

        /// <summary>A finite double in units of 2^-1074, which represent every one of them exactly.</summary>
        private static BigInteger Exact(double value)
        {
            var bits = BitConverter.DoubleToInt64Bits(value);
            var exponent = (int)(bits >> 52) & 0x7FF;
            var mantissa = bits & 0xFFFFFFFFFFFFFL;
            var magnitude = exponent == 0 ? mantissa : new BigInteger(mantissa | 0x10000000000000L) << (exponent - 1);
            return bits < 0 ? -magnitude : magnitude;
        }

        private Node Build(int start, int count, WorkBudget budget)
        {
            budget.Spend();
            var node = new Node { Min = triangles[start].A, Max = triangles[start].A, Triangle = start };
            for (var i = start; i < start + count; i++)
            {
                budget.Spend();
                var t = triangles[i];
                node.Min = V.Min(node.Min, V.Min(t.A, V.Min(t.B, t.C)));
                node.Max = V.Max(node.Max, V.Max(t.A, V.Max(t.B, t.C)));
            }
            if (count == 1) return node;
            var extent = node.Max - node.Min;
            var axis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
            var middle = (node.Min.At(axis) + node.Max.At(axis)) / 2;
            var split = start;
            for (var i = start; i < start + count; i++)
            {
                budget.Spend();
                var t = triangles[i];
                if (((t.A + t.B + t.C) / 3).At(axis) > middle) continue;
                triangles[i] = triangles[split]; triangles[split++] = t;
            }
            // Bound recursion even when all centroids coincide or the distribution is highly skewed.
            if (split - start < count / 4 || split - start > count * 3 / 4 || split == start || split == start + count)
                split = start + count / 2;
            node.Left = Build(start, split - start, budget);
            node.Right = Build(split, start + count - split, budget);
            return node;
        }

        public AnimatorMeshContact Query(AnimatorMesh other, double dx, double dy, double dz, WorkBudget budget)
        {
            if (other == null) throw new ArgumentNullException(nameof(other));
            if (budget == null) throw new ArgumentNullException(nameof(budget));
            budget.Spend();
            var shift = new V(dx, dy, dz);
            // Reject nonfinite translation before any pruning can report separation.
            if (double.IsNaN(dx) || double.IsInfinity(dx) || double.IsNaN(dy) || double.IsInfinity(dy)
                || double.IsNaN(dz) || double.IsInfinity(dz)) throw new ArgumentException("Nonfinite mesh translation.");
            (root.Min + shift).Validate(); (root.Max + shift).Validate();
            var candidate = false;
            var scratch = new[] { new V[3], new V[3], new V[3], new V[3] };
            if (Visit(root, other.root, other, shift, budget, scratch, ref candidate)) return AnimatorMeshContact.SurfaceContact;
            return candidate ? AnimatorMeshContact.CandidateOnly : AnimatorMeshContact.Separated;
        }

        private bool Visit(Node a, Node b, AnimatorMesh other, V shift, WorkBudget budget, V[][] scratch, ref bool candidate)
        {
            budget.Spend();
            for (var axis = 0; axis < 3; axis++)
                if (a.Max.At(axis) - b.Min.At(axis) + shift.At(axis) < -Tolerance
                    || a.Min.At(axis) - b.Max.At(axis) + shift.At(axis) > Tolerance) return false;
            if (a.Left != null)
                return Visit(a.Left, b, other, shift, budget, scratch, ref candidate) || Visit(a.Right, b, other, shift, budget, scratch, ref candidate);
            if (b.Left != null)
                return Visit(a, b.Left, other, shift, budget, scratch, ref candidate) || Visit(a, b.Right, other, shift, budget, scratch, ref candidate);
            candidate = true;
            return Contact(triangles[a.Triangle], other.triangles[b.Triangle], shift, budget, scratch);
        }

        private static bool Contact(Triangle a, Triangle b, V shift, WorkBudget budget, V[][] scratch)
        {
            // Rebase before projections to avoid subtracting large world-space dot products.
            var av = scratch[0]; av[0] = a.A - b.A + shift; av[1] = a.B - b.A + shift; av[2] = a.C - b.A + shift;
            var bv = scratch[1]; bv[0] = new V(); bv[1] = b.B - b.A; bv[2] = b.C - b.A;
            if (Separates(a.Normal, av, bv, budget) || Separates(b.Normal, av, bv, budget)) return false;
            var ae = scratch[2]; ae[0] = a.B - a.A; ae[1] = a.C - a.B; ae[2] = a.A - a.C;
            var be = scratch[3]; be[0] = b.B - b.A; be[1] = b.C - b.B; be[2] = b.A - b.C;
            for (var i = 0; i < 3; i++)
            {
                // In-plane axes also separate disjoint coplanar triangles, whose edge cross products are normal.
                if (Separates(a.Normal.Cross(ae[i]), av, bv, budget)
                    || Separates(b.Normal.Cross(be[i]), av, bv, budget)) return false;
                for (var j = 0; j < 3; j++)
                    if (Separates(ae[i].Cross(be[j]), av, bv, budget)) return false;
            }
            return true;
        }

        private static bool Separates(V axis, V[] a, V[] b, WorkBudget budget)
        {
            budget.Spend();
            var length = axis.Length;
            if (length == 0) return false;
            axis = axis / length;
            var amin = a[0].Dot(axis); var amax = amin;
            var bmin = b[0].Dot(axis); var bmax = bmin;
            for (var i = 1; i < 3; i++)
            {
                var ap = a[i].Dot(axis); var bp = b[i].Dot(axis);
                amin = Math.Min(amin, ap); amax = Math.Max(amax, ap);
                bmin = Math.Min(bmin, bp); bmax = Math.Max(bmax, bp);
            }
            return amin - bmax > Tolerance || bmin - amax > Tolerance;
        }
    }
}
