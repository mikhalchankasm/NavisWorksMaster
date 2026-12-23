using System.ComponentModel;
using ModelContextProtocol.Server;

namespace NavisHelper.McpServer.Tools;

internal sealed class MeasurePointsTools
{
    internal sealed record Result(string Operation, string Unit, double[] Values, double? Total);

    private readonly record struct Point(double X, double Y, double Z)
    {
        public static Point operator -(Point a, Point b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Point operator +(Point a, Point b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public double Dot(Point b) => X * b.X + Y * b.Y + Z * b.Z;
        private static double Minor(double a, double b, double c, double d)
        {
            double cd = c * d;
            return Math.FusedMultiplyAdd(a, b, -cd) + Math.FusedMultiplyAdd(-c, d, cd);
        }

        public Point Cross(Point b) => new(Minor(Y,b.Z,Z,b.Y), Minor(Z,b.X,X,b.Z), Minor(X,b.Y,Y,b.X));
        public double Length => Math.Sqrt(Dot(this));
    }

    [McpServerTool]
    [Description("Measure explicit 3D coordinates without changing the view or creating annotations. Distances use mm, areas mm2, angles degrees. Use measure_min_distance for model clearance.")]
    [ToolCapabilities(ToolEffects.None, RequiresHost = false, RequiresDocument = false)]
    public Result MeasurePoints(
        [Description("distance, many (from first), path, pairs (independent segments), angle (vertex second), area (simple planar polygon).")] string operation,
        [Description("Two to 256 ordered world points [x,y,z]. Polygon closure is automatic.")] double[][] points,
        [Description("Input units mm, cm, m, in, ft.")] string units = "mm",
        [Description("Optional x, y or z projection for lengths only.")] string axis = "")
    {
        var factor = units switch
        {
            "mm" => 1, "cm" => 10, "m" => 1000, "in" => 25.4, "ft" => 304.8,
            _ => throw new ArgumentException("Unsupported linear units.")
        };
        if (points is not { Length: >= 2 and <= 256 } ||
            points.Any(p => p is not { Length: 3 } || p.Any(v => !double.IsFinite(v) || Math.Abs(v * factor) > 1e15)))
            throw new ArgumentException("Use 2 to 256 finite XYZ points within 1e15 mm of the origin.");
        if (axis is not ("" or "x" or "y" or "z") || (axis != "" && operation is "angle" or "area"))
            throw new ArgumentException("Only length measurements support x, y or z projection.");

        var p = points.Select(v => new Point(v[0], v[1], v[2])).ToArray();
        if (operation == "angle" && p.Length == 3)
        {
            var a = p[0] - p[1];
            var b = p[2] - p[1];
            if (a.Length * factor < 1e-9 || b.Length * factor < 1e-9) throw new ArgumentException("Angle requires two nonzero rays.");
            var degrees = Math.Atan2(a.Cross(b).Length, a.Dot(b)) * 180 / Math.PI;
            return new Result(operation, "degrees", [degrees], null);
        }
        if (operation == "area") return new Result(operation, "mm2", [Area(p.Select(v => v - p[0]).ToArray(), factor)], null);

        double Length(int i, int j)
        {
            var diff = p[j] - p[i];
            var d = new Point(diff.X * factor, diff.Y * factor, diff.Z * factor);
            return axis switch { "x" => Math.Abs(d.X), "y" => Math.Abs(d.Y), "z" => Math.Abs(d.Z), _ => d.Length };
        }
        double[] values = operation switch
        {
            "distance" when p.Length == 2 => [Length(0, 1)],
            "many" => Enumerable.Range(1, p.Length - 1).Select(i => Length(0, i)).ToArray(),
            "path" => Enumerable.Range(1, p.Length - 1).Select(i => Length(i - 1, i)).ToArray(),
            "pairs" when p.Length % 2 == 0 => Enumerable.Range(0, p.Length / 2).Select(i => Length(2 * i, 2 * i + 1)).ToArray(),
            _ => throw new ArgumentException("Invalid measurement operation or point count.")
        };
        return new Result(operation, "mm", values, operation == "many" ? null : values.Sum());
    }

    private static double Area(Point[] vertices, double factor)
    {
        var p = vertices[0] == vertices[^1] ? vertices[..^1] : vertices;
        if (p.Length < 3 || p.Distinct().Count() != p.Length)
            throw new ArgumentException("Use at least three distinct vertices without repetition.");
        var normal = new Point();
        for (int i = 0; i < p.Length; i++) normal += p[i].Cross(p[(i + 1) % p.Length]);
        var length = normal.Length;
        if (length * factor * factor < 1e-12 || p.Any(v => Math.Abs(v.Dot(normal)) * factor > 1e-6 * length))
            throw new ArgumentException("Area requires a nondegenerate polygon planar within 1e-6 mm.");
        for (int i = 0; i < p.Length; i++)
        {
            var a = p[i];
            var b = p[(i + 1) % p.Length];
            var next = p[(i + 2) % p.Length] - b;
            if ((b - a).Cross(next).Length == 0 && (b - a).Dot(next) < 0)
                throw new ArgumentException("Adjacent polygon edges overlap.");
            for (int j = i + 2; j < p.Length; j++)
            {
                if (i == 0 && j == p.Length - 1) continue;
                var c = p[j];
                var d = p[(j + 1) % p.Length];
                if (Touches(a, b, c, d, normal) && Touches(c, d, a, b, normal))
                    throw new ArgumentException("Polygon must not intersect itself.");
            }
        }
        return length * factor * factor / 2;
    }

    private static bool Touches(Point a, Point b, Point c, Point d, Point normal)
    {
        int Side(Point v) => Math.Sign((b - a).Cross(v - a).Dot(normal));
        int x = Side(c), y = Side(d);
        if (x == 0 && y == 0)
        {
            double u = (b - a).Dot(c - a), v = (b - a).Dot(d - a);
            return Math.Max(u, v) >= 0 && Math.Min(u, v) <= (b - a).Dot(b - a);
        }
        return x * y <= 0;
    }
}
